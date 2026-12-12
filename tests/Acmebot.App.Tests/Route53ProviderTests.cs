using Acmebot.App.Providers;

using Amazon;
using Amazon.Route53;
using Amazon.Route53.Model;
using Amazon.Runtime;

using Xunit;

namespace Acmebot.App.Tests;

public sealed class Route53ProviderTests
{
    [Fact]
    public async Task DeleteTxtRecordAsync_IgnoresNameCasingAndDeletesOnlyTheMatchingTxtSet()
    {
        var zone = new DnsZone { Id = "zone", Name = "example.com" };
        var txt = new ResourceRecordSet { Name = "_acme-challenge.www.example.com.", Type = RRType.TXT };
        using var client = new RecordingClient([
            txt,
            new ResourceRecordSet { Name = txt.Name, Type = RRType.A },
            new ResourceRecordSet { Name = "_acme-challenge.other.example.com.", Type = RRType.TXT }
        ]);
        var provider = new Route53Provider(client);

        await provider.DeleteTxtRecordAsync(zone, "_acme-challenge.WWW", TestContext.Current.CancellationToken);

        var change = Assert.Single(client.Changes);
        Assert.Equal(ChangeAction.DELETE, change.Action);
        Assert.Same(txt, change.ResourceRecordSet);
    }

    private sealed class RecordingClient(List<ResourceRecordSet> records)
        : AmazonRoute53Client(new AnonymousAWSCredentials(), RegionEndpoint.USEast1)
    {
        public List<Change> Changes { get; } = [];

        public override Task<ListResourceRecordSetsResponse> ListResourceRecordSetsAsync(ListResourceRecordSetsRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new ListResourceRecordSetsResponse { ResourceRecordSets = records });

        public override Task<ChangeResourceRecordSetsResponse> ChangeResourceRecordSetsAsync(ChangeResourceRecordSetsRequest request, CancellationToken cancellationToken = default)
        {
            Changes.AddRange(request.ChangeBatch.Changes);
            return Task.FromResult(new ChangeResourceRecordSetsResponse());
        }
    }
}
