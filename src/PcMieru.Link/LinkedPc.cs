namespace PcMieru.Link;

/// <summary>
/// The connection to one PC that was started from the USB stick. Requests go one at a time; status is asked every two seconds
/// (the device drops a silent connection) and a lost connection is remade with the same code, a limited number of times.
/// The code lives in memory only, until this object is closed.
/// </summary>
/// <remarks>
/// <see cref="StatusChanged"/> and <see cref="StateChanged"/> are raised on thread-pool threads, one at a time and in order.
/// A screen has to BeginInvoke. An exception from a handler is ignored. Nothing is raised for the caller's own close.
/// </remarks>
public sealed class LinkedPc : IAsyncDisposable
{
    private readonly string _address;
    private readonly int _port;
    private readonly string _language;
    private readonly LinkSettings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _life = new();
    private readonly Lock _lock = new();
    private string? _code;
    private LinkConnection? _connection;
    private long _connectedAt;
    private int _tries;
    private volatile bool _closed;

    private LinkedPc(string address, int port, string code, LinkLanguage language, LinkSettings settings)
    {
        _address = address;
        _port = port;
        _code = code;
        _language = language == LinkLanguage.Japanese ? "ja" : "en";
        _settings = settings;
    }

    public LinkInfo Info { get; private set; } = null!;

    public LinkStatus Status { get; private set; } = null!;

    public LinkState State { get; private set; } = LinkState.Connected;

    /// <summary>Why the connection was lost last; null while nothing has gone wrong.</summary>
    public LinkError? Error { get; private set; }

    public event Action<LinkStatus>? StatusChanged;

    public event Action<LinkState, LinkError?>? StateChanged;

    /// <summary>Call this only when a person pressed connect. A failure here is never retried: a wrong code counts at the device.</summary>
    /// <exception cref="LinkException">Why it did not connect.</exception>
    public static Task<LinkedPc> ConnectAsync(
        string address, int port, string code, LinkLanguage language, CancellationToken ct = default) =>
        ConnectAsync(address, port, code, language, LinkSettings.Product, ct);

    internal static async Task<LinkedPc> ConnectAsync(
        string address, int port, string code, LinkLanguage language, LinkSettings settings, CancellationToken ct)
    {
        if (code.Length != 8 || !code.All(char.IsAsciiDigit))
        {
            throw new LinkException(LinkError.BadCode);
        }

        var pc = new LinkedPc(address, port, code, language, settings);
        var (connection, info, status) = await pc.OpenReadyAsync(code, ct).ConfigureAwait(false);
        pc._connection = connection;
        pc._connectedAt = Environment.TickCount64;
        pc.Info = info;
        pc.Status = status;
        _ = Task.Run(pc.RunAsync, CancellationToken.None);
        return pc;
    }

    /// <summary>Starts "all" or the module with this key. <see cref="LinkError.Busy"/> when the device cannot.</summary>
    public Task StartAsync(string what, CancellationToken ct = default) =>
        AskAsync("start", ("what", what), false, _settings.Request, _ => true, ct);

    public Task CancelAsync(CancellationToken ct = default) =>
        AskAsync("cancel", null, false, _settings.Request, _ => true, ct);

    /// <summary>
    /// Starts the erase that was allowed at that PC. Sent once and never again. <see cref="LinkError.StartUnknown"/> when it was
    /// sent and not answered, or went wrong there; every other failure means that it did not start.
    /// </summary>
    public Task EraseAsync(LinkPermit permit, CancellationToken ct = default) => SendEraseAsync(
        permit.Id, () => Status.Erase?.Permit?.Id == permit.Id ? null : LinkError.NotAllowed, ct);

    /// <summary>The request itself. The tests send it without a look at the permit, because the device has to refuse it too.</summary>
    internal async Task SendEraseAsync(string permit, Func<LinkError?>? look, CancellationToken ct = default)
    {
        var sent = false;
        try
        {
            await AskAsync("erase", ("permit", permit), false, _settings.Request, _ => true, ct, () =>
            {
                if (look?.Invoke() is { } error)
                {
                    throw new LinkException(error);
                }

                sent = true;
            }).ConfigureAwait(false);
        }
        catch (Exception e) when (sent && e is not LinkException
        {
            Error: LinkError.NotAllowed or LinkError.Busy or LinkError.NotMeasured or LinkError.NotFound or LinkError.Private or LinkError.Refused,
        })
        {
            throw new LinkException(LinkError.StartUnknown);
        }
    }

    public Task<IReadOnlyList<LinkFile>> ResultsAsync(CancellationToken ct = default) =>
        AskAsync("results", null, false, _settings.Transfer, r => LinkReplies.Files(r.Body), ct);

    /// <summary>One of the files that <see cref="ResultsAsync"/> named, checked against its length and hash.</summary>
    public Task<byte[]> FileAsync(LinkFile file, CancellationToken ct = default) =>
        AskAsync("file", ("name", file.Name), true, _settings.Transfer, r => LinkReplies.Content(r, file.Name, file.Bytes, file.Sha256), ct);

    public Task<LinkPicture> PictureAsync(CancellationToken ct = default) =>
        AskAsync("picture", null, true, _settings.Request, LinkReplies.Picture, ct);

    /// <summary>Fetches the results and writes them into a new folder under <paramref name="root"/>.</summary>
    /// <exception cref="LinkException">Nothing was made: there are no results, or the folder cannot be created.</exception>
    public async Task<ListingResult> SaveListingAsync(string root, CancellationToken ct = default)
    {
        var files = await ResultsAsync(ct).ConfigureAwait(false);
        return await ListingFolder.SaveAsync(root, Info.Product ?? Info.Vendor, DateTime.Now, files, FileAsync, ct).ConfigureAwait(false);
    }

