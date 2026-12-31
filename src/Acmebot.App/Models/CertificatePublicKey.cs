using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;

namespace Acmebot.App.Models;

public sealed record CertificatePublicKey(
    [property: JsonPropertyName("keyType")] string KeyType,
    [property: JsonPropertyName("keySize")] int KeySize,
    [property: JsonPropertyName("keyCurveName")] string? KeyCurveName)
{
    internal static CertificatePublicKey? FromCertificate(byte[]? cer)
    {
        if (cer is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            using var certificate = X509CertificateLoader.LoadCertificate(cer);
            var publicKey = certificate.PublicKey;
            if (publicKey.Oid.Value == "1.2.840.10045.2.1")
            {
                // Read the named curve directly. P-256 and P-256K have the same size,
                // and the host crypto provider may not support every Key Vault curve.
                if (publicKey.EncodedParameters is not { } encoded)
                {
                    return null;
                }

                var parameters = new AsnReader(encoded.RawData, AsnEncodingRules.DER);
                var curve = parameters.ReadObjectIdentifier();
                parameters.ThrowIfNotEmpty();
                return curve switch
                {
                    "1.2.840.10045.3.1.7" => new("EC", 256, "P-256"),
                    "1.3.132.0.34" => new("EC", 384, "P-384"),
                    "1.3.132.0.35" => new("EC", 521, "P-521"),
                    "1.3.132.0.10" => new("EC", 256, "P-256K"),
                    _ => null
                };
            }

            using var rsa = certificate.GetRSAPublicKey();
            return rsa is null ? null : new("RSA", rsa.KeySize, null);
        }
        catch (Exception ex) when (ex is CryptographicException or AsnContentException or NotSupportedException)
        {
            // An unreadable certificate must not prevent listing other certificates.
            return null;
        }
    }
}
