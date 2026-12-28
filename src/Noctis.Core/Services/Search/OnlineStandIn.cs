using Noctis.Models;

namespace Noctis.Services.Search;

/// <summary>Shared online queue identity; hosts resolve the pending song before playback.</summary>
public static class OnlineStandIn
{
    public static Track Create(IOnlineMusicSearch source, OnlineSong song, bool keep, string? page = null) => new()
    {
        Id = IdOf(song.Id),
        Title = song.Title, Artist = song.ArtistDisplay, Album = song.Album,
        Duration = TimeSpan.FromSeconds(song.Seconds is > 0 and <= 86400 ? song.Seconds.Value : 0),
        IsExplicit = song.Explicit == true,
        PendingStream = new Noctis.ViewModels.PendingStream(source, song, keep, page),
        // Owner #290: a cover already on disk for the song shows from the start (queue rows, mini player, Now Playing).
        AlbumArtworkPath = CachedCover(source, song),
    };

    /// <summary>The stand-in's track id: the same for a catalog song every time.</summary>
    public static Guid IdOf(string songId) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes("stream:" + songId)));

    /// <summary>Owner #325: catalog songs for a picker, without those in the library. Metadata only; empty when offline.</summary>
    public static async Task<IReadOnlyList<Track>> SearchAsync(IOnlineMusicSearch source, string query, CancellationToken ct, int limit = 20)
    {
        IReadOnlyList<OnlineSong> songs = [];
        try { await foreach (var state in source.SearchAsync(query, ct).ConfigureAwait(false)) if (state.Songs.Count > 0) songs = state.Songs; }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested) { Noctis.Services.DebugLog.Write("Playlist", "online songs unavailable: " + ex.Message); }
        ct.ThrowIfCancellationRequested();
        return songs.Where(s => s.LocalTrackId is null).DistinctBy(s => s.Id).Take(limit).Select(s => Create(source, s, false)).ToArray();
    }

    private static string? CachedCover(IOnlineMusicSearch source, OnlineSong song)
    {
        try { return source.CachedQueueCover(song); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }
}
