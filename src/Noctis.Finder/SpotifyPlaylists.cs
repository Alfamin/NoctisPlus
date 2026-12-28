using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreeMusicFinder;

internal sealed class SpotifyPlaylist
{
    public string Url { get; set; } = "";
    public Guid LibraryId { get; set; } = Guid.NewGuid();
    public PlaylistManifest? Manifest { get; set; }
    public bool Created { get; set; }
    public List<Guid> Applied { get; set; } = [];
    public Dictionary<int, Guid> Matches { get; set; } = new();
    public Dictionary<int, Guid> References { get; set; } = new();
    public Dictionary<int, string> MissingReasons { get; set; } = new();
    public int Hidden { get; set; }
    public string Status { get; set; } = "Waiting to read playlist";
    public bool FillingStopped { get; set; }
    public DateTimeOffset MetadataRetryAt { get; set; }
    /// <summary>Owner #325: positions the user took out. They are never filled, listed or downloaded again (undo puts them back).</summary>
    public HashSet<int> Removed { get; set; } = [];
    /// <summary>Owner #325: songs not in the library that the user added, after the playlist's own.</summary>
    public List<CatalogEntry> Added { get; set; } = [];
    internal const int FirstAdded = 100_000;
    /// <summary>What the playlist lists now: its own songs and the added ones, without those taken out.</summary>
    internal IEnumerable<CatalogEntry> Listed() => (Manifest?.Entries ?? []).Concat(Added).Where(e => !Removed.Contains(e.Position));
    public int Found => Matches.Count;
    public int Total => Manifest is { CompleteIds: true } ? Listed().Count() : Manifest?.Total ?? 0;
}

internal sealed record ImportedPlaylistEntry(int Position, CatalogSong? Song, Guid? LocalId, string Issue, string Artwork = "", string Album = "");

/// <summary>Metadata imports create normal playlists of shared local references. The saved
/// manifest fills download gaps, without fetching Spotify again or duplicating the audio.</summary>
internal sealed class SpotifyPlaylists : IDisposable
{
    private readonly string _file;
    private readonly IPlaylistLibrary _library;
    private readonly Downloads _downloads;
    private readonly Func<MusicRequest, BotTrack> _track;
    private readonly SemaphoreSlim _operation = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private PlaylistCatalog _catalog;
    private readonly List<SpotifyPlaylist> _jobs;
    private int? _snapshotStamp;
    public event Action? Changed;
    public IReadOnlyList<SpotifyPlaylist> Jobs { get { lock (_gate) return _jobs.ToArray(); } }

    /// <summary>
    /// Owner #36: the imported songs a native playlist's library lacks, in playlist order, so the playlist
    /// itself lists them (not only Download missing). Entries whose metadata never arrived have nothing to show.
    /// </summary>
    internal IReadOnlyList<(int Position, CatalogSong Song)> MissingFor(Guid playlistId)
    {
        var job = Jobs.FirstOrDefault(j => j.LibraryId == playlistId);
        if (job?.Manifest is not { CompleteIds: true } || job.FillingStopped) return [];
        var matches = job.Matches;
        return job.Listed().Where(e => e.Request is not null && !matches.ContainsKey(e.Position))
            .OrderBy(e => e.Position).Select(e => (e.Position, Song(e))).ToArray();
    }

    // A snapshot for the native page, including positions with unavailable metadata.
    // A duplicate recording remains two entries; no audio or metadata requests happen here.
    internal IReadOnlyList<ImportedPlaylistEntry>? EntriesFor(Guid playlistId)
    {
        var job = Jobs.FirstOrDefault(j => j.LibraryId == playlistId);
        if (job?.Manifest is not { CompleteIds: true } || job.FillingStopped) return null;
        var matches = job.Matches;
        _ = FillCoversAsync(job);
        return job.Listed().OrderBy(e => e.Position).Select(e => new ImportedPlaylistEntry(
            e.Position, e.Request is null ? null : Song(e),
            matches.TryGetValue(e.Position, out var id) ? id : null, e.Issue,
            ArtistCatalog.ArtworkUrl(e.Artwork) ? e.Artwork : "", e.Album ?? "")).ToArray();
    }

    // ── Owner #104: imports saved before covers were kept have none (the owner's three: 6 of 418 songs). Spotify's paged
    // list gives every cover in about a second per 100 songs, so they are filled in once, saved, and the page shows them. ──
    private readonly Dictionary<string, Task> _coverFills = new();
    private readonly Dictionary<string, DateTimeOffset> _coverFillTried = new();
    private static bool LacksCovers(SpotifyPlaylist job) => job.Manifest is { CompleteIds: true } manifest &&
        manifest.Entries.Any(e => e.Request is not null && e.Uri.StartsWith("spotify:track:", StringComparison.Ordinal) && !ArtistCatalog.ArtworkUrl(e.Artwork));

