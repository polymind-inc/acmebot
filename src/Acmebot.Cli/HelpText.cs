namespace Acmebot.Cli;

internal static class HelpText
{
    public static async Task WriteAsync(TextWriter writer)
    {
        await writer.WriteLineAsync("Acmebot CLI");
        await writer.WriteLineAsync();
        await writer.WriteLineAsync("Usage:");
        await writer.WriteLineAsync("  acmebot config set --endpoint <url> [--audience <audience>]");
        await writer.WriteLineAsync("  acmebot config show");
        await writer.WriteLineAsync("  acmebot config clear");
        await writer.WriteLineAsync("  acmebot account show [options]");
        await writer.WriteLineAsync("  acmebot account rollover --confirm [options]  Switch the account key to P-384 when no orders are active.");
        await writer.WriteLineAsync("  acmebot certificate list [options]");
        await writer.WriteLineAsync("  acmebot certificate issue --dns-name <name> [options]");
        await writer.WriteLineAsync("  acmebot certificate update-policy <certificate-name> --key-type <type> (--key-size <size> | --key-curve <curve>)");
        await writer.WriteLineAsync("  acmebot certificate renew <certificate-name> [options]");
        await writer.WriteLineAsync("  acmebot certificate revoke <certificate-name> [options]");
        await writer.WriteLineAsync("  acmebot dns-zone list [options]");
        await writer.WriteLineAsync("  acmebot operation wait <instance-id> [options]");
        await writer.WriteLineAsync();
        await writer.WriteLineAsync("Global options:");
        await writer.WriteLineAsync("  --endpoint <url>                       Acmebot application URL. Overrides saved config and ACMEBOT_ENDPOINT.");
        await writer.WriteLineAsync("  --audience <audience>                  Microsoft Entra application ID URI. Overrides saved config and ACMEBOT_AUDIENCE.");
        await writer.WriteLineAsync("  --config <path>                        CLI configuration file path. Env: ACMEBOT_CONFIG");
        await writer.WriteLineAsync("  --tenant-id <id>                       Microsoft Entra tenant ID.");
        await writer.WriteLineAsync("  --client-id <id>                       Service principal client ID.");
        await writer.WriteLineAsync("  --client-secret <secret>               Service principal client secret.");
        await writer.WriteLineAsync("  --client-certificate-path <path>       Service principal certificate path.");
        await writer.WriteLineAsync("  --client-certificate-password <value>  PFX certificate password.");
        await writer.WriteLineAsync("  --managed-identity-client-id <id>      User-assigned managed identity client ID.");
        await writer.WriteLineAsync("  --format <table|json>                  Output format. Default: table.");
        await writer.WriteLineAsync("  --json                                 Shortcut for --format json.");
        await writer.WriteLineAsync("  --poll-interval <seconds>              Operation polling interval. Default: 5.");
        await writer.WriteLineAsync("  --timeout <seconds>                    Operation wait timeout. Default: 1800.");
        await writer.WriteLineAsync();
        await writer.WriteLineAsync("Certificate update-policy:");
        await writer.WriteLineAsync("  Set the key for future renewals. Specify the RSA size or EC curve explicitly using the values below.");
        await writer.WriteLineAsync("  Key reuse must not be enabled. Keep the existing HSM protection.");
        await writer.WriteLineAsync();
        await writer.WriteLineAsync("Certificate issue options:");
        await writer.WriteLineAsync("  --name <value>                         Key Vault certificate name. Defaults to the first DNS name.");
        await writer.WriteLineAsync("  --dns-name <value>                     DNS name. Repeatable.");
        await writer.WriteLineAsync("  --dns-provider <value>                 DNS provider display name. Required.");
        await writer.WriteLineAsync("  --key-type <RSA|RSA-HSM|EC|EC-HSM>     Key type. HSM variants require a Premium Key Vault. Default: RSA.");
        await writer.WriteLineAsync("  --key-size <2048|3072|4096>            RSA/RSA-HSM key size. Default: 2048.");
        await writer.WriteLineAsync($"  --key-curve <P-256|P-384|P-521|P-256K> EC/EC-HSM key curve. Default: {CertificatePolicyFactory.DefaultEcKeyCurve}.");
        await writer.WriteLineAsync("  --reuse-key                            Reuse the Key Vault certificate key.");
        await writer.WriteLineAsync("  --dns-alias <value>                    DNS-01 validation alias.");
        await writer.WriteLineAsync("  --profile <value>                      ACME certificate profile.");
        await writer.WriteLineAsync("  --tag <name=value>                     Certificate tag. Repeatable.");
        await writer.WriteLineAsync("  --replace-existing                     Replace an existing certificate not managed by Acmebot.");
        await writer.WriteLineAsync("  --no-wait                              Return after the operation is accepted.");
    }

    public static async Task WriteUsageHintAsync(TextWriter writer) => await writer.WriteLineAsync("Run 'acmebot --help' for usage.");
}
