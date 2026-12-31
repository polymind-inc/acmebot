using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

using Acmebot.App.Extensions;
using Acmebot.App.Models;

using Azure.Security.KeyVault.Certificates;

using Xunit;

namespace Acmebot.App.Tests;

public sealed class CertificateExtensionsTests
{
    private static readonly Uri s_endpoint = new("https://acme-v02.api.letsencrypt.org/directory");

    [Fact]
    public void ToCertificateItem_RsaKeySizeComesFromCertificateAfterPolicyChange()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=example.com", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var issued = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var certificate = CreateCertificate(new Dictionary<string, string>(), issued.RawData);

        certificate.Policy.KeySize = 4096;
        var item = certificate.ToCertificateItem();

        Assert.Equal(new CertificatePublicKey("RSA", 2048, null), item.ActiveKey);
        Assert.Equal(4096, item.KeySize);
        Assert.Equal(4096, certificate.ToCertificatePolicyItem().KeySize);
    }

    [Fact]
    public void ToCertificateItem_EcKeyChangesOnlyWhenRenewedCertificateIsLoaded()
    {
        var certificate = CreateCertificate(new Dictionary<string, string>(), CreateEcCertificate(ECCurve.NamedCurves.nistP256));
        certificate.Policy.KeyType = CertificateKeyType.Ec;
        certificate.Policy.KeyCurveName = "P-256";
        certificate.Policy.KeySize = 256;
        var before = certificate.ToCertificateItem();

        certificate.Policy.KeySize = 384;
        certificate.Policy.KeyCurveName = "P-384";
        var pending = certificate.ToCertificateItem();

        Assert.Equal(new CertificatePublicKey("EC", 256, "P-256"), before.ActiveKey);
        Assert.Equal(before.ActiveKey, pending.ActiveKey);
        Assert.Equal("P-384", pending.KeyCurveName);
        Assert.Equal("P-384", certificate.ToCertificatePolicyItem().KeyCurveName);

        var renewed = CertificateModelFactory.KeyVaultCertificateWithPolicy(certificate.Properties, null, null,
            CreateEcCertificate(ECCurve.NamedCurves.nistP384), certificate.Policy);
        Assert.Equal(new CertificatePublicKey("EC", 384, "P-384"), renewed.ToCertificateItem().ActiveKey);
    }

    [Fact]
    public void ToCertificateItem_EcKeyIsIndependentOfRsaPolicy()
    {
        var certificate = CreateCertificate(new Dictionary<string, string>(), CreateEcCertificate(ECCurve.NamedCurves.nistP521));
        var item = certificate.ToCertificateItem();

        Assert.Equal(new CertificatePublicKey("EC", 521, "P-521"), item.ActiveKey);
        Assert.Equal("RSA", item.KeyType);
        Assert.Equal(2048, item.KeySize);
    }

    [Fact]
    public void ToCertificateItem_WithMissingOrInvalidCertificate_DoesNotSubstitutePolicy()
    {
        Assert.Null(CreateCertificate(new Dictionary<string, string>()).ToCertificateItem().ActiveKey);
        Assert.Null(CreateCertificate(new Dictionary<string, string>(), [1, 2, 3]).ToCertificateItem().ActiveKey);
    }

    private static byte[] CreateEcCertificate(ECCurve curve)
    {
        using var key = ECDsa.Create(curve);
        var request = new CertificateRequest("CN=example.com", key, HashAlgorithmName.SHA256);
        using var issued = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return issued.RawData;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrevalidatedAuthorization_RoundTripsThroughMetadataAndCertificateIdUpdate(bool usePrevalidatedAuthorization)
    {
        var policy = CreatePolicy(profile: null);
        policy.UsePrevalidatedAuthorization = usePrevalidatedAuthorization;
        policy.DnsProviderName = "";
        var tags = policy.ToCertificateTags(s_endpoint);

        tags.SetIssuanceMetadata("certificate-id");

        using var metadata = JsonDocument.Parse(tags["Acmebot"]);
        Assert.Equal(usePrevalidatedAuthorization, metadata.RootElement.TryGetProperty("usePrevalidatedAuthorization", out _));
        var certificate = CreateCertificate(tags);
        var restoredPolicy = certificate.ToCertificatePolicyItem();
        Assert.Equal(usePrevalidatedAuthorization, restoredPolicy.UsePrevalidatedAuthorization);
        Assert.Equal("", restoredPolicy.DnsProviderName);
        Assert.Equal("certificate-id", restoredPolicy.CertificateId);
        Assert.Equal(usePrevalidatedAuthorization, certificate.ToCertificateItem().UsePrevalidatedAuthorization);
    }

    [Theory]
    [InlineData("""{"endpoint":"acme-v02.api.letsencrypt.org","dnsProvider":"Azure DNS"}""")]
    [InlineData(null)]
    public void ToCertificatePolicyItem_WithoutPrevalidatedMetadata_UsesDnsValidation(string? metadata)
    {
        var tags = metadata is null
            ? new Dictionary<string, string> { ["Issuer"] = "Acmebot", ["DnsProvider"] = "Azure DNS" }
            : new Dictionary<string, string> { ["Acmebot"] = metadata };

        var policy = CreateCertificate(tags).ToCertificatePolicyItem();

        Assert.False(policy.UsePrevalidatedAuthorization);
        Assert.Equal("Azure DNS", policy.DnsProviderName);
    }

    [Fact]
    public void ToCertificatePolicyItem_WithRepairedLegacyProvider_PreservesSettingsInNewMetadata()
    {
        var tags = new Dictionary<string, string>
        {
            ["Issuer"] = "Acmebot",
            ["Endpoint"] = "https://acme-v02.api.letsencrypt.org/",
            ["DnsAlias"] = "validation.example.net",
            ["environment"] = "production"
        };
        Assert.Empty(CreateCertificate(tags).ToCertificatePolicyItem().DnsProviderName);

        tags["DnsProvider"] = "Azure DNS";
        var policy = CreateCertificate(tags).ToCertificatePolicyItem();
        var renewedTags = policy.ToCertificateTags(s_endpoint);
        var renewedPolicy = CreateCertificate(renewedTags).ToCertificatePolicyItem();

        Assert.Equal("Azure DNS", renewedPolicy.DnsProviderName);
        Assert.Equal("validation.example.net", renewedPolicy.DnsAlias);
        Assert.Equal("production", renewedPolicy.Tags!["environment"]);
        Assert.False(renewedPolicy.UsePrevalidatedAuthorization);
        Assert.True(renewedTags.ContainsKey("Acmebot"));
        Assert.False(renewedTags.ContainsKey("DnsProvider"));
    }

    [Fact]
    public void SetIssuanceMetadata_WithLegacyMergeInput_PreservesPersistedDnsSettings()
    {
        var tags = new Dictionary<string, string>
        {
            ["Issuer"] = "Acmebot",
            ["Endpoint"] = s_endpoint.AbsoluteUri,
            ["DnsProvider"] = "Azure DNS",
            ["DnsAlias"] = "validation.example.net",
            ["team"] = "operations"
        };

        tags.SetIssuanceMetadata("renewed-id", false);
        var policy = CreateCertificate(tags).ToCertificatePolicyItem();

        Assert.Equal("Azure DNS", policy.DnsProviderName);
        Assert.Equal("validation.example.net", policy.DnsAlias);
        Assert.Equal("operations", policy.Tags!["team"]);
        Assert.Equal("renewed-id", policy.CertificateId);
        Assert.False(policy.UsePrevalidatedAuthorization);
    }

    [Fact]
    public void SetIssuanceMetadata_WithExplicitEmptyProvider_ClearsPreviousDnsSettings()
    {
        var tags = new Dictionary<string, string>
        {
            ["Acmebot"] = """{"dnsProvider":"Azure DNS","dnsAlias":"validation.example.net","profile":"tlsserver","certificateId":"old-id"}"""
        };

        tags.SetIssuanceMetadata("old-id", true, "", null);
        var policy = CreateCertificate(tags).ToCertificatePolicyItem();

        Assert.True(policy.UsePrevalidatedAuthorization);
        Assert.Empty(policy.DnsProviderName);
        Assert.Equal("", policy.DnsAlias);
        Assert.Equal("tlsserver", policy.Profile);
        Assert.Equal("old-id", policy.CertificateId);
    }

    [Fact]
    public void IsIssuedByAcmebot_WithMetadataTag_ReturnsTrue()
    {
        var properties = CreateCertificateProperties(("Acmebot", """{"endpoint":"acme-v02.api.letsencrypt.org"}"""));

        Assert.True(properties.IsIssuedByAcmebot());
    }

    [Fact]
    public void IsIssuedByAcmebot_WithLegacyIssuerTag_ReturnsTrue()
    {
        var properties = CreateCertificateProperties(("Issuer", "Acmebot"));

        Assert.True(properties.IsIssuedByAcmebot());
    }

    [Fact]
    public void IsIssuedByAcmebot_WithNonAcmebotLegacyIssuerTag_ReturnsFalse()
    {
        var properties = CreateCertificateProperties(("Issuer", "Other"));

        Assert.False(properties.IsIssuedByAcmebot());
    }

    [Theory]
    [InlineData("""{"endpoint":"acme-v02.api.letsencrypt.org"}""")]
    [InlineData("""{"endpoint":"https://acme-v02.api.letsencrypt.org/directory"}""")]
    public void IsSameEndpoint_WithMetadataEndpoint_ReturnsTrue(string metadata)
    {
        var properties = CreateCertificateProperties(("Acmebot", metadata));

        Assert.True(properties.IsSameEndpoint(s_endpoint));
    }

    [Fact]
    public void IsSameEndpoint_WithInvalidMetadataJson_FallsBackToLegacyEndpointTag()
    {
        var properties = CreateCertificateProperties(
            ("Acmebot", "{"),
            ("Issuer", "Acmebot"),
            ("Endpoint", "https://acme-v02.api.letsencrypt.org/directory"));

        Assert.True(properties.IsSameEndpoint(s_endpoint));
    }

    [Fact]
    public void TryGetCertificateId_WithCertificateIdInMetadata_ReturnsTrue()
    {
        var properties = CreateCertificateProperties(("Acmebot", """{"certificateId":"abc123"}"""));

        var result = properties.TryGetCertificateId(out var certificateId);

        Assert.True(result);
        Assert.Equal("abc123", certificateId);
    }

    [Fact]
    public void SetIssuanceMetadata_WithExistingMetadata_PreservesEndpointAndDnsProvider()
    {
        var tags = new Dictionary<string, string>
        {
            ["Acmebot"] = """{"endpoint":"acme-v02.api.letsencrypt.org","dnsProvider":"Azure DNS"}"""
        };

        tags.SetIssuanceMetadata("cert-id");

        var properties = CreateCertificateProperties(tags.Select(x => (x.Key, x.Value)).ToArray());

        Assert.True(properties.TryGetCertificateId(out var certificateId));
        Assert.Equal("cert-id", certificateId);
        Assert.True(properties.IsSameEndpoint(s_endpoint));
    }

    [Fact]
    public void ToCertificateTags_TrimsCustomTagsAndSkipsReservedAcmebotTag()
    {
        var policy = CreatePolicy(profile: null);
        policy.Tags = new Dictionary<string, string>
        {
            [" environment "] = " production ",
            ["Acmebot"] = "user supplied"
        };

        var tags = policy.ToCertificateTags(s_endpoint);

        Assert.Equal("production", tags["environment"]);
        Assert.Contains("Acmebot", tags.Keys);
        Assert.DoesNotContain("user supplied", tags.Values);
    }

    [Fact]
    public void ToCertificateTags_WithProfile_StoresProfileInMetadata()
    {
        var policy = CreatePolicy(profile: " tlsserver ");

        var tags = policy.ToCertificateTags(s_endpoint);

        using var metadata = JsonDocument.Parse(tags["Acmebot"]);
        Assert.Equal("tlsserver", metadata.RootElement.GetProperty("profile").GetString());
    }

    [Fact]
    public void ToCertificateTags_WithoutProfile_OmitsProfileFromMetadata()
    {
        var policy = CreatePolicy(profile: null);

        var tags = policy.ToCertificateTags(s_endpoint);

        using var metadata = JsonDocument.Parse(tags["Acmebot"]);
        Assert.False(metadata.RootElement.TryGetProperty("profile", out _));
    }

    [Fact]
    public void ToCertificatePolicyItem_WithProfileMetadata_RestoresProfile()
    {
        var tags = CreatePolicy(profile: "tlsserver").ToCertificateTags(s_endpoint);
        var certificate = CreateCertificate(tags);

        var policy = certificate.ToCertificatePolicyItem();

        Assert.Equal("tlsserver", policy.Profile);
    }

    [Fact]
    public void SetIssuanceMetadata_PreservesProfileMetadata()
    {
        var tags = CreatePolicy(profile: "tlsserver").ToCertificateTags(s_endpoint);

        tags.SetIssuanceMetadata("certificate-id");

        using var metadata = JsonDocument.Parse(tags["Acmebot"]);
        Assert.Equal("tlsserver", metadata.RootElement.GetProperty("profile").GetString());
        Assert.Equal("certificate-id", metadata.RootElement.GetProperty("certificateId").GetString());
    }

    private static CertificatePolicyItem CreatePolicy(string? profile)
    {
        return new CertificatePolicyItem
        {
            CertificateName = "example-com",
            DnsNames = ["example.com"],
            DnsProviderName = "Azure DNS",
            KeyType = "RSA",
            KeySize = 2048,
            Profile = profile
        };
    }

    private static KeyVaultCertificateWithPolicy CreateCertificate(IDictionary<string, string> tags, byte[]? cer = null)
    {
        var subjectAlternativeNames = new SubjectAlternativeNames();
        subjectAlternativeNames.DnsNames.Add("example.com");

        var policy = new CertificatePolicy(WellKnownIssuerNames.Unknown, "CN=example.com", subjectAlternativeNames)
        {
            KeyType = CertificateKeyType.Rsa,
            KeySize = 2048
        };

        var properties = CertificateModelFactory.CertificateProperties(
            id: new Uri("https://vault.example/certificates/example-com/version"),
            name: "example-com",
            x509thumbprint: [1, 2, 3]);

        foreach (var tag in tags)
        {
            properties.Tags[tag.Key] = tag.Value;
        }

        return CertificateModelFactory.KeyVaultCertificateWithPolicy(
            properties,
            new Uri("https://vault.example/keys/example-com/version"),
            new Uri("https://vault.example/secrets/example-com/version"),
            cer ?? [],
            policy);
    }

    private static CertificateProperties CreateCertificateProperties(params (string Key, string Value)[] tags)
    {
        var properties = new CertificateProperties("example-com");

        foreach (var (key, value) in tags)
        {
            properties.Tags[key] = value;
        }

        return properties;
    }
}