    internal Task FillCoversAsync(SpotifyPlaylist job)
    {
        lock (_gate)
        {
            if (_coverFills.TryGetValue(job.Url, out var running)) return running;
            if (!LacksCovers(job) || !PlaylistLink(job.Url, out var link) || link!.Service != "spotify" ||
                _coverFillTried.TryGetValue(job.Url, out var tried) && DateTimeOffset.UtcNow - tried < TimeSpan.FromMinutes(2)) return Task.CompletedTask;
            var fill = Task.Run(() => FillCoversCore(job, link, _stop.Token));
            _coverFills[job.Url] = fill;
            return fill;
        }
    }

    private async Task FillCoversCore(SpotifyPlaylist job, MusicLink link, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var filled = 0; var read = false;
        try
        {
            if (await _catalog.FullPlaylistAsync(link, ct, lenient: true).ConfigureAwait(false) is not { } paged) return;
            read = true; // once a session: songs Spotify has no cover for are not asked again on every refresh
            var covers = paged.Entries.Where(e => e.Uri.Length > 0 && ArtistCatalog.ArtworkUrl(e.Artwork)).GroupBy(e => e.Uri).ToDictionary(g => g.Key, g => g.First());
            lock (_gate)
            {
                foreach (var entry in job.Manifest?.Entries ?? [])
                    if (!ArtistCatalog.ArtworkUrl(entry.Artwork) && covers.TryGetValue(entry.Uri, out var found))
                    {
                        entry.Artwork = found.Artwork;
                        if (string.IsNullOrEmpty(entry.Album)) entry.Album = found.Album;
                        filled++;
                    }
            }
            if (filled == 0) return;
            try { Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // kept for this session
            Noctis.Services.DebugLog.Write("Playlist", $"covers filled in for {filled} songs of \"{DisplayName(job.Manifest?.Name ?? "")}\" in {clock.ElapsedMilliseconds} ms");
            Publish();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Noctis.Services.DebugLog.Write("Playlist", "covers not filled in: " + ex.Message); }
        finally
        {
            lock (_gate)
            {
                _coverFills.Remove(job.Url);
                _coverFillTried[job.Url] = read ? DateTimeOffset.MaxValue : DateTimeOffset.UtcNow;
            }
        }
    }

    /// <summary>Owner #104: the cover of an imported song ("spotify:ID"), as saved; null when it has none yet.</summary>
    internal string? ArtworkFor(string songId)
    {
        if (!songId.StartsWith("spotify:", StringComparison.Ordinal)) return null;
        var uri = "spotify:track:" + songId["spotify:".Length..];
        foreach (var job in Jobs)
            if (job.Listed().FirstOrDefault(e => e.Uri == uri && ArtistCatalog.ArtworkUrl(e.Artwork)) is { } entry) return entry.Artwork;
        return null;
    }

    /// <summary>Owner #104: as <see cref="ArtworkFor"/>, first filling in the covers of the imports that list the song.</summary>
    internal async Task<string?> ArtworkForAsync(string songId, CancellationToken ct)
    {
        if (ArtworkFor(songId) is { } saved) return saved;
        if (!songId.StartsWith("spotify:", StringComparison.Ordinal)) return null;
        var uri = "spotify:track:" + songId["spotify:".Length..];
        var fills = Jobs.Where(j => j.Manifest?.Entries.Any(e => e.Uri == uri) == true).Select(FillCoversAsync).ToArray();
        if (fills.Length == 0) return null;
        await Task.WhenAll(fills).WaitAsync(ct).ConfigureAwait(false);
        return ArtworkFor(songId);
    }

    // "spotify:track:ID" -> "spotify:ID": the catalog id shape (its Request maps it back to the track URI).
    private static CatalogSong Song(CatalogEntry entry)
    {
        var r = entry.Request!;
        var parts = entry.Uri.Split(':');
        var id = parts.Length == 3 ? parts[0] + ":" + parts[2] : entry.Uri;
        var artists = r.Artist.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(n => new CatalogArtist("", n)).ToList();
        return new(id, r.Title, artists.Count > 0 ? artists : [new("", r.Artist)], r.Seconds, r.Explicit);
    }
    public bool Busy { get; private set; }
    // Empty at rest: the links box's placeholder says what to do (owner 10-18: minimal text).
    public string Status { get; private set; } = "";
    public SpotifyPlaylists(string file, IPlaylistLibrary library, Downloads downloads, Func<MusicRequest, BotTrack> track, PlaylistCatalog? catalog = null)
    {
        _file = file; _library = library; _downloads = downloads; _track = track; _catalog = catalog ?? new();
        if (File.Exists(file))
        {
            if (new FileInfo(file).Length > 32 * 1024 * 1024 || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("PLAYLIST_IMPORTS_UNREADABLE: saved imports are oversized or redirected. The original file was kept.");
            try
            {
                _jobs = JsonSerializer.Deserialize<List<SpotifyPlaylist>>(File.ReadAllText(file)) ?? throw new JsonException();
                if (_jobs.Count > 100 || _jobs.Select(j => j.Url).Distinct().Count() != _jobs.Count ||
                    _jobs.Select(j => j.LibraryId).Distinct().Count() != _jobs.Count || _jobs.Any(j => j.LibraryId == Guid.Empty || !PlaylistLink(j.Url, out _) ||
                        j.Applied is null || j.Matches is null || j.References is null || j.MissingReasons is null || !ValidEdits(j) || j.MetadataRetryAt > DateTimeOffset.UtcNow.AddDays(8) ||
                        j.Applied.Count > 10000 || j.Matches.Count > 10000 || j.References.Count > 10000 || (j.Manifest is {} m &&
                        (m.Url != j.Url || m.Entries is null || m.Total < 0 || m.Total > 10000 || m.Entries.Count > 10000 ||
                        (m.CompleteIds && !Valid(m)))))) throw new JsonException();
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or NullReferenceException)
            { throw new InvalidDataException("PLAYLIST_IMPORTS_UNREADABLE: saved imports could not be read; the original file was kept.", ex); }
        }
        else _jobs = [];
        _ = Task.Run(Watch);
    }
    internal static bool PlaylistLink(string input, out MusicLink? link)
    {
        if (Regex.IsMatch(input, "^spotify:playlist:[A-Za-z0-9]{22}$")) input = "https://open.spotify.com/playlist/" + input[17..];
        return MusicLink.TryParse(input, out link) && link!.Service is "spotify" or "deezer" && link.Kind == "playlist";
    }
    internal static IReadOnlyList<string> Links(string text)
    {
        if (text.Length > 32768) throw new FormatException("Paste up to 100 playlist links at once.");
        var values = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (values.Length == 0 || values.Length > 100) throw new FormatException("Paste Spotify or Deezer playlist links, one per line (up to 100).");
        var links = new List<string>();
        foreach (var value in values)
        {
            if (!PlaylistLink(value, out var link)) throw new FormatException("Use full Spotify or Deezer playlist links, one per line. Track, album and other website links are not playlist imports.");
            if (!links.Contains(link!.Url)) links.Add(link.Url);
        }
        return links;
    }
    private static bool Valid(PlaylistManifest m) => m.CompleteIds && m.Entries.Count == m.Total &&
        m.Entries.Select(e => e.Position).SequenceEqual(Enumerable.Range(1, m.Total)) &&
        m.Entries.All(e => !string.IsNullOrEmpty(e.Uri) && e.Uri.Length <= 1000 && (e.Request is not {} r ||
            !string.IsNullOrWhiteSpace(r.Title) && !string.IsNullOrWhiteSpace(r.Artist) && r.Title.Length <= 1000 && r.Artist.Length <= 1000));
    private static bool ValidEdits(SpotifyPlaylist j) => j.Removed is not null && j.Added is { Count: <= 10000 } && j.Removed.Count <= 20000 &&
        j.Added.All(e => e is { Uri.Length: > 0 and <= 1000, Position: >= SpotifyPlaylist.FirstAdded, Request: { } r } && !string.IsNullOrWhiteSpace(r.Title) && !string.IsNullOrWhiteSpace(r.Artist)) &&
        j.Added.Select(e => e.Position).Distinct().Count() == j.Added.Count;
    private void Save() { lock (_gate) AtomicJson.Write(_file, _jobs); }
    private void Publish(string? status = null) { if (status is not null) Status = status; try { Changed?.Invoke(); } catch { } }

    /// <summary>Owner #69: public playlists by name, each marked with the Noctis playlist it was already saved as.</summary>
    internal async Task<(IReadOnlyList<(FoundPlaylist Found, Guid? SavedAs)> Playlists, string Source)> SearchAsync(string query, int limit, CancellationToken ct, int offset = 0)
    {
        var (found, source) = await _catalog.SearchPlaylistsAsync(query, limit, ct, offset).ConfigureAwait(false);
        var saved = Jobs.Where(j => j.Created && !j.FillingStopped).ToDictionary(j => j.Url, j => j.LibraryId);
        return (found.Select(f => (f, saved.TryGetValue(f.Url, out var id) ? id : (Guid?)null)).ToList(), source);
    }

    internal void WarmUpSearch() => _ = _catalog.WarmUpSearchAsync();
    /// <summary>Owner #155: Spotify's song search (names and lyrics), best first.</summary>
    internal Task<IReadOnlyList<SpotifyTrackHit>> SearchTracksAsync(string term, int limit, CancellationToken ct) => _catalog.SearchTracksAsync(term, limit, ct);

    // Read previews, so Save after a look does not read the playlist again (owner: snappy).
    private readonly Dictionary<string, PlaylistManifest> _previews = new();

    /// <summary>
    /// A found playlist read in full and matched against the library, without creating anything: every entry in
    /// order, with the library song that stands for it. Save turns the same reading into a normal playlist.
    /// </summary>
    internal async Task<(PlaylistManifest Manifest, IReadOnlyList<ImportedPlaylistEntry> Entries)> PreviewAsync(string url, CancellationToken ct)
    {
        if (!PlaylistLink(url, out var link)) throw new FormatException("Not a Spotify or Deezer playlist.");
        PlaylistManifest? manifest;
        lock (_gate) _previews.TryGetValue(link!.Url, out manifest);
        if (manifest is null)
        {
            manifest = await _catalog.ReadAsync(link, null, _ => { }, _ => { }, ct).ConfigureAwait(false);
            if (!Valid(manifest)) throw new InvalidDataException("METADATA_INCOMPLETE: Spotify returned only part of this playlist. Try again.");
            lock (_gate) { if (_previews.Count >= 20) _previews.Clear(); _previews[link.Url] = manifest; }
        }
        var matcher = new PlaylistMatcher(await _library.SnapshotAsync().ConfigureAwait(false), _library.Exists);
        return (manifest, manifest.Entries.OrderBy(e => e.Position).Select(e => new ImportedPlaylistEntry(
            e.Position, e.Request is null ? null : Song(e), e.Request is { } r ? matcher.Find(r)?.Id : null, e.Issue,
            ArtistCatalog.ArtworkUrl(e.Artwork) ? e.Artwork : "", e.Album ?? "")).ToArray());
    }

    /// <summary>The Noctis playlist a link was saved as, when it was.</summary>
    internal Guid? SavedAs(string url) => PlaylistLink(url, out var link) && Jobs.FirstOrDefault(j => j.Url == link!.Url && j.Created && !j.FillingStopped) is { } job ? job.LibraryId : null;

    /// <summary>Save (owner #69): the previewed playlist becomes a normal Noctis playlist, as a pasted link would.</summary>
    internal async Task<Guid> SaveAsync(string url, CancellationToken ct)
    {
        if (!PlaylistLink(url, out var link)) throw new FormatException("Not a Spotify or Deezer playlist.");
        await ImportAsync(link!.Url, ct).ConfigureAwait(false);
        var job = Jobs.FirstOrDefault(j => j.Url == link.Url);
        return job is { Created: true } ? job.LibraryId : throw new InvalidOperationException(job?.Status is { Length: > 0 } status ? status : "The playlist could not be saved.");
    }

    public async Task ImportAsync(string text, CancellationToken ct)
    {
        var links = Links(text); // Validate the whole paste before making any changes.
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        ct = scope.Token;
        await _operation.WaitAsync(ct).ConfigureAwait(false);
        Busy = true; Publish("Reading playlists…");
        try
        {
            foreach (var url in links)
            {
                ct.ThrowIfCancellationRequested();
                SpotifyPlaylist job;
                lock (_gate)
                {
                    job = _jobs.FirstOrDefault(j => j.Url == url)!;
                    if (job is null)
                    {
                        if (_jobs.Count >= 100) throw new InvalidOperationException("IMPORT_LIST_FULL: Remove a finished import from this list before adding more. Its Noctis playlist is kept.");
                        job = new() { Url = url }; _jobs.Add(job);
                        try { Save(); } catch { _jobs.Remove(job); throw; }
                    }
                }
                try
                {
                    if (job.Manifest is not { CompleteIds: true } || job.Manifest.Entries.Any(e => e.Request is null && e.Uri.StartsWith("spotify:track:")))
                    {
                        // Provider limits are independent: a blocked Spotify batch must not
                        // hold up a Deezer playlist in the same paste (or vice versa).
                        PlaylistLink(url, out var target);
                        var retry = Jobs.Where(j => PlaylistLink(j.Url, out var source) && source!.Service == target!.Service)
                            .Max(j => j.MetadataRetryAt);
                        if (retry > DateTimeOffset.UtcNow)
                        {
                            job.Status = $"METADATA_LIMIT: The catalog asked for a wait until {retry.ToLocalTime():ddd HH:mm}. Saved progress is kept; retry these links after that.";
                            Save(); Publish(); continue;
                        }
                        PlaylistLink(url, out var link);
                        job.Status = "Reading full metadata…"; Publish();
                        PlaylistManifest? previewed;
                        lock (_gate) _previews.TryGetValue(url, out previewed);
                        if (previewed is not null && job.Manifest is not { CompleteIds: true }) { job.Manifest = previewed; Save(); }
                        job.Manifest = await _catalog.ReadAsync(link!, job.Manifest,
                            m => { job.Manifest = m; Save(); }, p => { job.Status = p; Publish(); }, ct).ConfigureAwait(false);
                        if (!Valid(job.Manifest)) throw new InvalidDataException("METADATA_INCOMPLETE: No playlist was created from a partial preview.");
                    }
                    await Reconcile(job, new PlaylistMatcher(await _library.SnapshotAsync().ConfigureAwait(false), _library.Exists)).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (SourcesWaitingException ex)
                { job.MetadataRetryAt = ex.Until; job.Status = $"METADATA_LIMIT: The catalog asked for a wait until {ex.Until.ToLocalTime():ddd HH:mm}. Saved progress is kept; retry after that."; Save(); Publish(); }
                catch (Exception ex) { job.Status = Explain(ex); Save(); Publish(); }
            }
            var selected = Jobs.Where(j => links.Contains(j.Url)).ToArray();
            Publish($"Import finished: {selected.Count(j => j.Created)} of {links.Count} playlists created · {selected.Sum(j => j.Found)} of {selected.Sum(j => j.Total)} entries found. Review missing songs or errors below.");
        }
        finally { Busy = false; _operation.Release(); Publish(); }
    }
    /// <summary>#304 (phone): deleting an imported playlist leaves its import record behind, stopped with
    /// "PLAYLIST_REMOVED", and pasting the same link again only found that record, so the playlist was never
    /// made again. Pasting a link is an explicit import: such a record is dropped and the playlist is created as
    /// the first time (a new playlist; nothing is ever recreated automatically, <see cref="ImportAsync"/> and
    /// the library check still stop for a deleted playlist, as on the computer).</summary>
    public async Task ImportReplacingDeletedAsync(string text, CancellationToken ct)
    {
        await ForgetDeletedAsync(text, ct).ConfigureAwait(false);
        await ImportAsync(text, ct).ConfigureAwait(false);
        // A deletion is only noticed when the import reads the playlist: that first pass marks the old
        // record, this one drops it and imports again.
        if (await ForgetDeletedAsync(text, ct).ConfigureAwait(false)) await ImportAsync(text, ct).ConfigureAwait(false);
    }
    private async Task<bool> ForgetDeletedAsync(string text, CancellationToken ct)
    {
        IReadOnlyList<string> urls;
        try { urls = Links(text); }
        catch (FormatException) { return false; } // ImportAsync reports a bad paste
        var forgot = false;
        foreach (var url in urls)
        {
            ct.ThrowIfCancellationRequested();
            if (Jobs.FirstOrDefault(j => j.Url == url && j.FillingStopped && j.Status.StartsWith("PLAYLIST_REMOVED:", StringComparison.Ordinal)) is not { } old) continue;
            await RemoveAsync(old).ConfigureAwait(false);
            forgot = true;
        }
        return forgot;
    }
    internal static string Explain(Exception ex)
    {
        while (ex is System.Reflection.TargetInvocationException && ex.InnerException is {} inner) ex = inner;
        return ex is UnauthorizedAccessException ? "PLAYLIST_SAVE_DENIED: Noctis cannot save playlists here. Check access to its data folder, then retry; music files were kept." : ex.Message;
    }
    public async Task CheckLibraryAsync(CancellationToken ct = default)
    {
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        await _operation.WaitAsync(scope.Token).ConfigureAwait(false);
        Busy = true;
        try { await CheckCore(scope.Token).ConfigureAwait(false); Publish("Library checked. Missing downloads will fill their original playlist positions."); }
        finally { Busy = false; _operation.Release(); Publish(); }
    }
    private async Task CheckCore(CancellationToken ct, IReadOnlyList<LocalSong>? snapshot = null)
    {
        var songs = snapshot ?? await _library.SnapshotAsync().ConfigureAwait(false);
        var matcher = new PlaylistMatcher(songs, _library.Exists);
        foreach (var job in Jobs.Where(j => j.Manifest is { CompleteIds: true } && (!j.FillingStopped || EditStopped(j))))
        {
            ct.ThrowIfCancellationRequested();
            try { await Reconcile(job, matcher).ConfigureAwait(false); }
            catch (Exception ex) { job.Status = Explain(ex); Save(); Publish(); }
        }
        _snapshotStamp = Stamp(songs);
    }
    private static int Stamp(IEnumerable<LocalSong> songs)
    {
        var hash = new HashCode();
        foreach (var s in songs) { hash.Add(s.Id); hash.Add(s.Path); hash.Add(s.Title); hash.Add(s.Artist); hash.Add(s.Duration); hash.Add(s.Explicit); hash.Add(s.Visible); hash.Add(s.AlbumArtist); }
        return hash.ToHashCode();
    }
    // Before #325 any removal stopped an import for good, and its songs not in the library left the page. Those are read again.
    private static bool EditStopped(SpotifyPlaylist j) => j.FillingStopped && j.Created && j.Status.StartsWith("PLAYLIST_EDITED:", StringComparison.Ordinal);

    /// <summary>
    /// Owner #325: what the user did to the playlist since the import last wrote it. Songs gone were taken out, songs after the
    /// imported ones were added. Null when it is neither (the order changed): that is left alone, as before.
    /// </summary>
    internal static (HashSet<int> Kept, List<Guid> Imported)? Edits(IReadOnlyList<Guid> current, IReadOnlyDictionary<int, Guid> written,
        IReadOnlyDictionary<int, Guid> found, IReadOnlySet<int> removed)
    {
        var positions = written.Keys.Order().ToArray();
        bool Is(int position, Guid id) => written[position] == id || found.TryGetValue(position, out var now) && now == id;
        var kept = new HashSet<int>(); var imported = new List<Guid>(); var extras = new List<Guid>(); var next = 0;
        foreach (var id in current)
        {
            var at = next;
            while (at < positions.Length && !Is(positions[at], id)) at++;
            if (at == positions.Length) { extras.Add(id); continue; }
            if (extras.Count > 0) return null;
            kept.Add(positions[at]); imported.Add(id); next = at + 1;
        }
        foreach (var id in extras)
            if (positions.Any(p => !kept.Contains(p) && !removed.Contains(p) && Is(p, id))) return null; // moved, not added
        return (kept, imported);
    }

    /// <param name="matcher">Null: only the user's edits are taken in, without looking for files again.</param>
    private async Task Reconcile(SpotifyPlaylist job, PlaylistMatcher? matcher)
    {
        var manifest = job.Manifest!;
        IReadOnlyList<Guid>? seen = null;
        for (var attempt = 1; ; attempt++)
        {
            var current = job.Created ? await _library.CurrentAsync(job.LibraryId).ConfigureAwait(false) : null;
            // Edited between the reading and the writing: read again. The same list refused twice is a real conflict.
            if (attempt > 1 && (current is null || seen is null || current.SequenceEqual(seen) || attempt > 4)) { Stop(job); return; }
            seen = current;
            if (await ReconcileOnce(job, manifest, matcher, current).ConfigureAwait(false)) return;
        }
    }
    private string _stopReason = "";
    private void Stop(SpotifyPlaylist job)
    {
        if (job.FillingStopped && job.Status == _stopReason) return;
        job.FillingStopped = true; job.Status = _stopReason; Save(); Publish();
    }

    private async Task<bool> ReconcileOnce(SpotifyPlaylist job, PlaylistManifest manifest, PlaylistMatcher? matcher, IReadOnlyList<Guid>? current)
    {
        var oldCreated = job.Created; var oldApplied = job.Applied; var oldMatches = job.Matches;
        var oldReferences = job.References; var oldReasons = job.MissingReasons; var oldHidden = job.Hidden;
        var matches = new Dictionary<int, Guid>();
        var reasons = new Dictionary<int, string>();
        var hidden = 0;
        var previous = job.References.Count > 0 ? job.References : job.Matches;
        var all = new Dictionary<int, Guid>(matcher is null ? previous : new());
        var hiddenAt = new HashSet<int>();
        if (matcher is not null)
            foreach (var entry in manifest.Entries.Concat(job.Added))
                if (entry.Request is {} request)
                {
                    if (matcher.Find(request) is {} found) { all[entry.Position] = found.Id; if (!found.Visible) hiddenAt.Add(entry.Position); }
                    else reasons[entry.Position] = matcher.MissingReason(request);
                }
        var oldRemoved = job.Removed; var wasStopped = job.FillingStopped;
        var edits = current is null ? null : Edits(current, previous, all, oldRemoved);
        if (wasStopped && edits is null) return true; // reordered by the user: stays as it is
        // A song put back (undo) is listed again; one with no file has nothing in the playlist to go by and stays out.
        var removed = edits is { } made
            ? oldRemoved.Where(p => !previous.ContainsKey(p)).Concat(previous.Keys.Where(p => !made.Kept.Contains(p))).ToHashSet() : oldRemoved;
        var source = matcher is null ? previous.Where(m => job.Matches.ContainsKey(m.Key) || oldRemoved.Contains(m.Key)) : all;
        foreach (var match in source) if (!removed.Contains(match.Key)) matches[match.Key] = match.Value;
        foreach (var gone in removed) reasons.Remove(gone);
        if (matcher is null) { foreach (var reason in job.MissingReasons) if (!removed.Contains(reason.Key)) reasons[reason.Key] = reason.Value; hidden = job.Hidden; }
        else hidden = hiddenAt.Count(p => !removed.Contains(p));
        // Keep references when a drive is temporarily disconnected. Only explicit user
        // edits remove songs; a new matching file can replace a stale ID in its original position.
        var references = new Dictionary<int, Guid>(previous);
        foreach (var match in matches) references[match.Key] = match.Value;
        var ordered = references.Where(m => !removed.Contains(m.Key)).OrderBy(m => m.Key).Select(m => m.Value).ToList(); // duplicates retain their playlist positions
        var remapped = previous.Where(m => !removed.Contains(m.Key)).OrderBy(m => m.Key).Select(m => matches.GetValueOrDefault(m.Key, m.Value)).ToList();
        var unchanged = job.Created && !wasStopped && removed.SetEquals(oldRemoved) && ordered.SequenceEqual(job.Applied) && job.Hidden == hidden && matches.Count == job.Matches.Count && matches.All(m => job.Matches.GetValueOrDefault(m.Key) == m.Value);
        // The native adapter also verifies that the playlist still exists and was not
        // manually edited; equal IDs return without a native disk write.
        var expected = edits?.Imported ?? job.Applied;
        // Only taken in, nothing to write: the playlist already is what it should be.
        if (edits is null || !ordered.SequenceEqual(expected))
        {
            try { await _library.ApplyAsync(job.LibraryId, DisplayName(manifest.Name), job.Url, ordered, !job.Created, expected, remapped).ConfigureAwait(false); }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("PLAYLIST_EDITED:") || ex.Message.StartsWith("PLAYLIST_REMOVED:"))
            {
                _stopReason = ex.Message;
                if (current is not null && ex.Message.StartsWith("PLAYLIST_EDITED:")) return false;
                Stop(job); return true;
            }
        }
        job.Created = true; job.Applied = ordered;
        if (unchanged) return true;
        job.FillingStopped = false;
        lock (_gate)
        {
            // Taken out by a click while this ran: kept.
            foreach (var late in job.Removed) if (!oldRemoved.Contains(late)) removed.Add(late);
            job.Removed = removed;
        }
        job.Matches = matches; job.References = references; job.Hidden = hidden; job.MissingReasons = reasons;
        job.Status = $"{job.Found} of {job.Total} songs matched locally · {job.Total - job.Found} missing" +
            (hidden > 0 ? $" · {hidden} in hidden Noctis folders: unhide them to see those entries; no duplicate download needed" : "");
        try { Save(); }
        catch
        {
            // Native save may already have succeeded. Retry reconciles that same stable
            // playlist ID; do not falsely mark an unsaved plugin checkpoint complete.
            job.Created = oldCreated; job.Applied = oldApplied; job.Matches = oldMatches;
            job.References = oldReferences; job.MissingReasons = oldReasons; job.Hidden = oldHidden; job.Removed = oldRemoved; job.FillingStopped = wasStopped; throw;
        }
        Publish();
        return true;
    }

    private SpotifyPlaylist? Managed(Guid playlistId) => Jobs.FirstOrDefault(j => j.LibraryId == playlistId && j.Created && j.Manifest is { CompleteIds: true });
    /// <summary>Owner #325: this playlist is an import whose list the user may edit, songs not in the library included.</summary>
    internal bool CanEdit(Guid playlistId) => Managed(playlistId) is { FillingStopped: false };

    /// <summary>Owner #325: songs were taken out of (or put back in) the playlist: the import follows at once.</summary>
    internal async Task EditedAsync(Guid playlistId)
    {
        if (Managed(playlistId) is not { } job) return;
        await _operation.WaitAsync(_stop.Token).ConfigureAwait(false);
        try { await Reconcile(job, null).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _snapshotStamp = null; Noctis.Services.DebugLog.Write("Playlist", "edit not taken in yet: " + ex.Message); }
        finally { _operation.Release(); }
    }

    /// <summary>Owner #325: takes listed songs without a file out of the playlist, or puts them back (undo).</summary>
    internal void SetRemoved(Guid playlistId, IEnumerable<int> positions, bool removed)
    {
        if (Managed(playlistId) is not { } job) return;
        lock (_gate)
        {
            var before = job.Removed; var after = before.ToHashSet();
            if (removed) after.UnionWith(positions.Where(p => !job.Matches.ContainsKey(p))); else after.ExceptWith(positions);
            if (after.SetEquals(before)) return;
            job.Removed = after;
            try { Save(); } catch { job.Removed = before; throw; }
        }
        Publish();
    }

    /// <summary>Owner #325: adds catalog songs after the playlist's own. No audio is requested; one the library has is linked. Returns how many were new.</summary>
    internal async Task<int> AddAsync(Guid playlistId, IReadOnlyList<(CatalogSong Song, string Artwork, string Album)> songs)
    {
        if (Managed(playlistId) is not { FillingStopped: false } job) throw new InvalidOperationException("Songs you don't have can't be added to this playlist.");
        await _operation.WaitAsync(_stop.Token).ConfigureAwait(false);
        var count = 0;
        try
        {
            lock (_gate)
            {
                var before = job.Added; var added = before.ToList();
                var listed = job.Listed().Select(e => e.Uri).ToHashSet(StringComparer.Ordinal);
                var position = added.Count == 0 ? SpotifyPlaylist.FirstAdded : added.Max(e => e.Position) + 1;
                foreach (var (song, artwork, album) in songs)
                {
                    var request = song.Request;
                    if (request.OriginUri is not { Length: > 0 and <= 1000 } uri || string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Artist) || !listed.Add(uri)) continue;
                    added.Add(new() { Position = position++, Uri = uri, Request = request, Artwork = artwork, Album = album }); count++;
                }
                if (count == 0) return 0;
                if (added.Count > 10000) throw new InvalidOperationException("This playlist is full.");
                job.Added = added;
                try { Save(); } catch { job.Added = before; throw; }
            }
            Publish();
            try { await Reconcile(job, await Task.Run(async () => new PlaylistMatcher(await _library.SnapshotAsync().ConfigureAwait(false), _library.Exists)).ConfigureAwait(false)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _snapshotStamp = null; } // scanning: the next check links them
            return count;
        }
        finally { _operation.Release(); }
    }
    internal static string DisplayName(string name)
    {
        var text = new string(name.Where(c => !char.IsControl(c)).Take(200).ToArray()).Trim();
        return text.Length > 0 ? text : "Spotify playlist"; // emoji names remain valid; never used as paths
    }
    /// <param name="only">The one import whose missing songs are wanted; null for those of every import.</param>
    public async Task<int> QueueMissingAsync(string folder, CancellationToken ct = default, SpotifyPlaylist? only = null)
    {
        folder = Path.GetFullPath(folder);
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        await _operation.WaitAsync(scope.Token).ConfigureAwait(false);
        Busy = true;
        try
        {
            await CheckCore(scope.Token).ConfigureAwait(false);
            // Removed from the list meanwhile, never created, or edited in Noctis: its status says which.
            if (only is not null && (!Jobs.Contains(only) || !only.Created || only.FillingStopped)) { Publish(only.Status); return 0; }
            var queued = 0;
            var known = _downloads.History.Where(d => d.Track.Request is not null &&
                (d.IsActive || d.State == DownloadState.Failed || (d.State is DownloadState.Saved or DownloadState.AlreadyThere &&
                Downloader.FindExisting(d.Folder, d.Track.FileName) is not null))).Select(d => d.Track.Request!).ToList();
            // Owner 10-20: a song that was only played (stream cache) joins Songs from its cached copy, without a new download.
            var played = _downloads.History.Where(d => d.Track.Request is not null && d.KeepIn is null && _downloads.IsCached(d) &&
                d.State is DownloadState.Saved or DownloadState.AlreadyThere && Downloader.FindExisting(d.Folder, d.Track.FileName) is not null).ToList();
            foreach (var job in Jobs.Where(j => j.Created && !j.FillingStopped && (only is null || ReferenceEquals(j, only))))
                foreach (var entry in job.Listed().Where(e => !job.Matches.ContainsKey(e.Position)))
                {
                    scope.Token.ThrowIfCancellationRequested();
                    if (entry.Request is not {} request) continue;
                    if (played.FirstOrDefault(d => SameRecording(request, d.Track.Request!)) is { } cached)
                    { _downloads.Keep(cached, folder); played.Remove(cached); known.Add(request); queued++; continue; }
                    if (known.Any(k => SameRecording(request, k))) continue;
                    _downloads.Start(_track(request), folder, held: true);
                    known.Add(request); queued++;
                }
            var name = only?.Manifest is {} named ? DisplayName(named.Name) : "";
            Publish(only is null ? $"{queued} missing recordings added to the queue, without duplicates. Press Start queued downloads when ready; unavailable metadata entries stay listed."
                : queued > 0 ? $"{queued} missing recordings from \"{name}\" added to the queue. Press Start queued downloads when ready; unavailable metadata entries stay listed."
                : $"Nothing new to queue for \"{name}\": its missing songs are already in the queue or saved, or Spotify gave no usable metadata for them.");
            return queued;
        }
        finally { Busy = false; _operation.Release(); Publish(); }
    }
    internal static bool SameRecording(MusicRequest a, MusicRequest b) =>
        !(a.Explicit is {} explicitA && b.Explicit is {} explicitB && explicitA != explicitB) &&
        RecordingMatch.Fits(a, b.Artist, b.Title, b.Duration) && RecordingMatch.Fits(b, a.Artist, a.Title, a.Duration);
    public async Task RemoveAsync(SpotifyPlaylist job)
    {
        await _operation.WaitAsync(_stop.Token).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                var index = _jobs.IndexOf(job); if (index < 0) return;
                _jobs.RemoveAt(index); try { Save(); } catch { _jobs.Insert(index, job); throw; }
            }
            Publish("Import removed from this list. Its Noctis playlist, music and existing download requests were kept.");
        }
        finally { _operation.Release(); }
    }
    public async Task UpdateProxyAsync(string setting, Action<string>? log = null)
    {
        var replacement = new PlaylistCatalog(PlaylistCatalog.MetadataHandler(setting, log));
        await _operation.WaitAsync(_stop.Token).ConfigureAwait(false);
        try { _catalog.Dispose(); _catalog = replacement; }
        finally { _operation.Release(); }
    }
    private async Task Watch()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), _stop.Token).ConfigureAwait(false);
                if (!Jobs.Any(j => j.Created && !j.FillingStopped && j.Found < j.Total || EditStopped(j)) || !_operation.Wait(0)) continue;
                try
                {
                    var snapshot = await _library.SnapshotAsync().ConfigureAwait(false);
                    // Do not repeat filesystem probes/recording comparisons while Telegram is waiting.
                    if (_snapshotStamp != Stamp(snapshot)) await CheckCore(_stop.Token, snapshot).ConfigureAwait(false);
                }
                finally { _operation.Release(); }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (Exception ex) { Publish("PLAYLIST_FILL_RETRY: " + Explain(ex)); }
        }
    }
    public void Dispose() { _stop.Cancel(); /* catalog disposed after any active request releases the gate */ _ = CloseCatalog(); }
    private async Task CloseCatalog() { await _operation.WaitAsync().ConfigureAwait(false); try { _catalog.Dispose(); } finally { _operation.Release(); } }
}
