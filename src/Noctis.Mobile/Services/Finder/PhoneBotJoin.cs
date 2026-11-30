using FreeMusicFinder;

namespace Noctis.Mobile.Services.Finder;

/// <summary>
/// Owner #314: a bot that answers "join our channel first" gets its channel joined by the app, as the computer does
/// (#190). A bot is tried at most every ten minutes; a join that does not work is said once.
/// </summary>
internal sealed class PhoneBotJoin : IDisposable
{
    private readonly Func<string, string, IReadOnlyList<string>, CancellationToken, Task<bool>> _join;
    private readonly Action<string> _log;
    private readonly Action<string> _notify;
    private readonly Func<DateTimeOffset> _now;
    private readonly Dictionary<string, DateTimeOffset> _tried = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _said = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();

    /// <summary>The join under way (tests await it).</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    /// <param name="join">Bot, provider, links: true when a channel was joined.</param>
    public PhoneBotJoin(Func<string, string, IReadOnlyList<string>, CancellationToken, Task<bool>> join, Action<string> log,
        Action<string> notify, Func<DateTimeOffset>? now = null)
    {
        (_join, _log, _notify) = (join, log, notify);
        _now = now ?? (() => DateTimeOffset.UtcNow);
        BotJoin.Needed += OnNeeded;
    }

    private void OnNeeded(string provider, string bot, IReadOnlyList<string> links)
    {
        lock (_tried)
        {
            if (_stop.IsCancellationRequested) return;
            if (_tried.TryGetValue(bot, out var at) && _now() - at < TimeSpan.FromMinutes(10)) return;
            _tried[bot] = _now();
            // Off the download's thread: it carries on with the other bot meanwhile.
            Pending = Task.WhenAll(Pending, Task.Run(() => JoinAsync(provider, bot, links)));
        }
    }

    private async Task JoinAsync(string provider, string bot, IReadOnlyList<string> links)
    {
        try
        {
            if (await _join(bot, provider, links, _stop.Token).ConfigureAwait(false))
            {
                _log("joined " + provider + "'s channel");
                return;
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log(provider + ": joining its channel failed: " + ex.GetType().Name); }
        lock (_said) if (!_said.Add(provider)) return;
        _notify(provider + " needs you to join its channel in Telegram");
    }

    public void Dispose()
    {
        lock (_tried)
        {
            BotJoin.Needed -= OnNeeded;
            _stop.Cancel();
        }
    }
}
