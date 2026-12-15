// Provenance: ported from the owner's pl-cloud src/PartsLife.Update/UpdateHttp.cs (Parts Life, MIT, same owner; see NOTICE.txt).
// What is new here: this file is the only one of the repo that names System.Net.Http (NoNetworkTests keeps it so); redirects are refused with their own reasons
// (another host, a downgrade, a user name, too many); a zip address is refused before anything is sent; every failure of the library is turned into an
// UpdateHttpException so that the caller never sees an HTTP type; the comments are in English.
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace PcMieru.Update.Feed;

/// <summary>
/// The HTTP client of the feed (DESIGN-B 3.1): GET only, to the addresses of <see cref="UpdateEndpoints"/> only. Redirects are followed by hand, at most
/// <see cref="MaxRedirects"/>, each hop checked against the list before it is requested. No cookie, no credential, nothing but User-Agent and Accept goes
/// out. Every body is read with a limit and the limit is counted on the bytes that arrive, not on what the server says.
/// </summary>
public sealed class UpdateHttp : IFeedTransport
{
    /// <summary>The API's JSON (a release with a few assets is a few KB; the old client's cap).</summary>
    public const int MaxJsonBytes = 1024 * 1024;

    /// <summary>The most redirects followed for one request.</summary>
    public const int MaxRedirects = 5;

    /// <summary>How long the API request may take, all hops together.</summary>
    public static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How long one small asset may take, all hops together.</summary>
    public static readonly TimeSpan AssetTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long the zip may take in all, hops included. It is a cap and not the thing that ends a slow download (that is <see cref="ZipStallTimeout"/>): since the person can cancel a download
    /// it is two hours, enough for a slow line (82 MB at 91 KB/s, which the old 15 minutes could never finish).
    /// </summary>
    public static readonly TimeSpan ZipTimeout = TimeSpan.FromHours(2);

    /// <summary>How long the zip may go without one byte arriving (the request and its redirects count too) before the download is given up as "no answer in time".</summary>
    public static readonly TimeSpan ZipStallTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The least time between two progress reports of a download (a final one is sent when the body is complete).</summary>
    public static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(200);

    private readonly HttpClient _client;
    private readonly string _userAgent;
    private readonly TimeSpan _apiTimeout;
    private readonly TimeSpan _assetTimeout;
    private readonly TimeSpan _zipTimeout;
    private readonly TimeSpan _zipStallTimeout;
    private readonly TimeProvider _clock;

    /// <param name="version">The running version ("0.5.0"): the User-Agent is "PCMieru/0.5.0".</param>
    /// <param name="handler">A handler of the caller's own (a test's fake); null makes <see cref="CreateDefaultHandler"/>. It is disposed with this object.</param>
    /// <param name="clock">What "now" is for the date form of Retry-After (a date minus now), and the time source of the zip's two limits and of the progress interval (its timers and its timestamp). The service passes its own clock; a test passes a manual one and asserts exactly, with no real wait.</param>
    /// <param name="zipTimeout">The overall cap of the zip (default <see cref="ZipTimeout"/>).</param>
    /// <param name="zipStallTimeout">How long the zip may go without a byte (default <see cref="ZipStallTimeout"/>).</param>
    public UpdateHttp(string version, HttpMessageHandler? handler = null, TimeSpan? apiTimeout = null, TimeSpan? assetTimeout = null, TimeProvider? clock = null, TimeSpan? zipTimeout = null, TimeSpan? zipStallTimeout = null)
    {
        // The timeouts are per request, kept by this class (a linked token); the client's own timeout is off so that a body being read is not cut by it.
        _client = new HttpClient(handler ?? CreateDefaultHandler(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        _userAgent = "PCMieru/" + version;
        _apiTimeout = apiTimeout ?? ApiTimeout;
        _assetTimeout = assetTimeout ?? AssetTimeout;
        _zipTimeout = zipTimeout ?? ZipTimeout;
        _zipStallTimeout = zipStallTimeout ?? ZipStallTimeout;
        _clock = clock ?? TimeProvider.System;
        FeedTraffic.CountClient();
    }

    /// <summary>
    /// The handler of a real run. No redirect by itself (the hops are checked here), no cookie jar, no credential, no proxy login, and **no automatic
    /// decompression**: AutomaticDecompression stays None, so Brotli is never asked for and never decoded. Directory.Build.props suppresses the audit advisory
    /// GHSA-p3jp-9v83-76w9 (the Brotli decoder of the 10.0.9 runtime) on exactly that promise; a test of the repo reads this line and the props.
    /// </summary>
    public static SocketsHttpHandler CreateDefaultHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        PreAuthenticate = false,
        Credentials = null,
        ConnectTimeout = TimeSpan.FromSeconds(20),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    };

    public async Task<string> GetLatestReleaseJsonAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_apiTimeout);
        try
        {
            var url = UpdateEndpoints.LatestRelease;
            using var response = await SendFollowingAsync(url, "application/vnd.github+json", u => UpdateEndpoints.IsAllowedApi(u), cts.Token).ConfigureAwait(false);
            var bytes = await ReadCappedAsync(response, MaxJsonBytes, cts.Token).ConfigureAwait(false);
            return System.Text.Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (Translate(ex, ct) is { } translated)
        {
            throw translated;
        }
    }

