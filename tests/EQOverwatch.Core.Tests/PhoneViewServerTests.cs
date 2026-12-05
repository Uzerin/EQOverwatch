using System.Net;
using System.Net.Http;
using System.Text;
using EQOverwatch.Core.Phone;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class PhoneViewServerTests
{
    private static PhoneViewServer NewServer() => new((section, query) => Task.FromResult<object?>(section switch
    {
        "live" => new { name = "a <b>spider</b>", q = query.GetValueOrDefault("x") },
        "boom" => throw new InvalidOperationException("nope"),
        _ => null,
    }));

    [Fact]
    public async Task Every_request_needs_the_key_and_sections_come_back_as_json()
    {
        using PhoneViewServer server = NewServer();
        server.Start(0, "secretkey");
        Assert.True(server.IsRunning);

        Assert.Equal(403, (await server.RespondAsync("/")).Status);
        Assert.Equal(403, (await server.RespondAsync("/?k=wrong")).Status);
        Assert.Equal(403, (await server.RespondAsync("/manifest.json")).Status);
        Assert.Equal(403, (await server.RespondAsync("/api/live?k=secretkeyx")).Status);

        var page = await server.RespondAsync("/?k=secretkey");
        Assert.Equal(200, page.Status);
        Assert.StartsWith("text/html", page.Type, StringComparison.Ordinal);
        Assert.Contains("EQ Overwatch", Encoding.UTF8.GetString(page.Body), StringComparison.Ordinal);

        var manifest = await server.RespondAsync("/manifest.json?k=secretkey");
        Assert.Contains("\"start_url\":\"/?k=secretkey\"", Encoding.UTF8.GetString(manifest.Body), StringComparison.Ordinal);

        var live = await server.RespondAsync("/api/live?k=secretkey&x=a%20b");
        Assert.Equal(200, live.Status);
        using (var doc = System.Text.Json.JsonDocument.Parse(live.Body))
        {
            Assert.Equal("a <b>spider</b>", doc.RootElement.GetProperty("name").GetString());
            Assert.Equal("a b", doc.RootElement.GetProperty("q").GetString());
        }

        Assert.DoesNotContain("<b>", Encoding.UTF8.GetString(live.Body), StringComparison.Ordinal);

        Assert.Equal(404, (await server.RespondAsync("/api/nothing?k=secretkey")).Status);
        Assert.Equal(500, (await server.RespondAsync("/api/boom?k=secretkey")).Status);
        Assert.Equal(404, (await server.RespondAsync("/other?k=secretkey")).Status);
    }

    [Fact]
    public async Task It_answers_over_the_network_and_stops()
    {
        using PhoneViewServer server = NewServer();
        server.Start(0, "abc123");
        int port = server.Port;
        Assert.True(port > 0);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        HttpResponseMessage ok = await http.GetAsync($"http://127.0.0.1:{port}/api/live?k=abc123");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("no-store", ok.Headers.CacheControl?.ToString());
        Assert.Contains("spider", await ok.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync($"http://127.0.0.1:{port}/")).StatusCode);

        server.Stop();
        Assert.False(server.IsRunning);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync($"http://127.0.0.1:{port}/?k=abc123"));
    }

    [Fact]
    public void Links_keys_and_private_addresses()
    {
        Assert.Equal("http://192.168.1.20:8780/?k=abc", PhoneViewServer.Link("192.168.1.20", 8780, "abc"));
        Assert.Equal(string.Empty, PhoneViewServer.Link(null, 8780, "abc"));
        Assert.Matches("^[0-9a-f]{32}$", PhoneViewServer.NewKey());
        Assert.NotEqual(PhoneViewServer.NewKey(), PhoneViewServer.NewKey());
        Assert.True(PhoneViewServer.IsPrivate(IPAddress.Parse("192.168.0.5")));
        Assert.True(PhoneViewServer.IsPrivate(IPAddress.Parse("10.1.2.3")));
        Assert.True(PhoneViewServer.IsPrivate(IPAddress.Parse("172.20.0.1")));
        Assert.False(PhoneViewServer.IsPrivate(IPAddress.Parse("172.32.0.1")));
        Assert.False(PhoneViewServer.IsPrivate(IPAddress.Parse("8.8.8.8")));
        Assert.Equal("a b", PhoneViewServer.ParseQuery("q=a+b&k=1")["q"]);
    }
}
