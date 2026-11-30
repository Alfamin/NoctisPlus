using Noctis.Services;

namespace FreeMusicFinder;

/// <summary>One host-owned Finder engine. No windows, reflection or desktop globals.</summary>
internal sealed class FinderSession : IDisposable
{
    private readonly ArtistCatalog _catalog;
    private readonly MusicSources _sources;
    private readonly DiscoveryActions _actions;
    private readonly Action<string> _log;
    private string _proxy = "";
    private ForYouSource? _forYou;
    private SimilarArtists? _similar;
    private LastFmSimilar? _lastFm;
    private LastFmListens? _listens;
    public Noctis.Services.Search.IOnlineDiscovery? Discovery { get; }
    public AudioQuality Quality { get; set; } = AudioQuality.FLAC;
    public string FirstBot { get; set; } = BotSelections.Hunters;
    public TelegramAccount Telegram { get; }
    public Downloads Downloads { get; }
    public FinderOnlineSearch Online { get; }
    public CatalogPages Pages { get; }
    public SpotifyPlaylists Playlists { get; }
    public string MusicFolder { get; }
    public string DataFolder { get; }
    public event Action<string>? Notice;

    public FinderSession(string data, string music, IPlaylistLibrary library, Func<ILibraryService?> service,
        Action<string> log, string? defaultsPath = null, bool completeFilesOnly = false, string? profileData = null, Func<string>? lastFmUser = null,
        bool playNeverSaves = false)
    {
        DataFolder = Path.GetFullPath(data); MusicFolder = Path.GetFullPath(music); _log = log;
        Directory.CreateDirectory(data); Directory.CreateDirectory(music);
        Telegram = new TelegramAccount(Path.Combine(data, "telegram.dat"), () => _proxy, log, defaultsPath);
        _catalog = new ArtistCatalog(Path.Combine(data, "artist-catalog"), PlaylistCatalog.MetadataHandler("", log));
        async Task<IEnumerable<MusicRequest>> CatalogLinks(MusicRequest request, CancellationToken ct)
            => (await _catalog.SearchSongsAsync(BotQuery.For(request), ct).ConfigureAwait(false)).Value.Select(s => s.Song.Request);
        async Task<IEnumerable<MusicRequest>> DeezerLinks(MusicRequest request, CancellationToken ct)
            => (await _catalog.DeezerTracksAsync(BotQuery.For(request), ct).ConfigureAwait(false)).Select(s => s.Request);
        var deezLoad = new DeezLoadSource(Telegram, log,
            (request, ct) => TrackLinkLookup.FirstAsync(request, [CatalogLinks, DeezerLinks], ct));
        async Task<IEnumerable<MusicRequest>> InlineLinks(MusicRequest request, CancellationToken ct)
            => await deezLoad.SearchAsync(BotQuery.For(request), ct).ConfigureAwait(false);
        var hunters = new HunterMusicSource(Telegram, log,
            (request, ct) => TrackLinkLookup.FirstAsync(request, [CatalogLinks, DeezerLinks, InlineLinks], ct));
        _sources = new MusicSources(hunters, deezLoad, Say,
            Path.Combine(data, "source-limits.json"), allowMp3: () => true, preferFlac: () => Quality == AudioQuality.FLAC,
            quality: () => Quality, firstBot: () => FirstBot);
        BotLibrary.Current = new BotLibrary(Path.Combine(data, "bot-songs.json"), new TelegramBotChats(Telegram));
        _sources.Chats = BotLibrary.Current;
        PartialAudio.Folder = Path.Combine(data, "stream-partial");
        Downloads = new Downloads(log, Path.Combine(data, "download-queue.json"), _sources.Track, StreamCache.Folder(data));
        Downloads.ResetConnection = () => Telegram.RetireCurrentConnectionAsync();
        Downloads.AskAhead = (download, ct) => download.Track.Fetch(new AskOnlyStream(), null, ct);
        Downloads.Finished += Say;
        _actions = new DiscoveryActions(library, Downloads, _sources.Track, () => MusicFolder, () => Telegram.IsLoggedIn) { PlayFallsBackToLibrary = !playNeverSaves, ParallelFileChecks = playNeverSaves };
        Pages = new CatalogPages(() => _catalog, _actions, log, () => true, service, Path.Combine(data, "artist-choices.json"));
        Playlists = new SpotifyPlaylists(Path.Combine(data, "spotify-playlists.json"), library, Downloads, _sources.Track,
            new PlaylistCatalog(PlaylistCatalog.MetadataHandler("", log)));
        Online = new FinderOnlineSearch(() => _catalog, _actions, Pages, () => Telegram.IsLoggedIn,
            () => Say("Sign in to Telegram"), () => Playlists)
            { RequireCompleteFile = completeFilesOnly, ForYouHidden = () => _forYou?.Hidden };
        if (profileData is not null)
        {
            _similar = new SimilarArtists(data, PlaylistCatalog.MetadataHandler("", log));
            if (lastFmUser is not null)
            {
                // Owner #283: the computer's route: Last.fm's similar artists (with the app's own key: nobody brings one), and the
                // plays logged to the connected Last.fm account from the computer and the phone.
                _lastFm = new LastFmSimilar(Path.Combine(data, "artist-catalog"), PlaylistCatalog.MetadataHandler("", log), () => Noctis.Services.LastFmApi.ApiKey);
                _listens = new LastFmListens(data, PlaylistCatalog.MetadataHandler("", log), lastFmUser, () => Noctis.Services.LastFmApi.ApiKey);
            }
            _forYou = new ForYouSource(() => _catalog, _actions,
                artist => service()?.Albums.Where(a => string.Equals(a.Artist, artist, StringComparison.OrdinalIgnoreCase))
                    .Select(a => a.Name).ToArray() ?? [], library, profileData, Path.Combine(data, "for-you-hidden.json"), () => _similar,
                _lastFm is null ? null : () => _lastFm, logged: _listens is null ? null : _listens.PlaysAsync);
            Discovery = new FinderDiscovery(_forYou, Online, library);
        }
    }

