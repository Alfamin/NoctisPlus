using System.Text.Json;
using Noctis.Helpers;

namespace Noctis.Services.Lyrics;

/// <summary>
/// Owner #324: which source a song's found lyrics came from, and whether the user picked it over the song's word timing.
/// Without it a pick was shown once and the online or WordLyrics timing beside the song was back on the next play, and the
/// credit under saved lyrics had no source to name. Only notes: no lyrics file is moved, changed or removed.
/// </summary>
internal sealed class LyricsPicks(string filePath)
{
    internal sealed record Pick(string Source, DateTime At, bool OverTiming, bool Saved = false);

    public static LyricsPicks Default { get; set; } = new(Path.Combine(AppPaths.DataRoot, "lyrics_picks.json"));

    /// <summary>The lyrics file is written shortly after the note; one changed later than this is somebody else's.</summary>
    private static readonly TimeSpan Slack = TimeSpan.FromMinutes(1);

    private readonly object _lock = new();
    private Dictionary<Guid, Pick>? _picks;

    public Pick? Get(Guid track) { lock (_lock) return Load().GetValueOrDefault(track); }

    public void Set(Guid track, string source, bool overTiming) { lock (_lock) { Load()[track] = new(source, DateTime.UtcNow, overTiming); Save(); } }

    /// <summary>The picked lyrics were saved as the song's file: the file shows from now on, still named after its source.</summary>
    public void MarkSaved(Guid track)
    {
        lock (_lock)
            if (Load().TryGetValue(track, out var pick)) { _picks![track] = pick with { At = DateTime.UtcNow, Saved = true }; Save(); }
    }

    public void Remove(Guid track) { lock (_lock) if (Load().Remove(track)) Save(); }

    /// <summary>The source of lyrics read from <paramref name="file"/>, while the file is still the one saved then.</summary>
    public string? SourceOf(Guid track, string? file) => file is not null && Get(track) is { } pick && !NewerThan(file, pick) ? pick.Source : null;

    /// <summary>The picked source shows instead of the song's timing: until any of its lyrics files but the online timing changes.</summary>
    public string? PickedOverTiming(Guid track, string? song)
    {
        if (Get(track) is not { OverTiming: true, Saved: false } pick || string.IsNullOrWhiteSpace(song)) return null;
        foreach (var ext in new[] { ".lyricsfile", ".ttml", ".elrc", ".lrc" })
            foreach (var file in LyricsSidecarLocator.CandidatePaths(song, ext))
                if (File.Exists(file) && NewerThan(file, pick) && !(ext == ".ttml" && OnlineTimingAside.IsOnline(file))) return null;
        return pick.Source;
    }

    private static bool NewerThan(string file, Pick pick)
    {
        try { return File.GetLastWriteTimeUtc(file) > pick.At + Slack; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
    }

    private Dictionary<Guid, Pick> Load()
    {
        if (_picks is not null) return _picks;
        try
        {
            if (File.Exists(filePath)) return _picks = JsonSerializer.Deserialize<Dictionary<Guid, Pick>>(File.ReadAllText(filePath)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { DebugLogger.Warn(DebugLogger.Category.Lyrics, "LyricsPicks.Load", ex.Message); }
        return _picks = new();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            var temp = filePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_picks));
            File.Move(temp, filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { DebugLogger.Warn(DebugLogger.Category.Lyrics, "LyricsPicks.Save", ex.Message); }
    }
}
