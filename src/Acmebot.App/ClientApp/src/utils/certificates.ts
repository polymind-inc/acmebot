import { toASCII, toUnicode } from 'punycode/';
import { getDomain } from 'tldts';

import type { CertificateCategory, CertificateItem, CertificateStatusKind, DnsZoneGroup, KeyCurveName, KeyType } from '@/api/types';

interface KeyOptions {
  keyType: KeyType;
  keySize: number;
  keyCurveName: KeyCurveName;
}

export const defaultKeyOptions: Readonly<KeyOptions> = {
  keyType: 'RSA',
  keySize: 2048,
  keyCurveName: 'P-384',
};

export function getIssueKeyPolicy({ keyType, keySize, keyCurveName }: KeyOptions) {
  return keyType === 'RSA' ? { keyType, keySize } : { keyType, keyCurveName };
}

export interface CertificateStatus {
  kind: CertificateStatusKind;
  label: string;
}

type KeyPolicy = Pick<CertificateItem, 'keyType' | 'keySize' | 'keyCurveName'>;

function keyParameter({ keyType, keySize, keyCurveName }: KeyPolicy) {
  return keyType === 'EC' || keyType === 'EC-HSM' ? keyCurveName : keySize;
}

function formatKeyParameter(policy: KeyPolicy): string {
  const value = keyParameter(policy);
  return typeof value === 'number' ? `${value} bit` : value ?? '';
}

export function formatKeyPolicy(policy: KeyPolicy): string {
  return [policy.keyType ?? '-', formatKeyParameter(policy)].filter(Boolean).join(' ');
}

export function formatActiveKey(certificate: CertificateItem): string {
  return certificate.activeKey ? formatKeyPolicy(certificate.activeKey) : 'Unknown';
}

export function hasKeyChange(certificate: CertificateItem): boolean {
  const { activeKey, keyType } = certificate;
  if (!activeKey || !keyType) {
    return false;
  }

  // HSM protection is a Key Vault property and is not encoded in the certificate.
  return activeKey.keyType !== keyType.replace(/-HSM$/, '') ||
    (keyParameter(certificate) != null && keyParameter(certificate) !== keyParameter(activeKey));
}

export function formatKeyNote(certificate: CertificateItem): string {
  if (!certificate.keyType) {
    return '';
  }
  if (!certificate.activeKey || hasKeyChange(certificate)) {
    const label = certificate.activeKey && canEditKeyPolicy(certificate) ? 'Next renewal' : 'Policy';
    return `${label}: ${formatKeyPolicy(certificate)}`;
  }
  return certificate.keyType.endsWith('-HSM') ? 'HSM policy' : '';
}

export function isDeprecatedCurve(curve?: string | null): boolean {
  return curve === 'P-256' || curve === 'P-256K';
}

export function getCurveLabel(certificate: CertificateItem): string {
  if (certificate.activeKey?.keyType === 'EC' && isDeprecatedCurve(certificate.activeKey.keyCurveName)) {
    return 'Deprecated curve';
  }
  return (certificate.keyType === 'EC' || certificate.keyType === 'EC-HSM') && isDeprecatedCurve(certificate.keyCurveName)
    ? 'Deprecated renewal curve'
    : '';
}

export function getCurveWarning(certificate: CertificateItem): string {
  const label = getCurveLabel(certificate);
  if (!label) {
    return '';
  }

  const deprecatedKey = certificate.activeKey?.keyType === 'EC' && isDeprecatedCurve(certificate.activeKey.keyCurveName);
  const reason = deprecatedKey
    ? `${certificate.activeKey?.keyCurveName} is deprecated.`
    : `The renewal policy specifies ${certificate.keyCurveName}, a deprecated curve.`;
  if (!certificate.isIssuedByAcmebot || !certificate.isSameEndpoint) {
    return `${reason} Ask the issuer about switching to P-384.`;
  }
  if (certificate.reuseKey) {
    return deprecatedKey
      ? `${reason} Renewal reuses the current key. To switch, reissue with a new P-384 key.`
      : `${reason} Renewal will keep the current key.`;
  }
  const ecPolicy = certificate.keyType === 'EC' || certificate.keyType === 'EC-HSM';
  if ((ecPolicy && ['P-384', 'P-521'].includes(certificate.keyCurveName ?? '')) || certificate.keyType === 'RSA' || certificate.keyType === 'RSA-HSM') {
    return `Renewal will replace the ${certificate.activeKey?.keyCurveName} key. No further policy changes are needed.`;
  }
  return `${reason} Select P-384 for the next renewal.`;
}

export function matchesKeyPolicy(policy: KeyPolicy, option: KeyPolicy): boolean {
  return policy.keyType === option.keyType && keyParameter(policy) === keyParameter(option);
}

export function canEditKeyPolicy(certificate: CertificateItem): boolean {
  return certificate.isIssuedByAcmebot && certificate.isSameEndpoint && certificate.reuseKey !== true;
}

