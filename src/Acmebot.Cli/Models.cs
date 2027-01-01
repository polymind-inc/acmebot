using System.Text.Json.Serialization;

namespace Acmebot.Cli;

internal sealed record RolloverResult([property: JsonPropertyName("signingAlgorithm")] string SigningAlgorithm);

internal sealed class AccountItem
{
    [JsonPropertyName("directoryUrl")]
    public required Uri DirectoryUrl { get; set; }

    [JsonPropertyName("keyChangeSupported")]
    public bool? KeyChangeSupported { get; set; }

    [JsonPropertyName("rolloverPending")]
    public bool? RolloverPending { get; set; }

    [JsonPropertyName("canRollover")]
    public bool? CanRollover { get; set; }

    [JsonPropertyName("signingAlgorithm")]
    public string? SigningAlgorithm { get; set; }

    [JsonPropertyName("caaIdentities")]
    public required IReadOnlyList<string> CaaIdentities { get; set; }

    [JsonPropertyName("dnsPersist01")]
    public DnsPersist01MetadataItem? DnsPersist01 { get; set; }
}

internal sealed class DnsPersist01MetadataItem
{
    [JsonPropertyName("preProvisioningMetadataAvailable")]
    public required bool PreProvisioningMetadataAvailable { get; set; }

    [JsonPropertyName("issuerDomainNames")]
    public required IReadOnlyList<string> IssuerDomainNames { get; set; }

    [JsonPropertyName("accountHashPrefix")]
    public string? AccountHashPrefix { get; set; }
}

internal sealed record CertificateKeyPolicy(
    string KeyType,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? KeySize,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? KeyCurveName);

internal sealed class CertificatePolicyItem
{
    [JsonPropertyName("certificateName")]
    public required string CertificateName { get; set; }

    [JsonPropertyName("dnsNames")]
    public required string[] DnsNames { get; set; }

    [JsonPropertyName("dnsProviderName")]
    public required string DnsProviderName { get; set; }

    [JsonPropertyName("keyType")]
    public required string KeyType { get; set; }

    [JsonPropertyName("keySize")]
    public int? KeySize { get; set; }

    [JsonPropertyName("keyCurveName")]
    public string? KeyCurveName { get; set; }

    [JsonPropertyName("reuseKey")]
    public bool? ReuseKey { get; set; }

    [JsonPropertyName("dnsAlias")]
    public string? DnsAlias { get; set; }

    [JsonPropertyName("profile")]
    public string? Profile { get; set; }

    [JsonPropertyName("tags")]
    public IDictionary<string, string>? Tags { get; set; }
}

internal sealed record CertificatePublicKey(string KeyType, int KeySize, string? KeyCurveName);

internal sealed class CertificateItem
{
    [JsonPropertyName("id")]
    public required Uri Id { get; set; }

    [JsonPropertyName("name")]
    public required string Name { get; set; }

    [JsonPropertyName("dnsNames")]
    public required IReadOnlyList<string> DnsNames { get; set; }

    [JsonPropertyName("dnsProviderName")]
    public required string DnsProviderName { get; set; }

    [JsonPropertyName("createdOn")]
    public DateTimeOffset CreatedOn { get; set; }

    [JsonPropertyName("expiresOn")]
    public DateTimeOffset ExpiresOn { get; set; }

    [JsonPropertyName("x509Thumbprint")]
    public string? X509Thumbprint { get; set; }

    [JsonPropertyName("activeKey")]
    public CertificatePublicKey? ActiveKey { get; set; }

    [JsonPropertyName("keyType")]
    public string? KeyType { get; set; }

    [JsonPropertyName("keySize")]
    public int? KeySize { get; set; }

    [JsonPropertyName("keyCurveName")]
    public string? KeyCurveName { get; set; }

    [JsonPropertyName("reuseKey")]
    public bool? ReuseKey { get; set; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("isIssuedByAcmebot")]
    public bool IsIssuedByAcmebot { get; set; }

    [JsonPropertyName("isSameEndpoint")]
    public bool IsSameEndpoint { get; set; }

    [JsonPropertyName("acmeEndpoint")]
    public string? AcmeEndpoint { get; set; }

    [JsonPropertyName("dnsAlias")]
    public string? DnsAlias { get; set; }

    [JsonPropertyName("tags")]
    public IReadOnlyDictionary<string, string>? Tags { get; set; }
}

internal sealed class DnsZoneItem
{
    [JsonPropertyName("name")]
    public required string Name { get; set; }
}

internal sealed class DnsZoneGroup
{
    [JsonPropertyName("dnsProviderName")]
    public required string DnsProviderName { get; set; }

    [JsonPropertyName("dnsZones")]
    public IReadOnlyList<DnsZoneItem>? DnsZones { get; set; }
}

internal sealed class ProblemDetails
{
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("detail")]
    public string? Detail { get; set; }

    [JsonPropertyName("output")]
    public string? Output { get; set; }

    [JsonPropertyName("errors")]
    public Dictionary<string, string[]>? Errors { get; set; }
}

internal sealed record OperationResult(string Status, string OperationInstanceId);

internal sealed record CertificateCommandResult(string Status, string CertificateName);
