import { expect, it } from 'vitest';

import { renewalLabel, renewalSubtext, renewalTone } from './renewals';

it('distinguishes missing and loading schedules', () => {
  expect(renewalTone(null)).toBe('neutral');
  expect(renewalTone(null, true)).toBe('pending');
  expect(renewalLabel(null, true)).toBe('Loading');
  expect(renewalSubtext(null, true)).toBe('Refreshing status');
});

it.each([
  ['attention', 'attention'],
  ['scheduled', 'scheduled'],
  ['unknown', 'neutral'],
])('keeps the server label for %s schedules', (statusKind, tone) => {
  const renewal = { certificateName: 'example', statusKind, status: 'Server label', message: '' };
  expect(renewalTone(renewal)).toBe(tone);
  expect(renewalLabel(renewal)).toBe(renewal.status);
});
