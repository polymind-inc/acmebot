using System.Text.Json;

using Xunit;

namespace Acmebot.Cli.Tests;

public sealed class OutputFormatterTests
{
    [Fact]
    public async Task WriteCertificatesAsync_ShowsActiveKeySeparatelyFromPolicy()
    {
        var certificate = new CertificateItem
        {
            Id = new Uri("https://vault.example/certificates/example"),
            Name = "example",
            DnsNames = ["example.com"],
            DnsProviderName = "Azure DNS",
            ActiveKey = new CertificatePublicKey("RSA", 2048, null),
            KeyType = "EC-HSM",
            KeySize = 384,
            KeyCurveName = "P-384"
        };
        using var output = new StringWriter();
        await OutputFormatter.WriteCertificatesAsync(output, [certificate], OutputFormat.Table, TestContext.Current.CancellationToken);
        Assert.Contains("RSA 2048 bit", output.ToString());
        Assert.Contains("EC-HSM P-384", output.ToString());

        using var json = new StringWriter();
        await OutputFormatter.WriteCertificatesAsync(json, [certificate], OutputFormat.Json, TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(json.ToString());
        var item = document.RootElement[0];
        Assert.Equal("RSA", item.GetProperty("activeKey").GetProperty("keyType").GetString());
        Assert.Equal("EC-HSM", item.GetProperty("keyType").GetString());

        certificate.ActiveKey = null;
        using var legacy = new StringWriter();
        await OutputFormatter.WriteCertificatesAsync(legacy, [certificate], OutputFormat.Table, TestContext.Current.CancellationToken);
        Assert.Contains("Unknown", legacy.ToString());
    }

    [Fact]
    public async Task WriteOperationResultAsync_WithTableOutput_WritesInstanceId()
    {
        using var output = new StringWriter();

        await OutputFormatter.WriteOperationResultAsync(
            output,
            "abc",
            completed: false,
            OutputFormat.Table,
            TestContext.Current.CancellationToken);

        var text = output.ToString();

        Assert.Contains("Operation accepted.", text);
        Assert.Contains("Instance ID: abc", text);
        Assert.DoesNotContain("Location:", text);
    }

    [Fact]
    public async Task WriteOperationResultAsync_WithJsonOutput_WritesOperationInstanceId()
    {
        using var output = new StringWriter();

        await OutputFormatter.WriteOperationResultAsync(
            output,
            "abc",
            completed: true,
            OutputFormat.Json,
            TestContext.Current.CancellationToken);

        using var document = JsonDocument.Parse(output.ToString());

        Assert.Equal("completed", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("abc", document.RootElement.GetProperty("operationInstanceId").GetString());
        Assert.False(document.RootElement.TryGetProperty("operationLocation", out _));
    }
}
