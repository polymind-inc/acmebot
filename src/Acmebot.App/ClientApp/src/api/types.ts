export type CertificateKeyPolicy =
  | { keyType: 'RSA' | 'RSA-HSM'; keySize: number; keyCurveName?: never } |
  { keyType: 'EC' | 'EC-HSM'; keyCurveName: KeyCurveName; keySize?: never };

export const keyTypes = ['RSA', 'EC'] as const;
export const rsaKeySizes: readonly number[] = [2048, 3072, 4096];
export const ecKeyCurves = ['P-256', 'P-384', 'P-521', 'P-256K'] as const;
export type KeyType = typeof keyTypes[number];
export type KeyCurveName = typeof ecKeyCurves[number];
export type CertificateCategory = 'managed' | 'other-ca' | 'unmanaged';
export type CertificateStatusKind = 'valid' | 'warning' | 'expired' | 'disabled';

export interface ConfigurationSetting {
  name: string;
  value: string | null;
  isConfigured: boolean | null;
}

export interface ConfigurationSection {
  name: string;
  settings: ConfigurationSetting[];
}

export interface ConfigurationInfo {
  acme: ConfigurationSection;
  general: ConfigurationSection;
  dnsProviders: ConfigurationSection[];
}

export interface AccountInfo {
  directoryUrl: string;
  signingAlgorithm?: string | null;
  keyChangeSupported?: boolean;
  rolloverPending?: boolean;
  canRollover?: boolean;
  caaIdentities: string[];
  dnsPersist01?: {
    preProvisioningMetadataAvailable: boolean;
    issuerDomainNames: string[];
    accountHashPrefix: string | null;
  } | null;
}

export interface CertificatePublicKey {
  keyType: string;
  keySize: number;
  keyCurveName?: string | null;
}

export interface CertificateItem {
  id: string;
  name: string;
  dnsNames: string[];
  dnsProviderName: string;
  createdOn: string;
  expiresOn: string;
  x509Thumbprint?: string | null;
  activeKey?: CertificatePublicKey | null;
  keyType?: KeyType | string | null;
  keySize?: number | null;
  keyCurveName?: KeyCurveName | string | null;
  reuseKey?: boolean | null;
  enabled: boolean;
  isIssuedByAcmebot: boolean;
  isSameEndpoint: boolean;
  acmeEndpoint?: string | null;
  dnsAlias?: string | null;
  profile?: string | null;
  tags?: Record<string, string> | null;
}

export interface DnsZoneItem {
  name: string;
}

export interface DnsZoneGroup {
  dnsProviderName: string;
  dnsZones: DnsZoneItem[] | null;
}

export interface SelectableDnsZone extends DnsZoneItem {
  dnsProviderName: string;
}

export interface CertificatePolicyItem {
  certificateName: string;
  dnsNames: string[];
  dnsProviderName: string;
  keyType: KeyType;
  keySize?: number;
  keyCurveName?: KeyCurveName;
  reuseKey?: boolean;
  dnsAlias?: string;
  profile?: string;
  tags?: Record<string, string>;
}

export type CertificateRenewalStatusKind = 'scheduled' | 'active' | 'attention' | 'pending' | 'disabled' | 'neutral';

export interface CertificateRenewalItem {
  certificateName: string;
  status: string;
  statusKind: CertificateRenewalStatusKind | (string & {});
  message: string;
  nextCheck?: string | null;
  lastCheckedAt?: string | null;
}

export interface ProblemDetails {
  title?: string;
  detail?: string;
  output?: string;
  errors?: Record<string, string[]>;
}

export interface ReleaseInfo {
  version: string;
  releaseUrl: string;
}