    public void SetProxy(string? server, string? secret)
    {
        var value = server?.Trim() ?? "";
        if (!string.IsNullOrEmpty(secret) && value.Length > 0 && !value.Contains("://", StringComparison.Ordinal))
        {
            var address = new Uri("http://" + value);
            value = "https://t.me/proxy?server=" + Uri.EscapeDataString(address.Host.Trim('[', ']'))
                + "&port=" + (address.IsDefaultPort ? 443 : address.Port)
                + "&secret=" + Uri.EscapeDataString(secret);
        }
        _ = ProxyChoice.Parse(value); // Same validation and IPv6/protocol handling as desktop.
        _proxy = value;
    }
    private void Say(string text) { _log(text); Notice?.Invoke(text); }
    /// <summary>Owner #309: the phone has no row for it, so played-only songs not played for <paramref name="days"/> days go, and the
    /// cache (with the partial downloads) stays under <paramref name="maxBytes"/>. A song still downloading or named by
    /// <paramref name="keep"/> (the queue) stays. Returns how many files were deleted.</summary>
    public int CleanStreamCache(int days = 30, long maxBytes = 3L * 1024 * 1024 * 1024, Func<string, bool>? keep = null)
    {
        try
        {
            if (Downloads.CacheFolder is not { } cache) return 0;
            var cap = Math.Min(maxBytes, StreamCache.Cap(days, StreamCache.FreeSpace(cache)) ?? maxBytes);
            PartialAudio.Clean(days, cap);
            long partial = PartialAudio.Folder is { } folder && Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder).Sum(f => new FileInfo(f).Length) : 0;
            var busy = Downloads.Active.Where(d => Downloads.IsCached(d)).Select(d => d.Track.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var removed = StreamCache.Purge(cache, days, DateTime.UtcNow,
                file => busy.Contains(Path.GetFileNameWithoutExtension(file)) || keep?.Invoke(file) == true, Math.Max(0, cap - partial));
            if (removed > 0) _log($"removed {removed} played-only song file{(removed == 1 ? "" : "s")} from the stream cache");
            return removed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("stream cache clean-up failed: " + ex.Message); return 0; }
    }

    /// <summary>Owner #313: the user confirmed the bot's robot check; the bot is asked again at once.</summary>
    internal async Task ConfirmBotCheckAsync(BotCheckRequest check, CancellationToken ct)
    {
        await Telegram.ConfirmBotCheckAsync(check, ct).ConfigureAwait(false);
        _sources.Unblock(check.Provider);
    }

    /// <summary>Owner #314: a bot that answered "join our channel first" gets its channel joined, and is asked again
    /// at once. False when nothing was joined. The phone's; the computer's plugin does the same itself (#190).</summary>
    public async Task<bool> JoinBotChannelAsync(string bot, string provider, IReadOnlyList<string> links, CancellationToken ct)
    {
        if (!Telegram.IsLoggedIn || !await Telegram.JoinGateAsync(bot, provider, links, ct).ConfigureAwait(false)) return false;
        _sources.Unblock(provider);
        return true;
    }

    /// <summary>Owner #314: right after a sign-in, the channels the music bots still ask for are joined at once.</summary>
    public async Task JoinPendingBotChannelsAsync(CancellationToken ct = default)
    {
        try
        {
            if (!Telegram.IsLoggedIn) return;
            var channels = await Telegram.BotChannelsAsync(ct).ConfigureAwait(false);
            if (channels.Count == 0) return;
            await Telegram.JoinAsync(channels, ct).ConfigureAwait(false);
            _log($"joined {channels.Count} bot channel(s) after sign-in");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log("joining the bots' channels failed: " + ex.GetType().Name); }
    }

    public void Dispose()
    {
        _forYou?.Dispose(); _similar?.Dispose(); _lastFm?.Dispose(); _listens?.Dispose();
        Online.Detach(); Playlists.Dispose(); Pages.Dispose(); Downloads.Dispose(); _catalog.Dispose(); Telegram.Dispose();
    }
}
