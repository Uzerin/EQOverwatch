using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EQOverwatch.Core.Phone;

/// <summary>
/// The phone view: a small read-only web server on this PC that a phone on the same home network opens by scanning a QR code. Every
/// request needs the private key from that code. The page asks <c>/api/&lt;section&gt;</c> for JSON, which <see cref="Handler"/> builds.
/// </summary>
public sealed class PhoneViewServer : IDisposable
{
    public const int DefaultPort = 8780;
    private const int MaxRequestBytes = 8192;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Func<string, IReadOnlyDictionary<string, string>, Task<object?>> _handler;
    private TcpListener? _listener;
    private CancellationTokenSource? _stop;
    private string _key = string.Empty;

    /// <param name="handler">Builds a section's data (section name, query values); null gives 404.</param>
    public PhoneViewServer(Func<string, IReadOnlyDictionary<string, string>, Task<object?>> handler) => _handler = handler;

    public Func<string, IReadOnlyDictionary<string, string>, Task<object?>> Handler => _handler;

    /// <summary>Raised (on a network thread) for each request that carried the right key: a phone reached this PC.</summary>
    public event Action? Connected;

    /// <summary>The port it listens on while running (0 when stopped).</summary>
    public int Port { get; private set; }

    public bool IsRunning => _listener is not null;

    /// <summary>Starts listening on every network of this PC. Port 0 picks a free one (tests). Throws when the port is taken.</summary>
    public void Start(int port, string key)
    {
        Stop();
        _key = key;
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        _listener = listener;
        _stop = new CancellationTokenSource();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = AcceptLoopAsync(listener, _stop.Token);
    }

    public void Stop()
    {
        _stop?.Cancel();
        _stop?.Dispose();
        _stop = null;
        _listener?.Stop();
        _listener = null;
        Port = 0;
    }

    public void Dispose() => Stop();

    /// <summary>A new private key for the phone link.</summary>
    public static string NewKey() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>The address a phone on the home network reaches: http://192.168.1.20:8780/?k=key.</summary>
    public static string Link(string? address, int port, string key) =>
        string.IsNullOrEmpty(address) ? string.Empty : $"http://{address}:{port}/?k={key}";

    /// <summary>This PC's address on its home network (a private IPv4 on an adapter that is up and has a gateway), or null.</summary>
    public static string? LocalAddress()
    {
        try
        {
            var found = new List<IPAddress>();
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                IPInterfaceProperties props = nic.GetIPProperties();
                bool gateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                foreach (UnicastIPAddressInformation a in props.UnicastAddresses)
                {
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(a.Address) && gateway)
                    {
                        found.Add(a.Address);
                    }
                }
            }

            return found.FirstOrDefault()?.ToString();
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    /// <summary>10.x, 172.16-31.x and 192.168.x addresses.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        byte[] b = address.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168));
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            _ = ServeAsync(client, token);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                NetworkStream stream = client.GetStream();
                string? target = await ReadTargetAsync(stream, timeout.Token).ConfigureAwait(false);
                (int status, string type, byte[] body) = target is null
                    ? (400, "text/plain", Encoding.UTF8.GetBytes("Bad request"))
                    : await RespondAsync(target).ConfigureAwait(false);
                string head = $"HTTP/1.1 {status} {Reason(status)}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\n" +
                              "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), timeout.Token).ConfigureAwait(false);
                await stream.WriteAsync(body, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // the phone went away
            }
        }
    }

    /// <summary>The path and query of a GET request ("/api/live?k=…"), or null when it is not one.</summary>
    private static async Task<string?> ReadTargetAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[MaxRequestBytes];
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read), token).ConfigureAwait(false);
            if (n == 0)
            {
                break;
            }

            read += n;
            if (Encoding.ASCII.GetString(buffer, 0, read).Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                break;
            }
        }

        string text = Encoding.ASCII.GetString(buffer, 0, read);
        int lineEnd = text.IndexOf("\r\n", StringComparison.Ordinal);
        string[] parts = (lineEnd < 0 ? text : text[..lineEnd]).Split(' ');
        return parts.Length >= 2 && parts[0] == "GET" && parts[1].StartsWith('/') ? parts[1] : null;
    }

    /// <summary>Answers one request target (public for tests).</summary>
    public async Task<(int Status, string Type, byte[] Body)> RespondAsync(string target)
    {
        int q = target.IndexOf('?');
        string path = q < 0 ? target : target[..q];
        IReadOnlyDictionary<string, string> query = ParseQuery(q < 0 ? string.Empty : target[(q + 1)..]);
        if (!query.TryGetValue("k", out string? key) || !KeyMatches(key))
        {
            return (403, "text/plain; charset=utf-8",
                Encoding.UTF8.GetBytes("This link is not valid. Scan the QR code on EQ Overwatch's Settings, Sharing tab again."));
        }

        Connected?.Invoke();
        if (path == "/manifest.json")
        {
            return (200, "application/manifest+json", Encoding.UTF8.GetBytes(PhoneViewPage.Manifest(_key)));
        }

        if (path == "/")
        {
            return (200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(PhoneViewPage.Html));
        }

        if (path.StartsWith("/api/", StringComparison.Ordinal))
        {
            object? data;
            try
            {
                data = await _handler(path["/api/".Length..], query).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return (500, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("The app could not read that."));
            }

            return data is null
                ? (404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not found"))
                : (200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(data, Json));
        }

        return (404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not found"));
    }

    private bool KeyMatches(string key) =>
        _key.Length > 0 && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(_key));

    public static IReadOnlyDictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string name = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
            string value = eq < 0 ? string.Empty : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            values[name] = value;
        }

        return values;
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        _ => "Internal Server Error",
    };
}
