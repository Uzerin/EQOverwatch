using System.Net;
using System.Text;
using System.Text.Json;
using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class NotMobsReportTests
{
    [Fact]
    public async Task A_long_list_goes_in_requests_the_service_takes()
    {
        var handler = new RecordingHandler();
        var service = new HttpSharedDropsService(new HttpClient(handler));
        List<string> hashes = Enumerable.Range(0, 1201).Select(i => i.ToString("x64", System.Globalization.CultureInfo.InvariantCulture)).ToList();

        await service.ReportNotMobsAsync("frostreaver", "install1", "key1", hashes);

        Assert.Equal(new[] { 500, 500, 201 }, handler.Counts);
        Assert.All(handler.Sizes, size => Assert.True(size < 64 * 1024));
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<int> Counts { get; } = new();

        public List<int> Sizes { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Sizes.Add(Encoding.UTF8.GetByteCount(body));
            using JsonDocument doc = JsonDocument.Parse(body);
            Counts.Add(doc.RootElement.GetProperty("h").GetArrayLength());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json") };
        }
    }
}
