import { expect, it } from 'vitest';

import { createDelegatedCnameInstructions, createDelegatedDnsAlias, createManagedDnsName, getNsDelegatedDnsNames, readDnsNameInput, validateOptionalDnsAlias } from './dnsNames';

it('does not generate a CNAME alias for an existing acme-dns registration', () => {
  const mapping = { name: 'example.org', dnsProviderName: 'acme-dns' };
  expect(createDelegatedDnsAlias(['example.org'], mapping)).toBe('');
  expect(createManagedDnsName('@', mapping)).toBe('example.org');
  expect(createDelegatedDnsAlias(['example.org'], { ...mapping, dnsProviderName: 'Azure DNS' })).toMatch(/\.example\.org$/);
});

const zone = { name: 'Example.org.', dnsProviderName: 'Azure DNS' };

it.each([
  ['@', 'example.org'],
  ['WWW', 'www.example.org'],
  ['*.Example.org.', '*.example.org'],
  ['notexample.org', 'notexample.org.example.org'],
])('qualifies %s relative to the selected zone', (input, expected) => {
  expect(createManagedDnsName(input, zone)).toBe(expected);
});

it('normalizes wildcard IDNs before validation', () => {
  expect(readDnsNameInput(' *.bücher.example. ', 'Domain')).toEqual({ value: '*.xn--bcher-kva.example', message: '' });
});

it.each(['www.*.org', 'example..org', `${'a'.repeat(64)}.org`])('rejects invalid DNS name %s', (input) => {
  expect(readDnsNameInput(input, 'Domain').message).toBeTruthy();
});

it('rejects wildcard aliases and strips the wildcard from the challenge owner', () => {
  expect(validateOptionalDnsAlias('*.example.org').message).toBeTruthy();
  expect(createDelegatedCnameInstructions(['*.example.org'], 'validation.example.net')).toEqual([
    { source: '_acme-challenge.example.org', target: '_acme-challenge.validation.example.net' },
  ]);
});

it.each([
  ['_acme-challenge.example.org', ['example.org', '*.example.org']],
  ['_ACME-CHALLENGE.App.Example.org.', ['app.example.org', '*.app.example.org']],
  ['_acme-challenge.bücher.example', ['xn--bcher-kva.example', '*.xn--bcher-kva.example']],
])('derives the parent and wildcard for prefilling %s', (name, expected) => {
  expect(getNsDelegatedDnsNames({ name, dnsProviderName: 'Azure DNS' })).toEqual(expected);
});

it.each([
  'example.org',
  '_acme-challenge',
  '_acme-challenge.example',
  '_acme-challenge.example..org',
  '_acme-challenge.*.example.org',
  'other._acme-challenge.example.org',
  `_acme-challenge.${'a'.repeat(64)}.org`,
])('does not treat %s as an Azure DNS challenge zone', (name) => {
  expect(getNsDelegatedDnsNames({ name, dnsProviderName: 'Azure DNS' })).toEqual([]);
});

it('leaves ordinary and non-Azure DNS zone selection unchanged', () => {
  expect(getNsDelegatedDnsNames(null)).toEqual([]);
  expect(getNsDelegatedDnsNames({ name: '_acme-challenge.example.org', dnsProviderName: 'Cloudflare' })).toEqual([]);
  expect(createManagedDnsName('@', zone)).toBe('example.org');
});
