import { expect, it } from 'vitest';

import { createDelegatedCnameInstructions, createManagedDnsName, readDnsNameInput, validateOptionalDnsAlias } from './dnsNames';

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