    /// <summary>Puts the erase records and screen pictures of this PC into the records folder under <paramref name="folder"/>.</summary>
    /// <exception cref="LinkException">The list could not be had, or the folder cannot be made.</exception>
    public async Task<RecordsResult> SaveRecordsAsync(string folder, CancellationToken ct = default)
    {
        var files = await ResultsAsync(ct).ConfigureAwait(false);
        return await ListingFolder.SaveRecordsAsync(folder, files, FileAsync, ct).ConfigureAwait(false);
    }

    private async Task<T> AskAsync<T>(
        string op, (string, string)? argument, bool content, TimeSpan timeout, Func<LinkReply, T> read, CancellationToken ct,
        Action? sending = null)
    {
        if (_closed)
        {
            throw new LinkException(LinkError.Closed);
        }

        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, _life.Token);
        await _gate.WaitAsync(either.Token).ConfigureAwait(false);
        try
        {
            var connection = Current ?? throw new LinkException(_closed ? LinkError.Closed : LinkError.Disconnected);
            sending?.Invoke(); // outside the try below: refusing here must not drop the connection
            LinkReply reply;
            try
            {
                reply = await connection.RequestAsync(op, argument, content, timeout, either.Token).ConfigureAwait(false);
                if (reply.Refusal is null)
                {
                    return read(reply);
                }
            }
            catch (LinkException e)
            {
                Lose(connection, e.Error);
                throw;
            }
            catch (OperationCanceledException)
            {
                // Half a request or half an answer is on the wire.
                Lose(connection, LinkError.Disconnected);
                throw;
            }

            throw new LinkException(reply.Refusal.Value);
        }
        finally
        {
            _gate.Release();
        }
    }

    private LinkConnection? Current
    {
        get
        {
            lock (_lock)
            {
                return _connection;
            }
        }
    }

    private void Lose(LinkConnection connection, LinkError error)
    {
        lock (_lock)
        {
            if (_connection != connection)
            {
                return;
            }

            _connection = null;
            Error = error;
            State = LinkState.Reconnecting;
        }

        connection.Dispose();
    }

    private async Task<(LinkConnection, LinkInfo, LinkStatus)> OpenReadyAsync(string code, CancellationToken ct)
    {
        var connection = await LinkConnection.OpenAsync(_address, _port, code, _settings, ct).ConfigureAwait(false);
        try
        {
            var hello = await connection.RequestAsync("hello", ("language", _language), false, _settings.Request, ct).ConfigureAwait(false);
            var info = hello.Refusal is { } a ? throw new LinkException(a) : LinkReplies.Info(hello.Body);
            var status = await connection.RequestAsync("status", null, false, _settings.Request, ct).ConfigureAwait(false);
            return (connection, info, status.Refusal is { } b ? throw new LinkException(b) : LinkReplies.Status(status.Body, info.Mode));
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private async Task RunAsync()
    {
        try
        {
            while (!_closed)
            {
                await Task.Delay(_settings.Poll, _life.Token).ConfigureAwait(false);
                if (Current is not null)
                {
                    try
                    {
                        var status = await AskAsync("status", null, false, _settings.Request, r => LinkReplies.Status(r.Body, Info.Mode), _life.Token)
                            .ConfigureAwait(false);
                        Take(status);
                    }
                    catch (LinkException)
                    {
                        // A broken connection is remade below; a refused status is asked again.
                    }
                }

                if (Current is null && !await ReconnectAsync().ConfigureAwait(false))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Closed by the caller.
        }
    }

    private async Task<bool> ReconnectAsync()
    {
        if (Environment.TickCount64 - _connectedAt >= _settings.Stable.TotalMilliseconds)
        {
            _tries = 0;
        }

        Raise(() => StateChanged?.Invoke(LinkState.Reconnecting, Error));
        while (_tries < _settings.ReconnectWaits.Count)
        {
            await Task.Delay(_settings.ReconnectWaits[_tries++], _life.Token).ConfigureAwait(false);
            if (_code is not { } code)
            {
                return false;
            }

            try
            {
                var (connection, info, status) = await OpenReadyAsync(code, _life.Token).ConfigureAwait(false);
                lock (_lock)
                {
                    if (_closed)
                    {
                        connection.Dispose();
                        return false;
                    }

                    _connection = connection;
                    _connectedAt = Environment.TickCount64;
                    Info = info;
                    State = LinkState.Connected;
                    Error = null;
                }

                Raise(() => StateChanged?.Invoke(LinkState.Connected, null));
                Take(status);
                return true;
            }
            catch (LinkException e)
            {
                Error = e.Error;
                // Asking again with a code the device refuses would use up its five tries.
                if (e.Error is LinkError.WrongCode or LinkError.NotTheDevice or LinkError.Version)
                {
                    break;
                }
            }
        }

        lock (_lock)
        {
            State = LinkState.Closed;
            _code = null;
        }

        Raise(() => StateChanged?.Invoke(LinkState.Closed, Error));
        _closed = true;
        return false;
    }

    private void Take(LinkStatus status)
    {
        if (!status.SameAs(Status))
        {
            Status = status;
            Raise(() => StatusChanged?.Invoke(status));
        }
    }

    private void Raise(Action raise)
    {
        if (_closed)
        {
            return;
        }

        try
        {
            raise();
        }
        catch (Exception)
        {
            // A fault of the screen must not stop the polling that keeps the connection.
        }
    }

    public ValueTask DisposeAsync()
    {
        _closed = true;
        _life.Cancel();
        LinkConnection? last;
        lock (_lock)
        {
            last = _connection;
            _connection = null;
            _code = null;
            State = LinkState.Closed;
        }

        last?.Dispose();
        return ValueTask.CompletedTask;
    }
}