export function displayDnsName(value: string): string {
  try {
    return toUnicode(value);
  } catch {
    return value;
  }
}

export function getCertificateCategory(certificate: CertificateItem): CertificateCategory {
  if (!certificate.isIssuedByAcmebot) {
    return 'unmanaged';
  }

  return certificate.isSameEndpoint ? 'managed' : 'other-ca';
}

export function getCategoryLabel(category: CertificateCategory): string {
  const labels: Record<CertificateCategory, string> = {
    managed: 'Managed',
    'other-ca': 'Other CA',
    unmanaged: 'Unmanaged',
  };

  return labels[category];
}

export function getValidityDays(certificate: CertificateItem): number {
  const createdOn = new Date(certificate.createdOn).getTime();
  const expiresOn = new Date(certificate.expiresOn).getTime();

  return Math.round((expiresOn - createdOn) / 86_400_000);
}

export function isCertificateExpired(certificate: CertificateItem): boolean {
  return new Date(certificate.expiresOn).getTime() <= Date.now();
}

export function isShortLived(certificate: CertificateItem): boolean {
  return getValidityDays(certificate) <= 10;
}

export function getCertificateStatus(certificate: CertificateItem): CertificateStatus {
  const createdOn = new Date(certificate.createdOn).getTime();
  const expiresOn = new Date(certificate.expiresOn).getTime();
  const diff = expiresOn - Date.now();
  const validity = expiresOn - createdOn;

  if (!certificate.enabled) {
    return { kind: 'disabled', label: 'Disabled' };
  }

  if (diff <= 0) {
    return { kind: 'expired', label: 'Expired' };
  }

  const kind = validity > 0 && diff < validity * 0.2 ? 'warning' : 'valid';

  if (isShortLived(certificate)) {
    const remainingHours = Math.floor(diff / 3_600_000);
    if (remainingHours === 0) {
      return { kind, label: '<1h remaining' };
    }

    if (remainingHours < 24) {
      return { kind, label: `${remainingHours}h remaining` };
    }

    const days = Math.floor(remainingHours / 24);
    const hours = remainingHours % 24;
    return { kind, label: `${days}d ${hours}h remaining` };
  }

  return { kind, label: `${Math.round(diff / 86_400_000)} days` };
}

export function formatDate(value?: string | null): string {
  if (!value) {
    return '-';
  }

  return new Intl.DateTimeFormat(undefined, {
    year: 'numeric',
    month: 'short',
    day: '2-digit',
  }).format(new Date(value));
}

export function formatDateTime(value?: string | null): string {
  if (!value) {
    return '-';
  }

  const date = new Date(value);

  if (Number.isNaN(date.getTime())) {
    return '-';
  }

  return new Intl.DateTimeFormat(undefined, {
    year: 'numeric',
    month: 'short',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
  }).format(date);
}

function normalizeDnsName(value: string): string {
  const withoutWildcard = value.startsWith('*.') ? value.slice(2) : value;

  try {
    return toASCII(withoutWildcard.trim().replace(/\.+$/, '')).toLowerCase();
  } catch {
    return withoutWildcard.trim().replace(/\.+$/, '').toLowerCase();
  }
}

function findMatchingDnsZone(certificate: CertificateItem, dnsZoneGroups: DnsZoneGroup[]): string | null {
  const providerZoneNames = new Set<string>();
  const allZoneNames = new Set<string>();

  for (const group of dnsZoneGroups) {
    for (const zone of group.dnsZones ?? []) {
      const zoneName = normalizeDnsName(zone.name);

      if (!zoneName) {
        continue;
      }

      allZoneNames.add(zoneName);

      if (certificate.dnsProviderName && group.dnsProviderName === certificate.dnsProviderName) {
        providerZoneNames.add(zoneName);
      }
    }
  }

  const candidateZoneNames = (providerZoneNames.size > 0 ? Array.from(providerZoneNames) : Array.from(allZoneNames)).toSorted(
    (left, right) => left.length - right.length || left.localeCompare(right),
  );

  for (const dnsName of certificate.dnsNames) {
    const normalizedDnsName = normalizeDnsName(dnsName);
    const matchingZoneName = candidateZoneNames.find((zoneName) => normalizedDnsName === zoneName || normalizedDnsName.endsWith(`.${zoneName}`));

    if (matchingZoneName) {
      return matchingZoneName;
    }
  }

  return null;
}

export function getPrimaryZone(certificate: CertificateItem, dnsZoneGroups: DnsZoneGroup[] = []): string {
  const matchingDnsZone = findMatchingDnsZone(certificate, dnsZoneGroups);

  if (matchingDnsZone) {
    return displayDnsName(matchingDnsZone);
  }

  const firstDnsName = certificate.dnsNames[0];

  if (!firstDnsName) {
    return '(unknown)';
  }

  const normalizedName = normalizeDnsName(firstDnsName);
  const registrableDomain = getDomain(normalizedName, { allowPrivateDomains: true, extractHostname: false });
  return displayDnsName(registrableDomain ?? normalizedName);
}
