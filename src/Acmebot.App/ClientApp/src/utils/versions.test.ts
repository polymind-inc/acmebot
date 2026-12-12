import { expect, it } from 'vitest';

import { isNewerVersion } from './versions';

it.each([
  ['v5.1', '5.0.9', true],
  ['5.0.0+build.2', '5.0', false],
  ['5.0.0-rc.10', '5.0.0-rc.2', true],
  ['5.0.0', '5.0.0-rc.1', true],
  ['5.0.0-rc.1', '5.0.0', false],
  ['latest', '5.0.0', false],
])('compares %s with %s', (candidate, current, newer) => {
  expect(isNewerVersion(candidate, current)).toBe(newer);
});
