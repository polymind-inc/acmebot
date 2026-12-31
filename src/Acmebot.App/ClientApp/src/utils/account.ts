import type { AccountInfo } from '@/api/types';

export function getRolloverAction(account: AccountInfo): 'recover' | 'switch' | null {
  if (!account.canRollover || account.signingAlgorithm === 'ES384') {
    return null;
  }

  if (account.rolloverPending) {
    return 'recover';
  }

  return account.keyChangeSupported ? 'switch' : null;
}
