namespace Acmebot.App.Services;

internal static class LockNames
{
    public static string Account(Uri endpoint) => $"accounts/{endpoint.Host}";
}
