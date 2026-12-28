namespace Noctis.Services.Search;

/// <summary>Native playlist import data. Reading/importing metadata never requests audio.</summary>
public interface IOnlinePlaylistImports
{
    event Action? Changed;
    IReadOnlyList<OnlineImportJob> Snapshot();
    OnlineImportedPlaylist? Read(Guid playlistId);
    Task ImportAsync(string links, CancellationToken ct);
    Task CheckLibraryAsync(CancellationToken ct);
    Task<int> DownloadMissingAsync(Guid playlistId, CancellationToken ct);
    /// <summary>Stop managing the import, keeping the native playlist and music.</summary>
    Task RemoveAsync(Guid playlistId, CancellationToken ct);
    /// <summary>Owner #325: the playlist is an import, and songs not in the library can be added to it.</summary>
    bool CanEdit(Guid playlistId) => false;
    /// <summary>The user took songs out of the playlist or put them back.</summary>
    Task EditedAsync(Guid playlistId) => Task.CompletedTask;
    /// <summary>Takes listed songs the library lacks out by position, or puts them back.</summary>
    void SetRemoved(Guid playlistId, IEnumerable<int> positions, bool removed) { }
    /// <summary>Adds songs not in the library (metadata only). Returns how many were new.</summary>
    Task<int> AddSongsAsync(Guid playlistId, IReadOnlyList<OnlineSong> songs) => Task.FromResult(0);
}

public sealed record OnlineImportJob(Guid Id, string Name, string Url, int Found, int Total, string Status,
    bool Complete, bool Stopped, string ArtworkUrl = "")
{
    public bool HasMissing => Complete && !Stopped && Found < Total;
}

/// <summary>Song may be null for an unavailable position; positions and duplicate entries are retained.</summary>
public sealed record OnlinePlaylistEntry(int Position, OnlineSong? Song, string Issue);
public sealed record OnlineImportedPlaylist(OnlineImportJob Import, IReadOnlyList<OnlinePlaylistEntry> Entries);
