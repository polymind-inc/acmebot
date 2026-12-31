using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;

namespace Acmebot.App.Tests;

internal static class AcmeTestResponses
{
    public static HttpResponseMessage Create(HttpRequestMessage request)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.Add("Replay-Nonce", Base64Url.EncodeToString(Guid.NewGuid().ToByteArray()));
        if (request.RequestUri!.AbsolutePath == "/directory")
        {
            response.Content = JsonContent.Create(new
            {
                newNonce = "https://acme.example/nonce",
                newAccount = "https://acme.example/account",
                newOrder = "https://acme.example/order"
            });
        }

        return response;
    }
}
