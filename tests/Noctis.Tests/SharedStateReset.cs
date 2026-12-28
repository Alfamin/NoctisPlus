using System.Reflection;
using FreeMusicFinder;
using Noctis.Features.WordLyrics;
using Noctis.Helpers;
using Noctis.Localization;
using Noctis.Services.Search;
using Noctis.ViewModels;
using Xunit.v3;

[assembly: Noctis.Tests.SharedStateReset]

namespace Noctis.Tests;

/// <summary>
/// Noctis Plus: the app keeps a few settings for the whole process (interface scale, language, Liquid Glass, the online
/// source). The suite runs many classes in one process, so a test that left one of them changed broke unrelated tests
/// after it, different ones on every machine (2.10.0's CI: a 125 % scale, Spanish texts, an extra menu entry). Puts them
/// back after every test. It checks nothing and hides nothing: a test's own result is already decided when this runs.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class SharedStateResetAttribute : BeforeAfterTestAttribute
{
    private static readonly FieldInfo[] LocListeners =
    [
        ListenersOf(nameof(Loc.PropertyChanged)), ListenersOf(nameof(Loc.CultureChanged)),
    ];

    private static FieldInfo ListenersOf(string name) => typeof(Loc).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"Loc.{name} has no backing field any more.");

    // The built-in downloader, word timing and the artist page's lookups that a test with the whole main window leaves
    // running: later artist and album pages asked them, showed "Loading songs…" and dropped the logo they were given.
    private static readonly FieldInfo[] LeftRunning =
    [
        Static(typeof(FreeMusicPlugin), "<Current>k__BackingField"), Static(typeof(WordLyricsFeature), "<Current>k__BackingField"),
        Static(typeof(MetadataHelper), "_albumArtworkFetcher"), Static(typeof(MetadataHelper), "_artistVideoFetcher"),
        Static(typeof(MetadataHelper), "_artistArt"),
    ];

    private static FieldInfo Static(Type type, string name) => type.GetField(name, BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"{type.Name}.{name} is gone: point this cleanup at what replaced it.");

    // A view model or view, or a lambda inside one. {loc:T} bindings hold on weakly through types of their own and stay.
    private static bool IsPage(object? target)
    {
        var type = target?.GetType();
        while (type?.DeclaringType is { } outer) type = outer;
        return type?.Namespace is "Noctis.ViewModels" or "Noctis.Views";
    }

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        // Pages of finished tests listen to the language for good; their lists belong to a UI thread that is gone, and the
        // next language change threw halfway through and stayed in that language.
        foreach (var field in LocListeners)
        {
            if (field.GetValue(Loc.Instance) is not Delegate all) continue;
            Delegate? kept = all;
            foreach (var one in all.GetInvocationList())
                if (IsPage(one.Target)) kept = Delegate.Remove(kept, one);
            if (!ReferenceEquals(kept, all)) field.SetValue(Loc.Instance, kept);
        }
        Quietly(() => { if (Loc.Instance.Culture.Name != "en") Loc.Instance.SetCulture("en"); });
        Quietly(() => { if (UiScale.Factor != 1) UiScale.SetFactor(1); });
        Quietly(() => { if (AppGlass.IsActive) AppGlass.Clear(); });
        Quietly(() => OnlineMusicSearch.Current = null);
        foreach (var field in LeftRunning) field.SetValue(null, null);
        Noctis.Models.Album.ShowSongCountOnCards = true;
        Noctis.Models.Album.SetSongCountFormat(null);
        Noctis.Models.Album.SetDisplayTextFormats(null, null);
        Noctis.Models.Album.SetDurationText(null);
        Noctis.Services.LyricsSidecarLocator.Configure(null, null, null, null);
        Noctis.Services.MemoryTrim.IsAudioPlaying = null;
        // What the main window hooks up for the app's life: extra rows in every song and album menu, and openers.
        TrackContextMenuBuilder.PluginCommandSource = null;
        TrackContextMenuBuilder.CreateMixCommand = null;
        TrackContextMenuBuilder.OtherVersionsSource = null;
        TrackContextMenuBuilder.SwitchVersionCommand = null;
        TrackContextMenuBuilder.ArtistPhotoSource = null;
        PluginLibraryMenu.Source = null;
        LyricsReel.Opener = null;
        PlayerViewModel.OpenMusicVideoPicker = null;
        PlayerViewModel.OpenMusicVideoSave = null;
    }

    // The value is set before its listeners hear of it; a listener left over from an earlier test may throw.
    private static void Quietly(Action reset) { try { reset(); } catch (InvalidOperationException) { } }
}
