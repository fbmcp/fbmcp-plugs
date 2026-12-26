// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Fbmcp.Plugs.Sdk;

/// <summary>How fast a plug asks: the least time between two requests (null: the plug decides), and the waits before a request is tried again.</summary>
public sealed record HttpPace
{
    public TimeSpan? Between { get; init; }
    public IReadOnlyList<TimeSpan> Retries { get; init; } = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60)];

    /// <summary>The longest time without a byte before a request counts as lost.</summary>
    public TimeSpan Stall { get; init; } = TimeSpan.FromMinutes(5);
}

/// <summary>An answer that is not a success.</summary>
public sealed class HttpStatusException(HttpStatusCode status, string what) : Exception($"{what} answered {(int)status}")
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>
/// The only way a plug reaches the network. It calls only the hosts fbmcp-w allowed, also when a site redirects, and
/// only over https (plain http is for a test server on this machine). One request at a time.
/// </summary>
public sealed class PlugHttp : IDisposable
{
    public const string UserAgent = "data-reader/1.0";

    private const int MaxRedirects = 5;
    private const int MaxText = 32 * 1024 * 1024;

    private readonly HttpClient _client;
    private readonly HashSet<string> _hosts;
    private readonly HttpPace _pace;
    private TimeSpan _between;
    private long _last = long.MinValue;

    public PlugHttp(PlugRequest request, HttpPace pace)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(pace);
        _pace = pace;
        _between = pace.Between ?? TimeSpan.Zero;
        _hosts = new HashSet<string>(request.AllowedHosts ?? [], StringComparer.OrdinalIgnoreCase);
#pragma warning disable CA2000 // The client owns its handler.
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            CookieContainer = new CookieContainer(),
            ConnectTimeout = TimeSpan.FromSeconds(30),
            UseProxy = request.Proxy is { Length: > 0 },
        };
#pragma warning restore CA2000
        if (request.Proxy is { Length: > 0 } proxy)
        {
            handler.Proxy = new WebProxy(proxy) { Credentials = Credentials(request.ProxyAuthorization) };
        }
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    public int Requests { get; private set; }

    /// <summary>The bytes received, as sent by the sites (compressed).</summary>
    public long Bytes { get; private set; }

    /// <summary>Asks at least <paramref name="between"/> apart from now on, unless the pace is given.</summary>
    public void Slow(TimeSpan between)
    {
        if (_pace.Between is null) _between = between;
    }

    public void Dispose() => _client.Dispose();

    /// <summary>The answer as text, unpacked.</summary>
    public async Task<string> TextAsync(Uri url, CancellationToken ct, Action<HttpRequestMessage>? prepare = null)
    {
        using var body = new MemoryStream();
        await SendAsync(url, r =>
        {
            r.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
            prepare?.Invoke(r);
        }, async (response, stream, token) =>
        {
            body.SetLength(0);
            using Stream plain = response.Content.Headers.ContentEncoding.Contains("gzip")
                ? new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true) : stream;
            byte[] buffer = new byte[64 * 1024];
            int n;
            while ((n = await plain.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                if (body.Length + n > MaxText) throw new PlugException($"{Name(url)} answered with more than {MaxText / 1024 / 1024} MB");
                body.Write(buffer, 0, n);
            }
        }, ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length);
    }

    /// <summary>The answer as a file, byte for byte. The file appears only when it is complete.</summary>
    public async Task FileAsync(Uri url, string path, CancellationToken ct, Action<HttpRequestMessage>? prepare = null)
    {
        string partial = path + ".partial";
        await SendAsync(url, prepare, async (_, stream, token) =>
        {
            FileStream file = File.Create(partial);
            await using (file.ConfigureAwait(false))
            {
                await stream.CopyToAsync(file, 1024 * 1024, token).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        File.Move(partial, path, overwrite: true);
    }

    private async Task SendAsync(
        Uri url, Action<HttpRequestMessage>? prepare, Func<HttpResponseMessage, Stream, CancellationToken, Task> read, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            TimeSpan? again = attempt < _pace.Retries.Count ? _pace.Retries[attempt] : null;
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                stall.CancelAfter(_pace.Stall);
                using HttpResponseMessage response = await FollowAsync(url, prepare, stall.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    using Stream raw = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
                    using var counted = new CountingStream(raw, n =>
                    {
                        Bytes += n;
                        stall.CancelAfter(_pace.Stall);
                    });
                    await read(response, counted, stall.Token).ConfigureAwait(false);
                    if (response.Content.Headers.ContentLength is { } expected && counted.Total != expected)
                        throw new IOException($"{Name(url)} sent {counted.Total} of {expected} bytes");
                    return;
                }
                bool busy = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
                if (!busy || again is null) throw new HttpStatusException(response.StatusCode, Name(url));
                if (response.Headers.RetryAfter?.Delta is { } asked && asked > again) again = asked < TimeSpan.FromMinutes(10) ? asked : TimeSpan.FromMinutes(10);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                if (again is null) throw new PlugException($"{Name(url)} could not be read: {ex.Message}", ex);
            }
            await Task.Delay(again.Value, ct).ConfigureAwait(false);
        }
    }

    private async Task<HttpResponseMessage> FollowAsync(Uri url, Action<HttpRequestMessage>? prepare, CancellationToken ct)
    {
        Uri start = url;
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            Check(url);
            if (_last != long.MinValue && _between - TimeSpan.FromMilliseconds(Environment.TickCount64 - _last) is { Ticks: > 0 } wait)
                await Task.Delay(wait, ct).ConfigureAwait(false);
            _last = Environment.TickCount64;
            Requests++;
            using var message = new HttpRequestMessage(HttpMethod.Get, url);
            // Headers a plug adds (a token) go only to the host it asked, never to where that host redirects.
            if (url.Authority == start.Authority) prepare?.Invoke(message);
            HttpResponseMessage response = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is < 301 or > 308 || response.Headers.Location is not { } to) return response;
            response.Dispose();
            url = new Uri(url, to);
        }
        throw new PlugException($"{Name(start)} redirects too often");
    }

    private void Check(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps && !(url.Scheme == Uri.UriSchemeHttp && url.IsLoopback))
            throw new PlugException($"{Name(url)}: only https is allowed");
        if (!_hosts.Contains(url.Authority) && !(url.IsDefaultPort && _hosts.Contains($"{url.Host}:{url.Port.ToString(CultureInfo.InvariantCulture)}")))
            throw new PlugException($"the host '{url.Authority}' is not in this plug's allowedHosts");
    }

    /// <summary>A link for messages, without its query: that may hold a signature.</summary>
    public static string Name(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.GetLeftPart(UriPartial.Path);
    }

    private static NetworkCredential? Credentials(string? authorization)
    {
        if (authorization is not { Length: > 0 }) return null;
        if (!authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) throw new PlugException("the proxy authorization must be Basic");
        try
        {
            string[] parts = Encoding.UTF8.GetString(Convert.FromBase64String(authorization[6..].Trim())).Split(':', 2);
            return new NetworkCredential(parts[0], parts.Length > 1 ? parts[1] : "");
        }
        catch (FormatException ex)
        {
            throw new PlugException("the proxy authorization is not valid Basic text", ex);
        }
    }

    private sealed class CountingStream(Stream inner, Action<int> onRead) : Stream
    {
        public long Total { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        private int Count(int n)
        {
            Total += n;
            if (n > 0) onRead(n);
            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
