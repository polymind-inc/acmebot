import { afterEach, expect, it, vi } from 'vitest';

import type { CertificateItem } from '@/api/types';
import { canEditKeyPolicy, defaultKeyOptions, formatKeyPolicy, getCertificateStatus, getIssueKeyPolicy, getPrimaryZone, matchesKeyPolicy } from './certificates';

it('defaults to RSA 2048 and uses P-384 when switching to EC unless a curve is selected', () => {
  expect(getIssueKeyPolicy(defaultKeyOptions)).toStrictEqual({ keyType: 'RSA', keySize: 2048 });
  const ec = { ...defaultKeyOptions, keyType: 'EC' as const };
  expect(getIssueKeyPolicy(ec)).toStrictEqual({ keyType: 'EC', keyCurveName: 'P-384' });
  expect(getIssueKeyPolicy({ ...ec, keyCurveName: 'P-256' })).toStrictEqual({ keyType: 'EC', keyCurveName: 'P-256' });
});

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

it('formats key policies with units for RSA and curve names for EC', () => {
  expect(formatKeyPolicy({ keyType: 'RSA', keySize: 2048 })).toBe('RSA 2048 bit');
  expect(formatKeyPolicy({ keyType: 'RSA-HSM', keySize: 4096 })).toBe('RSA-HSM 4096 bit');
  expect(formatKeyPolicy({ keyType: 'EC', keyCurveName: 'P-384' })).toBe('EC P-384');
  expect(formatKeyPolicy({ keyType: 'EC-HSM', keyCurveName: 'P-256' })).toBe('EC-HSM P-256');
  expect(formatKeyPolicy({ keyType: null })).toBe('-');
});

it('selects the current option by curve for EC and size for RSA', () => {
  const policy = { keyType: 'EC', keySize: 256, keyCurveName: 'P-256K' };
  expect(matchesKeyPolicy(policy, { keyType: 'EC', keyCurveName: 'P-256K' })).toBe(true);
  expect(matchesKeyPolicy(policy, { keyType: 'EC', keyCurveName: 'P-256' })).toBe(false);
  expect(matchesKeyPolicy(policy, { keyType: 'EC-HSM', keyCurveName: 'P-256K' })).toBe(false);
  expect(matchesKeyPolicy({ ...policy, keyType: 'RSA-HSM', keySize: 3072 }, { keyType: 'RSA-HSM', keySize: 3072 })).toBe(true);
});

it('distinguishes EC curves even when Key Vault also reports a size', () => {
  const policy = { keyType: 'EC', keySize: 256, keyCurveName: 'P-256K' };
  expect(formatKeyPolicy(policy)).toBe('EC P-256K');
  expect(formatKeyPolicy({ ...policy, keyType: 'EC-HSM', keyCurveName: 'P-256' })).toBe('EC-HSM P-256');
  expect(formatKeyPolicy({ ...policy, keyType: 'RSA', keySize: 3072 })).toBe('RSA 3072 bit');
});

it('allows key policy edits only for this endpoint when key reuse is not enabled', () => {
  expect(canEditKeyPolicy({ ...certificate, reuseKey: true })).toBe(false);
  expect(canEditKeyPolicy({ ...certificate, reuseKey: false })).toBe(true);
  expect(canEditKeyPolicy({ ...certificate, reuseKey: null })).toBe(true);
  expect(canEditKeyPolicy({ ...certificate, isSameEndpoint: false })).toBe(false);
  expect(canEditKeyPolicy({ ...certificate, isIssuedByAcmebot: false })).toBe(false);
});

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
