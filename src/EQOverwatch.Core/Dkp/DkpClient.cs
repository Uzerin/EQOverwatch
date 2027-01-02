using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EQOverwatch.Core.Dkp;

/// <summary>Talks to the real service. Never sends the sharing ids: the key is made for one guild.</summary>
public sealed class HttpDkpClient : IDkpClient
{
    private readonly HttpClient _http;
    private readonly Uri _base;

    public HttpDkpClient(HttpClient http, string address = Drops.HttpSharedDropsService.DefaultAddress)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _base = new Uri(new Uri(address.EndsWith('/') ? address : address + "/"), "v1/dkp/");
    }

    public static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    public Task<JsonElement> PostAsync(string path, DkpCaller caller, object body) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Post, new Uri(_base, path)) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") }, caller);

    public Task<JsonElement> GetAsync(string path, DkpCaller caller) => SendAsync(new HttpRequestMessage(HttpMethod.Get, new Uri(_base, path)), caller);

    private async Task<JsonElement> SendAsync(HttpRequestMessage request, DkpCaller caller)
    {
        using (request)
        {
            request.Headers.Add("X-Dkp-Key", caller.Key);
            if (!string.IsNullOrEmpty(caller.ActingAs))
            {
                request.Headers.Add("X-Dkp-As", caller.ActingAs);
            }

            using HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            JsonElement root = default;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(text);
                root = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
            }

            if (response.IsSuccessStatusCode && root.ValueKind == JsonValueKind.Object)
            {
                return root;
            }

            string message = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out JsonElement error) && error.GetString() is { Length: > 0 } said
                ? said
                : $"The Overwatch service answered {(int)response.StatusCode}.";
            bool old = response.StatusCode == System.Net.HttpStatusCode.NotFound && message == "Not found.";
            throw new DkpRefusedException(old ? "The service doesn't have Guild DKP yet." : message, (int)response.StatusCode);
        }
    }
}
