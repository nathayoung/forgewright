using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace WinUIMail.Core.Rendering;

/// <summary>A downloaded picture.</summary>
public sealed record RemoteImage(byte[] Data, string ContentType);

/// <summary>
/// Downloads the pictures of one email the person allowed. The sender's server sees that the picture was loaded, and
/// from which internet address, but nothing else: no cookies, no referrer, no app name. Only https is used, never an
/// address on the home or office network, and sizes are limited. Each picture is downloaded once.
/// </summary>
public sealed class RemoteImageLoader : IDisposable
{
    public const int MaxImageBytes = 8 * 1024 * 1024;
    public const int MaxTotalBytes = 40 * 1024 * 1024;
    public const int MaxImages = 200;
    private const int MaxRedirects = 5;
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(20);

    private static readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png", "image/jpeg", "image/jpg", "image/gif", "image/bmp", "image/webp", "image/x-icon", "image/vnd.microsoft.icon",
    };

    private readonly HttpClient _http;
    private readonly CancellationTokenSource _closed = new();
    private readonly SemaphoreSlim _slots = new(6, 6);
    private readonly Dictionary<string, Task<RemoteImage?>> _images = new(StringComparer.Ordinal);
    private long _total;

    /// <param name="handler">For tests; it must not follow redirects itself.</param>
    public RemoteImageLoader(HttpMessageHandler? handler = null) =>
        _http = new HttpClient(handler ?? NewHandler()) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>The picture, or null when it can't or mustn't be loaded. Never throws.</summary>
    public Task<RemoteImage?> GetAsync(string address)
    {
        if (RemoteImages.Loadable(address) is not { } uri) return Task.FromResult<RemoteImage?>(null);
        lock (_images)
        {
            if (_images.TryGetValue(uri.AbsoluteUri, out var known)) return known;
            if (_closed.IsCancellationRequested || _images.Count >= MaxImages) return Task.FromResult<RemoteImage?>(null);
            return _images[uri.AbsoluteUri] = Task.Run(() => LoadAsync(uri));
        }
    }

    /// <summary>
    /// The message with its pictures downloaded and put inside it, for the web browser and printing: the browser then
    /// contacts nobody, so its cookies aren't sent either.
    /// </summary>
    public async Task<string> EmbedAsync(string html)
    {
        var addresses = RemoteImages.Find(html);
        var images = await Task.WhenAll(addresses.Select(GetAsync)).ConfigureAwait(false);
        var byAddress = addresses.Zip(images).ToDictionary(x => x.First, x => x.Second);
        return RemoteImages.Replace(html, address => byAddress.GetValueOrDefault(address) is { } image
            ? $"data:{image.ContentType};base64,{Convert.ToBase64String(image.Data)}"
            : null);
    }

    private async Task<RemoteImage?> LoadAsync(Uri uri)
    {
        try
        {
            await _slots.WaitAsync(_closed.Token).ConfigureAwait(false);
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
                limit.CancelAfter(TimeLimit);
                return await DownloadAsync(uri, limit.Token).ConfigureAwait(false);
            }
            finally
            {
                _slots.Release();
            }
        }
        catch (Exception)
        {
            return null; // Offline, gone, too slow or closed: its description shows instead.
        }
    }

    private async Task<RemoteImage?> DownloadAsync(Uri uri, CancellationToken ct)
    {
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
            // Some servers refuse requests without one; this says nothing about Moth or this PC.
            request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (response.Headers.Location is not { } next ||
                    RemoteImages.Loadable(new Uri(uri, next).AbsoluteUri) is not { } target) return null;
                uri = target;
                continue;
            }

            var type = response.Content.Headers.ContentType?.MediaType;
            if (!response.IsSuccessStatusCode || type is null || !Types.Contains(type)) return null;
            if (response.Content.Headers.ContentLength > MaxImageBytes) return null;

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxImageBytes || Interlocked.Add(ref _total, read) > MaxTotalBytes) return null;
                buffer.Write(chunk, 0, read);
            }

            return new RemoteImage(buffer.ToArray(), type.ToLowerInvariant());
        }

        return null;
    }

    private static SocketsHttpHandler NewHandler() => new()
    {
        UseCookies = false,
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        ConnectCallback = ConnectAsync,
    };

    /// <summary>Connects only to public internet addresses, so an email can't make Moth call devices on this network.</summary>
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        var host = endpoint.Host.Trim('[', ']');
        var addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        // Behind a company proxy the connection goes to the proxy, which may well be on the local network.
        var asked = context.InitialRequestMessage.RequestUri?.IdnHost.Trim('[', ']');
        var viaProxy = !string.Equals(host, asked, StringComparison.OrdinalIgnoreCase);
        if (!viaProxy) addresses = addresses.Where(IsPublic).ToArray();
        if (addresses.Length == 0) throw new HttpRequestException("Not a public internet address.");

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, endpoint.Port, ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !(b[0] is 0 or 10 or 127 or >= 224
                     || (b[0] == 100 && b[1] is >= 64 and <= 127)
                     || (b[0] == 169 && b[1] == 254)
                     || (b[0] == 172 && b[1] is >= 16 and <= 31)
                     || (b[0] == 192 && b[1] == 168));
        }

        return (b[0] & 0xE0) == 0x20; // 2000::/3, the public part of IPv6
    }

    /// <summary>Stops downloads still running. Pictures already handed out stay valid.</summary>
    public void Dispose()
    {
        _closed.Cancel();
        _http.Dispose();
    }
}
