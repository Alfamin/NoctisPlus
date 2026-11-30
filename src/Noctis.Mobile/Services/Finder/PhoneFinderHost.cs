using FreeMusicFinder;
using Noctis.Mobile.Services.Telegram;
using Noctis.Mobile.ViewModels;
using Noctis.Services;
using Noctis.Services.Search;

namespace Noctis.Mobile.Services.Finder;

/// <summary>
/// The phone's one Music Finder: its own Telegram session (never a copied desktop one) and private
/// music/cache folders, owned by the app host. A saved download joins the library through
/// <see cref="ILibraryService.ImportFilesAsync"/> as an individually added file, so it stays across
/// restarts and rescans; a song only played stays in the stream cache and out of Songs.
/// </summary>
internal sealed class PhoneFinderHost : IDisposable
{
    private readonly ILibraryService _library;
    private readonly HashSet<string> _imported = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _importGate = new(1, 1);

    private readonly PhoneBotJoin _botJoin;

    /// <summary>Owner #313: a music bot's "are you a robot?", answered by the user's tap.</summary>
    public BotCheckNotice BotCheckCard { get; }

    /// <summary>Owner #314: said only when a bot's channel could not be joined for the user.</summary>
    public Action<string> Notify { get; set; } = _ => { };

    public FinderSession Session { get; }
    public IPhoneTelegramSignIn SignIn { get; }
    public IOnlineMusicSearch Search => Session.Online;
    public IOnlineDiscovery? Discovery => Session.Discovery;

    /// <param name="dataFolder">Private, not backed up (the session and queue live here).</param>
    /// <param name="musicFolder">Private folder downloads are saved in.</param>
    /// <param name="defaultsPath">The build's packed deployment pair, or a path that does not exist.</param>
    /// <summary>Owner #283: the Last.fm account connected in Settings › Scrobbling (For you learns from its scrobbles); empty when none.</summary>
    public Func<string> LastFmUser { get; set; } = () => "";

    public PhoneFinderHost(string dataFolder, string musicFolder, string defaultsPath, ILibraryService library,
        LibraryViewModel playlists, Func<Func<Task>, Task> onUi, Action<string> log, Func<string, bool>? localExists = null)
    {
        _library = library;
        Session = new FinderSession(dataFolder, musicFolder, new PhonePlaylistLibrary(library, playlists, onUi, localExists), () => library,
            // The phone player reads a song still arriving through ProgressiveDataSource (Noctis.Android), so Play
            // may start on the received bytes; MP3 and FLAC only, other formats wait for the complete file.
            log, defaultsPath, completeFilesOnly: false, profileData: playlists.Persistence.DataDirectory, lastFmUser: () => LastFmUser(), playNeverSaves: true);
        SignIn = new PhoneTelegramSignIn(Session);
        _botJoin = new PhoneBotJoin(Session.JoinBotChannelAsync, log, text => Notify(text));
        BotCheckCard = new BotCheckNotice(Session.ConfirmBotCheckAsync, action => _ = onUi(() => { action(); return Task.CompletedTask; }));
        // Owner #309: played-only songs live in the private stream cache; only the PC cleaned it, so on the phone it never shrank.
        _ = Task.Run(() => Session.CleanStreamCache());
        Session.Downloads.Changed += OnDownloadChanged;
        // Files saved while the app was closed (the queue resumes them): make sure each is in Songs.
        foreach (var d in Session.Downloads.History) OnDownloadChanged(d);
    }

    private void OnDownloadChanged(Download d)
    {
        if (d.State is not (DownloadState.Saved or DownloadState.AlreadyThere) || d.SavedPath is not { } path
            || Session.Downloads.IsCached(d) || !IsInside(Session.MusicFolder, path)) return;
        lock (_imported) if (!_imported.Add(path)) return;
        _ = ImportAsync(path);
    }

    private async Task ImportAsync(string path)
    {
        await _importGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_library.AllTracks.Any(t => string.Equals(t.FilePath, path, StringComparison.Ordinal))) return;
            await _library.ImportFilesAsync([path]).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Retried on the next change or start; the file stays where it was saved.
            lock (_imported) _imported.Remove(path);
            DebugLog.Write("Finder", $"Saved song could not join the library: {ex.GetType().Name}");
        }
        finally { _importGate.Release(); }
    }

    internal static bool IsInside(string folder, string path)
    {
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        Session.Downloads.Changed -= OnDownloadChanged;
        _botJoin.Dispose();
        BotCheckCard.Dispose();
        Session.Dispose();
    }
}
