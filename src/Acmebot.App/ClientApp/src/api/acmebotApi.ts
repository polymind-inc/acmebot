import type { AccountInfo, CertificateItem, CertificateKeyPolicy, CertificatePolicyItem, CertificateRenewalItem, ConfigurationInfo, DnsZoneGroup, ProblemDetails } from './types';

const useMockApi = import.meta.env.DEV && import.meta.env.VITE_ACMEBOT_USE_MOCKS === 'true';

export class ApiError extends Error {
  constructor(
    message: string,
    public readonly status: number,
    public readonly problem?: ProblemDetails,
  ) {
    super(message);
    this.name = 'ApiError';
  }
}

async function parseResponseBody(response: Response): Promise<unknown> {
  const text = await response.text();

  if (!text) {
    return undefined;
  }

  try {
    return JSON.parse(text) as unknown;
  } catch {
    return text;
  }
}

function getProblemMessage(status: number, body: unknown): string {
  if (typeof body === 'string') {
    return body;
  }

  const problem = body as ProblemDetails | undefined;

  if (problem?.errors) {
    return Object.values(problem.errors).flat().join('\n');
  }

  return problem?.detail ?? problem?.output ?? problem?.title ?? `HTTP Response ${status} Error`;
}

async function request(input: string, init?: RequestInit): Promise<Response> {
  const headers = new Headers(init?.headers);
  headers.set('Accept', 'application/json');
  const response = await fetch(input, { ...init, headers });
  if (!response.ok) {
    const body = await parseResponseBody(response);
    throw new ApiError(getProblemMessage(response.status, body), response.status, body as ProblemDetails);
  }

  return response;
}

async function requestJson<T>(input: string, init?: RequestInit): Promise<T> {
  const response = await request(input, init);
  return await parseResponseBody(response) as T;
}

async function startOperation(input: string, init: RequestInit): Promise<string> {
  const response = await request(input, init);
  const location = response.headers.get('location');

  if (!location) {
    throw new ApiError('The operation response did not include a status URL.', response.status);
  }

  return location;
}

async function pollOperation(location: string): Promise<void> {
  while (true) {
    await new Promise((resolve) => window.setTimeout(resolve, 3000));

    const response = await request(location);

    if (response.status === 200) {
      return;
    }

    if (response.status !== 202) {
      throw new ApiError('Unexpected operation status. Expected 200 or 202.', response.status);
    }
  }
}

export async function getAccount(): Promise<AccountInfo> {
  if (useMockApi) {
    const { getMockAccount } = await import('./mockData');
    return getMockAccount();
  }

  return requestJson<AccountInfo>('/api/account', { cache: 'no-store' });
}

export async function rolloverAccountKey(): Promise<{ signingAlgorithm: 'ES384' }> {
  if (useMockApi) {
    const { rolloverMockAccount } = await import('./mockData');
    return rolloverMockAccount();
  }

  const response = await request('/api/account/rollover', {
    method: 'POST',
    redirect: 'error',
    headers: { 'X-Acmebot-Confirm': 'ES384' },
  });
  const result = await parseResponseBody(response);
  if (response.status !== 200 || response.redirected || !result || typeof result !== 'object' ||
    !('signingAlgorithm' in result) || result.signingAlgorithm !== 'ES384') {
    throw new Error('Could not confirm the new signing key. Reopen Account to check rollover status.');
  }

  return { signingAlgorithm: result.signingAlgorithm };
}

export async function getConfiguration(): Promise<ConfigurationInfo> {
  if (useMockApi) {
    const { getMockConfiguration } = await import('./mockData');
    return getMockConfiguration();
  }

  return requestJson<ConfigurationInfo>('/api/configuration', { cache: 'no-store' });
}

export async function getCertificates(): Promise<CertificateItem[]> {
  if (useMockApi) {
    const { getMockCertificates } = await import('./mockData');
    return getMockCertificates();
  }

  const certificates = await requestJson<CertificateItem[]>('/api/certificates');

  return certificates.toSorted((left, right) => left.expiresOn.localeCompare(right.expiresOn));
}

export async function getDnsZones(): Promise<DnsZoneGroup[]> {
  if (useMockApi) {
    const { getMockDnsZones } = await import('./mockData');
    return getMockDnsZones();
  }

  return requestJson<DnsZoneGroup[]>('/api/dns-zones');
}

export async function getCertificateRenewals(): Promise<CertificateRenewalItem[]> {
  if (useMockApi) {
    const { getMockCertificateRenewals } = await import('./mockData');
    return getMockCertificateRenewals();
  }

  return requestJson<CertificateRenewalItem[]>('/api/renewals');
}

export interface IssueCertificateOptions {
  replaceExisting?: boolean;
}

export async function issueCertificate(policy: CertificatePolicyItem, options: IssueCertificateOptions = {}): Promise<void> {
  if (useMockApi) {
    const { mockIssueCertificate } = await import('./mockData');
    await mockIssueCertificate(policy, options.replaceExisting === true);
    return;
  }

  const url = options.replaceExisting ? '/api/certificates?replaceExisting=true' : '/api/certificates';
  const location = await startOperation(url, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(policy),
  });

  await pollOperation(location);
}

export async function updateCertificatePolicy(certificateName: string, policy: CertificateKeyPolicy): Promise<void> {
  if (useMockApi) {
    const { mockUpdateCertificatePolicy } = await import('./mockData');
    mockUpdateCertificatePolicy(certificateName, policy);
    return;
  }

  await request(`/api/certificates/${encodeURIComponent(certificateName)}/policy`, {
    method: 'PATCH',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(policy),
  });
}

export async function renewCertificate(certificateName: string): Promise<void> {
  if (useMockApi) {
    const { mockRenewCertificate } = await import('./mockData');
    await mockRenewCertificate(certificateName);
    return;
  }

  const location = await startOperation(`/api/certificates/${encodeURIComponent(certificateName)}/renew`, {
    method: 'POST',
  });

  await pollOperation(location);
}

export async function revokeCertificate(certificateName: string): Promise<void> {
  if (useMockApi) {
    const { mockRevokeCertificate } = await import('./mockData');
    await mockRevokeCertificate(certificateName);
    return;
  }

  await requestJson(`/api/certificates/${encodeURIComponent(certificateName)}/revoke`, {
    method: 'POST',
  });
}

// AddCertificate returns 409 when the name belongs to a certificate that Acmebot does not manage.
export function isUnmanagedCertificateConflict(error: unknown): boolean {
  return error instanceof ApiError && error.status === 409;
}

export function formatApiError(error: unknown): string {
  return error instanceof Error ? error.message : 'An unexpected error occurred.';
}
