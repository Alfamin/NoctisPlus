namespace FreeMusicFinder;

/// <summary>A library song. <paramref name="Favorite"/>, <paramref name="Rating"/> and <paramref name="Disliked"/> are the listener's own marks.</summary>
internal sealed record LocalSong(Guid Id, string Artist, string Title, string Path, TimeSpan Duration, bool Explicit = false, bool Visible = true, string AlbumArtist = "",
    bool Favorite = false, int Rating = 0, bool Disliked = false);
internal interface IPlaylistLibrary
{
    Task<IReadOnlyList<LocalSong>> SnapshotAsync();
    bool Exists(string path) => File.Exists(path);
    /// <summary>Owner #325: the playlist's songs as they are now, the user's edits included; null when it is gone or cannot be read.</summary>
    Task<IReadOnlyList<Guid>?> CurrentAsync(Guid id) => Task.FromResult<IReadOnlyList<Guid>?>(null);
    Task ApplyAsync(Guid id, string name, string url, IReadOnlyList<Guid> tracks, bool create, IReadOnlyList<Guid> expected, IReadOnlyList<Guid>? remappedExpected = null);
}

internal sealed class PlaylistMatcher
{
    private readonly ILookup<string, LocalSong> _titles;
    private readonly LocalSong[] _songs, _starred;
    /// <param name="parallel">Owner #307: the phone's check is a call into Android's document provider per song (~2,000 of them
    /// one after another held Search up); it asks eight at a time. Same answers, same order; off elsewhere.</param>
    public PlaylistMatcher(IEnumerable<LocalSong> songs, Func<string, bool>? exists = null, bool parallel = false)
    {
        exists ??= File.Exists;
        var all = songs as IReadOnlyList<LocalSong> ?? songs.ToArray();
        IEnumerable<LocalSong> present;
        if (parallel && all.Count > 16)
        {
            var found = new bool[all.Count];
            Parallel.For(0, all.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => found[i] = exists(all[i].Path));
            present = all.Where((_, i) => found[i]);
        }
        else present = all.Where(s => exists(s.Path));
        _songs = present.OrderBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        _starred = _songs.Where(s => s.Title.Contains('*')).ToArray();
        _titles = _songs.SelectMany(s => Keys(s.Title).Select(key => (key, s))).ToLookup(pair => pair.key, pair => pair.s);
    }
    // Looked up under the title without its brackets, and under its name alone: Spotify writes
    // "Song - Remix" and "Song (with Guest)" where the files say "Song (Remix)" and "Song".
    private static IEnumerable<string> Keys(string title) => new[] { BotText.Key(BotText.Plain(title)), RecordingMatch.TitleKey(title) }.Distinct();
    // Owner #165: a starred word ("Trap N*ggas") is looked for among the songs that spell it out, and the other way round.
    private IEnumerable<LocalSong> Named(string title) => Keys(title).SelectMany(key => _titles[key])
        .Concat((title.Contains('*') ? _songs : _starred).Where(s => Keys(RecordingMatch.Uncensored(RecordingMatch.CensoredLike(s.Title, title)))
            .Intersect(Keys(RecordingMatch.Uncensored(RecordingMatch.CensoredLike(title, s.Title)))).Any()))
        .Distinct();
    private static TimeSpan? Length(LocalSong s) => s.Duration > TimeSpan.Zero ? s.Duration : null;
    private static bool ByArtist(MusicRequest request, LocalSong s, bool lengths = true) => RecordingMatch.Fits(request, s.Artist, s.Title, lengths ? Length(s) : null);
    // A song put out under another name (the uploader of a leak, a compilation) often keeps that name
    // as its album artist. That counts only together with the length.
    private static bool ByAlbumArtist(MusicRequest request, LocalSong s) => s.AlbumArtist.Length > 0 && request.Duration is not null && Length(s) is {} length
        && RecordingMatch.Fits(request, s.AlbumArtist, s.Title, length);
    public LocalSong? Find(MusicRequest request) => Named(request.Title)
        .Where(s => ByArtist(request, s) || ByAlbumArtist(request, s))
        .OrderByDescending(s => s.Visible)
        .ThenByDescending(s => ByArtist(request, s))
        .ThenByDescending(s => request.Explicit == true && s.Explicit)
        .ThenByDescending(s => BotText.Key(request.Title) == BotText.Key(s.Title))
        .ThenBy(s => request.Seconds is {} seconds ? Math.Abs(s.Duration.TotalSeconds - seconds) : 0)
        .ThenBy(s => s.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    /// <summary>Owner #165: the song in any cut by the same artist (<see cref="RecordingMatch.SameSong"/>), when the very
    /// recording is not there. For You leaves such songs out.</summary>
    public LocalSong? FindSong(MusicRequest request) => Find(request) ?? Named(request.Title)
        .Where(s => RecordingMatch.SameSong(request, s.Artist, s.Title) || s.AlbumArtist.Length > 0 && RecordingMatch.SameSong(request, s.AlbumArtist, s.Title))
        .OrderByDescending(s => s.Visible).FirstOrDefault();
    public string MissingReason(MusicRequest request)
    {
        var named = Named(request.Title).ToArray();
        var candidates = named.Where(s => ByArtist(request with { Seconds = null }, s, lengths: false)).ToArray();
        if (request.Seconds is {} seconds && candidates.Where(s => s.Duration > TimeSpan.Zero).OrderBy(s => Math.Abs(s.Duration.TotalSeconds - seconds)).FirstOrDefault() is {} near)
            return $"Different recording length: Spotify {TimeSpan.FromSeconds(seconds):m\\:ss}, local {near.Duration:m\\:ss}. A different version will not be substituted.";
        // The same title and length under a name Spotify does not give: likely the same song, but not known to be.
        if (request.Duration is not null && named.FirstOrDefault(s => Length(s) is not null && ByArtist(request with { Artist = s.Artist }, s)) is {} other)
            return $"Same title and length in your library, but by {other.Artist}. It is not taken for the same recording without a shared artist.";
        return "No matching local recording (artist, title and version checked)";
    }
}
