namespace PcMieru.Gui;

/// <summary>
/// Details (path, product, signature...) are slower than a sample, so they are asked for one process at a time, off the
/// UI thread, and remembered. <see cref="TryGet"/> never blocks: it returns what is known and starts the lookup for the
/// rest; <see cref="Loaded"/> fires on the UI thread when an answer arrives.
/// </summary>
internal sealed class DetailsCache
{
    private const int Capacity = 256;

    private readonly IProcessDetailsProvider _provider;
    private readonly Control _owner;
    private readonly Dictionary<ProcessKey, ProcessDetails> _done = [];
    private readonly HashSet<ProcessKey> _pending = [];

    private readonly Action<Action> _post;

    /// <param name="post">How an answer is handed to the owner's UI thread (default: the owner's BeginInvoke). A test seam: it lets a test make the post fail the way a window going away does.</param>
    public DetailsCache(IProcessDetailsProvider provider, Control owner, Action<Action>? post = null)
    {
        _provider = provider;
        _owner = owner;
        _post = post ?? (a => owner.BeginInvoke(a));
    }

    public event Action<ProcessKey>? Loaded;

    public ProcessDetails? TryGet(ProcessKey key)
    {
        if (_done.TryGetValue(key, out var found))
        {
            return found;
        }

        bool added;
        lock (_pending)
        {
            added = _pending.Add(key);
        }

        if (added)
        {
            _ = Fetch(key);
        }

        return null;
    }

    public void Forget(ProcessKey key) => _done.Remove(key);

    private async Task Fetch(ProcessKey key)
    {
        ProcessDetails? details = null;
        try
        {
            details = await Task.Run(() => _provider.GetAsync(key)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A process that vanished or cannot be opened is a normal answer, not an error to show.
        }

        void Done()
        {
            lock (_pending)
            {
                _pending.Remove(key);
            }

            if (details is null || _owner.IsDisposed || _owner.Disposing)
            {
                return;
            }

            if (_done.Count >= Capacity)
            {
                _done.Clear();
            }

            _done[key] = details;
            Loaded?.Invoke(key);
        }

        // Answers come back on the owner's UI thread. Without a window handle there is no UI thread to hand them to: applying them here would change the caches and fire Loaded off the UI thread, so the answer is
        // dropped (the key is only taken off the pending set, under its lock, so a later TryGet asks again once the window exists).
        if (_owner.IsDisposed || !_owner.IsHandleCreated)
        {
            lock (_pending)
            {
                _pending.Remove(key);
            }

            return;
        }

        try
        {
            _post(Done);
        }
        catch (InvalidOperationException)
        {
            // The page was released before the answer could be posted (or its handle went away between the check and the post): the key leaves the pending set, or a later ask would never fetch it again.
            lock (_pending)
            {
                _pending.Remove(key);
            }
        }
    }
}
