namespace Acmebot.App.Notifications;

internal class TeamsPayloadBuilder : IWebhookPayloadBuilder
{
    public object BuildCompleted(string certificateName, DateTimeOffset? expirationDate, IEnumerable<string> dnsNames, string acmeEndpoint)
        => BuildCard("A new certificate has been issued.",
        [
            new { title = "Certificate Name", value = certificateName },
            new { title = "Expiration Date", value = expirationDate },
            new { title = "ACME Endpoint", value = acmeEndpoint },
            new { title = "DNS Names", value = string.Join("\n", dnsNames) }
        ]);

    public object BuildFailed(string certificateName, IEnumerable<string> dnsNames)
        => BuildCard("Failed to issue a new certificate.",
        [
            new { title = "Certificate Name", value = certificateName },
            new { title = "DNS Names", value = string.Join("\n", dnsNames) }
        ]);

    private static object BuildCard(string text, object[] facts) => new
    {
        type = "message",
        attachments = new[]
        {
            new
            {
                contentType = "application/vnd.microsoft.card.adaptive",
                content = new
                {
                    type = "AdaptiveCard",
                    body = new object[]
                    {
                        new { type = "TextBlock", text, wrap = true },
                        new { type = "FactSet", facts }
                    }
                }
            }
        }
    };
}
