using System.Text.Json.Serialization;

namespace Noctis.Models;

/// <summary>
/// A single persisted playback event. Title/Artist are denormalized so the
/// log stays readable even after the track leaves the library.
/// </summary>
public class PlayHistoryEvent
{
    /// <summary>Members a newer Noctis saved that this build does not know, written back
    /// unchanged so an older build sharing the data folder does not erase them (GitHub #230).</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? ExtensionData { get; set; }

    public Guid TrackId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public DateTime PlayedAtUtc { get; set; }

    /// <summary>True when the user skipped away before hearing half the track.</summary>
    public bool Skipped { get; set; }

    /// <summary>Owner #183: the song's length when it was played. A stream never joins the library, so without this
    /// every streamed play counted as a 3:30 song in Statistics and the Wrap. Absent in older logs.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? Seconds { get; set; }
    /// <summary>
    /// How long the song was actually heard in this play, in milliseconds (the phone logs it;
    /// see <see cref="Noctis.Services.PlayHistoryService.SetListened"/>). Null on events logged
    /// before it existed, and on plays the desktop logged: <see cref="Noctis.Services.PlayListening"/>
    /// estimates those.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ListenedMs { get; set; }
}
