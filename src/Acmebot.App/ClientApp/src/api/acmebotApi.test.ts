import { afterEach, expect, it, vi } from 'vitest';

import type { CertificatePolicyItem } from './types';
import { isUnmanagedCertificateConflict, issueCertificate, renewCertificate, updateCertificatePolicy } from './acmebotApi';

const policy: CertificatePolicyItem = { certificateName: 'example', dnsNames: ['example.com'], dnsProviderName: 'Azure DNS', keyType: 'RSA' };

afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

it('sends both JSON headers and polls the operation until completion', async () => {
  vi.useFakeTimers();
  vi.stubGlobal('window', globalThis);
  const fetch = vi.fn<typeof globalThis.fetch>()
    .mockResolvedValueOnce(new Response(null, { status: 202, headers: { Location: '/api/operations/1' } }))
    .mockResolvedValueOnce(new Response(null, { status: 202 }))
    .mockResolvedValueOnce(new Response(null, { status: 200 }));
  vi.stubGlobal('fetch', fetch);
  const operation = issueCertificate(policy);
  await vi.runAllTimersAsync();
  await operation;
  const headers = new Headers(fetch.mock.calls[0][1]?.headers);
  expect(headers.get('Accept')).toBe('application/json');
  expect(headers.get('Content-Type')).toBe('application/json');
  expect(fetch.mock.calls.map(([url]) => url)).toEqual(['/api/certificates', '/api/operations/1', '/api/operations/1']);
});

it('saves only the key policy without starting or polling a renewal', async () => {
  const fetch = vi.fn<typeof globalThis.fetch>().mockResolvedValue(new Response(null, { status: 200 }));
  vi.stubGlobal('fetch', fetch);
  await updateCertificatePolicy('example', { keyType: 'EC', keyCurveName: 'P-384' });
  expect(fetch).toHaveBeenCalledTimes(1);
  expect(fetch).toHaveBeenCalledWith('/api/certificates/example/policy', expect.objectContaining({
    method: 'PATCH',
    body: JSON.stringify({ keyType: 'EC', keyCurveName: 'P-384' }),
  }));
});

it('rejects missing operation locations', async () => {
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(null, { status: 202 })));
  await expect(renewCertificate('example')).rejects.toThrow('status URL');
});

it('preserves the conflict status and the API problem detail', async () => {
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(Response.json({ detail: 'Unmanaged' }, { status: 409 })));
  const error = await issueCertificate(policy).catch((e: unknown) => e);
  expect(isUnmanagedCertificateConflict(error)).toBe(true);
  expect(error).toMatchObject({ message: 'Unmanaged' });
});
