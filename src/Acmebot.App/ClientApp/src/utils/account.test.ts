import { expect, it } from 'vitest';

import { getRolloverAction } from './account';

const account = { directoryUrl: 'https://ca.example/directory', caaIdentities: [], signingAlgorithm: 'ES256', canRollover: true };

it('allows recovery after the CA stops advertising keyChange', () => {
  const pending = { ...account, rolloverPending: true, keyChangeSupported: false };
  expect(getRolloverAction(pending)).toBe('recover');
  expect(getRolloverAction({ ...pending, canRollover: false })).toBeNull();
  expect(getRolloverAction({ ...pending, signingAlgorithm: 'ES384' })).toBeNull();
});

it('requires the CA capability for a new rollover', () => {
  expect(getRolloverAction(account)).toBeNull();
  expect(getRolloverAction({ ...account, keyChangeSupported: false })).toBeNull();
  expect(getRolloverAction({ ...account, keyChangeSupported: true })).toBe('switch');
});
