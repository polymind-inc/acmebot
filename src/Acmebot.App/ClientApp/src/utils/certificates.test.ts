import { afterEach, expect, it, vi } from 'vitest';

import type { CertificateItem } from '@/api/types';
import { getCertificateStatus, getPrimaryZone } from './certificates';

const certificate: CertificateItem = {
  id: '1',
  name: 'example',
  dnsNames: ['*.shop.example.co.uk'],
  dnsProviderName: 'Azure DNS',
  createdOn: '2026-01-01T00:00:00Z',
  expiresOn: '2026-01-06T00:00:00Z',
  enabled: true,
  isIssuedByAcmebot: true,
  isSameEndpoint: true,
};

afterEach(() => {
  vi.useRealTimers();
});

it('groups wildcard certificates under the configured provider zone', () => {
  expect(getPrimaryZone(certificate, [
    { dnsProviderName: 'Other', dnsZones: [{ name: 'example.co.uk' }] },
    { dnsProviderName: 'Azure DNS', dnsZones: [{ name: 'SHOP.example.co.uk.' }] },
  ])).toBe('shop.example.co.uk');
});

it('displays the Unicode name of a matching IDN zone', () => {
  expect(getPrimaryZone({ ...certificate, dnsNames: ['www.bücher.example'] }, [
    { dnsProviderName: 'Azure DNS', dnsZones: [{ name: 'xn--bcher-kva.example' }] },
  ])).toBe('bücher.example');
});

it.each([
  ['www.example.co.uk', 'example.co.uk'],
  ['shop.example.co.uk', 'example.co.uk'],
  ['www.other.co.uk', 'other.co.uk'],
  ['app.example.com', 'example.com'],
  ['*.SHOP.xn--bcher-kva.co.uk.', 'bücher.co.uk'],
  ['app.first.github.io', 'first.github.io'],
  ['app.second.github.io', 'second.github.io'],
  ['localhost', 'localhost'],
])('groups %s under %s when the configured zone does not match', (dnsName, expectedZone) => {
  expect(getPrimaryZone({ ...certificate, dnsNames: [dnsName] }, [
    { dnsProviderName: 'Azure DNS', dnsZones: [{ name: 'validation.example.net' }] },
  ])).toBe(expectedZone);
});

it('shows hours for short-lived certificates and expires exactly at the deadline', () => {
  vi.useFakeTimers();
  vi.setSystemTime(new Date('2026-01-05T21:00:00Z'));
  expect(getCertificateStatus(certificate)).toMatchObject({ kind: 'warning', label: '3h remaining' });
  vi.setSystemTime(new Date(certificate.expiresOn));
  expect(getCertificateStatus(certificate).kind).toBe('expired');
  expect(getCertificateStatus({ ...certificate, enabled: false }).kind).toBe('disabled');
});

it.each([
  [1440, '1d 0h remaining'],
  [1439, '23h remaining'],
  [1410, '23h remaining'],
  [60, '1h remaining'],
  [20, '<1h remaining'],
])('formats short-lived certificates with %i minutes left', (minutes, label) => {
  vi.useFakeTimers();
  vi.setSystemTime(Date.parse(certificate.expiresOn) - minutes * 60_000);
  expect(getCertificateStatus(certificate).label).toBe(label);
});
