using System.Security.Cryptography.X509Certificates;

using Acmebot.Acme;

namespace Acmebot.App.Acme;

internal static class AcmeClientExtensions
{
    public static async Task<IReadOnlyList<X509Certificate2>> GetOrderCertificateAsync(
        this AcmeClient acmeClient,
        AcmeAccountHandle account,
        OrderDetails order,
        string? preferredChain,
        CancellationToken cancel = default)
    {
        if (order.Payload.Certificate is null)
        {
            throw new InvalidOperationException("The ACME order did not include a certificate URL.");
        }

        var defaultCertificateChain = await acmeClient.DownloadCertificateAsync(account, order.Payload.Certificate, cancel);

        if (string.IsNullOrEmpty(preferredChain))
        {
            return defaultCertificateChain.Certificates;
        }

        foreach (var certificateUrl in defaultCertificateChain.AlternateCertificateUrls)
        {
            var certificateChain = await acmeClient.DownloadCertificateAsync(account, certificateUrl, cancel);

            if (certificateChain.Certificates[^1].GetNameInfo(X509NameType.DnsName, true) == preferredChain)
            {
                return certificateChain.Certificates;
            }
        }

        return defaultCertificateChain.Certificates;
    }
}