    public async Task<byte[]> GetSmallAssetAsync(Uri url, long declaredSize, int maxBytes, CancellationToken ct)
    {
        // The zip is the one file this client must never ask for (a later step downloads it, with a client of its own rules).
        if (url.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("the feed client does not download a zip");
        }

        // The first address is this repo's download address too (the caller builds it from the tag and the name, but this class does not trust that):
        // only the hops after it may go to the release-asset hosts.
        if (!UpdateEndpoints.IsPlain(url) || !url.AbsoluteUri.StartsWith(UpdateEndpoints.DownloadPrefix, StringComparison.Ordinal))
        {
            throw Refusal(url);
        }

        if (declaredSize > maxBytes)
        {
            throw new UpdateHttpException(UpdateRefusal.AssetTooLarge, $"the release says the file is {declaredSize} bytes, over {maxBytes}");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_assetTimeout);
        try
        {
            using var response = await SendFollowingAsync(url, "application/octet-stream", u => UpdateEndpoints.IsAllowedDownloadHop(u, url), cts.Token).ConfigureAwait(false);
            return await ReadCappedAsync(response, maxBytes, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (Translate(ex, ct) is { } translated)
        {
            throw translated;
        }
    }

    public async Task<AssetDownload> DownloadAssetAsync(Uri url, long declaredSize, long maxBytes, Stream destination, CancellationToken ct, IProgress<long>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(destination);

        // The same first-address rule as a small asset: this repo's download address of a tag and a name; only the hops after it may go to the release-asset hosts.
        if (!UpdateEndpoints.IsPlain(url) || !url.AbsoluteUri.StartsWith(UpdateEndpoints.DownloadPrefix, StringComparison.Ordinal))
        {
            throw Refusal(url);
        }

        if (declaredSize > maxBytes)
        {
            throw new UpdateHttpException(UpdateRefusal.AssetTooLarge, $"the release says the file is {declaredSize} bytes, over {maxBytes}");
        }

        // Two limits, both on this object's clock: the overall cap, and "no byte for a while" (re-armed by every read that returns bytes; the request and its redirects are inside it too).
        using var overall = new CancellationTokenSource(_zipTimeout, _clock);
        using var stall = new CancellationTokenSource(_zipStallTimeout, _clock);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, overall.Token, stall.Token);
        try
        {
            using var response = await SendFollowingAsync(url, "application/octet-stream", u => UpdateEndpoints.IsAllowedDownloadHop(u, url), cts.Token).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength is { } declared && declared > maxBytes)
            {
                throw new UpdateHttpException(UpdateRefusal.BodyTooLarge, $"the answer says it is {declared} bytes, over {maxBytes}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            var chunk = new byte[80 * 1024];
            long total = 0;
            long lastReported = -1;
            var lastStamp = _clock.GetTimestamp();
            int read;
            while ((read = await stream.ReadAsync(chunk, cts.Token).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    throw new UpdateHttpException(UpdateRefusal.BodyTooLarge, $"the answer is longer than {maxBytes} bytes");
                }

                hash.AppendData(chunk, 0, read);
                await WriteAsync(destination, chunk.AsMemory(0, read), cts.Token).ConfigureAwait(false);
                stall.CancelAfter(_zipStallTimeout); // a byte arrived: the stall clock starts again

                if (progress is not null)
                {
                    var stamp = _clock.GetTimestamp();
                    if (_clock.GetElapsedTime(lastStamp, stamp) >= ProgressInterval)
                    {
                        progress.Report(total);
                        lastReported = total;
                        lastStamp = stamp;
                    }
                }
            }

            if (progress is not null && total != lastReported)
            {
                progress.Report(total); // the body is complete: the last number is always the whole of it
            }

            try
            {
                await destination.FlushAsync(cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new UpdateHttpException(UpdateRefusal.StageFailed, "the downloaded file could not be written: " + ex.Message, ex);
            }

            return new AssetDownload(total, Convert.ToHexStringLower(hash.GetHashAndReset()));
        }
        catch (Exception ex) when (Translate(ex, ct) is { } translated)
        {
            throw translated;
        }
    }

    /// <summary>A failure to write is the disk's, not the network's: it must not be taken for "no answer".</summary>
    private static async Task WriteAsync(Stream destination, ReadOnlyMemory<byte> bytes, CancellationToken ct)
    {
        try
        {
            await destination.WriteAsync(bytes, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateHttpException(UpdateRefusal.StageFailed, "the downloaded file could not be written: " + ex.Message, ex);
        }
    }

    public void Dispose() => _client.Dispose();

    /// <summary>
    /// GET with the redirects followed by hand. Each address, the first and every hop, must pass <paramref name="allowed"/> before it is requested.
    /// The request carries User-Agent and Accept and nothing else.
    /// </summary>
    private async Task<HttpResponseMessage> SendFollowingAsync(Uri url, string accept, Func<Uri, bool> allowed, CancellationToken ct)
    {
        for (var hop = 0; ; hop++)
        {
            if (!allowed(url))
            {
                throw Refusal(url);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd(_userAgent);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));

            FeedTraffic.CountRequest();
            var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            try
            {
                var code = (int)response.StatusCode;
                if (code is 301 or 302 or 303 or 307 or 308)
                {
                    if (response.Headers.Location is not { } location)
                    {
                        throw new UpdateHttpException(UpdateRefusal.RedirectMissingLocation, "a redirect without a Location");
                    }

                    if (hop >= MaxRedirects)
                    {
                        throw new UpdateHttpException(UpdateRefusal.RedirectTooMany, $"more than {MaxRedirects} redirects");
                    }

                    url = location.IsAbsoluteUri ? location : new Uri(url, location);
                    response.Dispose();
                    continue;
                }

                if (UpdateSchedule.IsRateLimited(code))
                {
                    throw new RateLimitedException(RetryAfterOf(response, _clock.GetUtcNow()), ResetOf(response));
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new UpdateHttpException(UpdateRefusal.HttpError, $"HTTP {code}");
                }

                return response;
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
    }

    /// <summary>The reason a hop to <paramref name="url"/> is refused: which rule it broke.</summary>
    private static UpdateHttpException Refusal(Uri url)
    {
        if (url.IsAbsoluteUri && url.UserInfo.Length > 0)
        {
            return new UpdateHttpException(UpdateRefusal.RedirectCredentials, "an address with a user name or password");
        }

        if (url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttp)
        {
            return new UpdateHttpException(UpdateRefusal.RedirectDowngrade, "a redirect from https to http");
        }

        return new UpdateHttpException(UpdateRefusal.RedirectHostNotAllowed, "an address that is not on the list: " + (url.IsAbsoluteUri ? url.IdnHost : url.OriginalString));
    }

    /// <summary>
    /// Reads the body, at most <paramref name="max"/> bytes. A longer Content-Length is refused before a byte is read, and the bytes that really arrive are counted
    /// (a server that lies about, or leaves out, the length gets no more room).
    /// </summary>
    private static async Task<byte[]> ReadCappedAsync(HttpResponseMessage response, int max, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is { } declared && declared > max)
        {
            throw new UpdateHttpException(UpdateRefusal.BodyTooLarge, $"the answer says it is {declared} bytes, over {max}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > max)
            {
                throw new UpdateHttpException(UpdateRefusal.BodyTooLarge, $"the answer is longer than {max} bytes");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>Retry-After as the library reads it: a delay, or a date minus <paramref name="now"/> (the clock of this object, so a test can say exactly).</summary>
    private static TimeSpan? RetryAfterOf(HttpResponseMessage response, DateTimeOffset now)
    {
        var after = response.Headers.RetryAfter;
        if (after is null)
        {
            return null;
        }

        if (after.Delta is { } delta)
        {
            return delta;
        }

        return after.Date is { } date ? date - now : null;
    }

    /// <summary>x-ratelimit-reset (Unix seconds), only when x-ratelimit-remaining says 0.</summary>
    private static DateTimeOffset? ResetOf(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) || remaining.FirstOrDefault()?.Trim() != "0")
        {
            return null;
        }

        if (response.Headers.TryGetValues("X-RateLimit-Reset", out var reset)
            && long.TryParse(reset.FirstOrDefault(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            && seconds > 0 && seconds < 253402300799L)
        {
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        }

        return null;
    }

    /// <summary>
    /// Turns what the library throws into what this class promises: an <see cref="UpdateHttpException"/> (or the caller's own cancellation, left alone). Null
    /// means "not mine, let it pass" (our own exceptions, and the caller's cancellation).
    /// </summary>
    private static Exception? Translate(Exception ex, CancellationToken caller)
    {
        switch (ex)
        {
            case UpdateHttpException or RateLimitedException or InvalidOperationException:
                return null;
            case OperationCanceledException when caller.IsCancellationRequested:
                return null;
            case OperationCanceledException:
                return new UpdateHttpException(UpdateRefusal.NetworkFailure, "no answer in time", ex);
            case HttpRequestException or IOException:
                return new UpdateHttpException(UpdateRefusal.NetworkFailure, "no answer: " + ex.Message, ex);
            default:
                return null;
        }
    }
}
