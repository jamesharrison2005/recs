using System.Net;
using Recs.Seeder.Iom;

namespace Recs.Tests.Seeding;

public class VenueLivenessCheckerTests
{
    [Fact]
    public async Task CheckCatalogAsync_Flags404AndDnsErrors_WhileTreating403And503AsUnverified()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            var host = req.RequestUri!.Host;
            return host switch
            {
                "open-venue.im" => new HttpResponseMessage(HttpStatusCode.OK),
                "head-blocked.im" when req.Method == HttpMethod.Head => new HttpResponseMessage(HttpStatusCode.MethodNotAllowed),
                "head-blocked.im" => new HttpResponseMessage(HttpStatusCode.OK),
                "gone-pub.im" => new HttpResponseMessage(HttpStatusCode.NotFound),
                "deleted-bar.im" => new HttpResponseMessage(HttpStatusCode.Gone),
                "dead-domain.im" => throw new HttpRequestException(HttpRequestError.NameResolutionError, "No such host"),
                "waf-protected.im" => new HttpResponseMessage(HttpStatusCode.Forbidden),
                "temp-down.im" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                _ => new HttpResponseMessage(HttpStatusCode.OK)
            };
        });

        using var httpClient = new HttpClient(handler);
        var checker = new VenueLivenessChecker(httpClient, maxConcurrency: 4);

        var doc = new IomCatalogDocument
        {
            Source = "osm-overpass",
            Items =
            [
                new IomCatalogItem { ExternalId = "n1", Name = "Open Cafe", Town = "Douglas", SourceUrl = "https://open-venue.im" },
                new IomCatalogItem { ExternalId = "n2", Name = "HEAD Fallback Bistro", Town = "Peel", SourceUrl = "https://head-blocked.im" },
                new IomCatalogItem { ExternalId = "n3", Name = "Gone Pub", Town = "Douglas", SourceUrl = "https://gone-pub.im" },
                new IomCatalogItem { ExternalId = "n4", Name = "Deleted Bar", Town = "Ramsey", SourceUrl = "https://deleted-bar.im" },
                new IomCatalogItem { ExternalId = "n5", Name = "Dead Domain Tavern", Town = "Douglas", SourceUrl = "https://dead-domain.im" },
                new IomCatalogItem { ExternalId = "n6", Name = "WAF Protected Pub", Town = "Douglas", SourceUrl = "https://waf-protected.im" },
                new IomCatalogItem { ExternalId = "n7", Name = "Temp Down Restaurant", Town = "Castletown", SourceUrl = "https://temp-down.im" },
                new IomCatalogItem { ExternalId = "n8", Name = "No Website Pub", Town = "Peel", SourceUrl = null }
            ]
        };

        var report = await checker.CheckCatalogAsync([doc]);

        Assert.Equal(7, report.TotalWithUrl);
        Assert.Equal(2, report.ReachableCount);
        Assert.Equal(2, report.UnverifiedCount);
        Assert.Equal(3, report.SuspectClosedCount);

        var suspectNames = report.SuspectClosed.Select(s => s.Name).ToList();
        Assert.Contains("Gone Pub", suspectNames);
        Assert.Contains("Deleted Bar", suspectNames);
        Assert.Contains("Dead Domain Tavern", suspectNames);
        Assert.DoesNotContain("WAF Protected Pub", suspectNames);
        Assert.DoesNotContain("Temp Down Restaurant", suspectNames);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_responder(request));
    }
}
