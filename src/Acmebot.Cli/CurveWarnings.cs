namespace Acmebot.Cli;

internal static class CurveWarnings
{
    private static bool IsDeprecated(string? curve) => curve is "P-256" or "P-256K";

    public static Task WarnSelectionAsync(TextWriter error, string? curve)
        => IsDeprecated(curve)
            ? error.WriteLineAsync($"Warning: {curve} is deprecated. Use --key-curve P-384 instead.")
            : Task.CompletedTask;

    public static string? ForCertificate(CertificateItem certificate)
    {
        var active = certificate.ActiveKey is { KeyType: "EC" } key ? key.KeyCurveName : null;
        var ecPolicy = certificate.KeyType is "EC" or "EC-HSM";
        var policy = ecPolicy ? certificate.KeyCurveName : null;
        if (!IsDeprecated(active) && !IsDeprecated(policy))
        {
            return null;
        }

        var reason = IsDeprecated(active)
            ? $"{active} is deprecated."
            : $"The renewal policy specifies {policy}, a deprecated curve.";
        if (!certificate.IsIssuedByAcmebot || !certificate.IsSameEndpoint)
        {
            return $"{reason} Ask the issuer about switching to P-384.";
        }

        if (certificate.ReuseKey == true)
        {
            return IsDeprecated(active)
                ? $"{reason} Renewal reuses the current key. To switch, reissue with a new P-384 key."
                : $"{reason} Renewal will keep the current key.";
        }

        if (policy is "P-384" or "P-521" || certificate.KeyType is "RSA" or "RSA-HSM")
        {
            return $"Renewal will replace the {active} key. No further policy changes are needed.";
        }

        var type = certificate.KeyType == "EC-HSM" ? "EC-HSM" : "EC";
        return $"{reason} To switch at renewal, run `acmebot certificate update-policy {certificate.Name} --key-type {type} --key-curve P-384`.";
    }
}
