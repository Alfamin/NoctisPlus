using System.Reflection;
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
    private static readonly FieldInfo LocListeners =
        typeof(Loc).GetField(nameof(Loc.PropertyChanged), BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Loc.PropertyChanged has no backing field any more.");

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        // Home pages of finished tests listen to the language for good; their lists belong to a UI thread that is gone,
        // and the next language change threw halfway through and stayed in that language.
        if (LocListeners.GetValue(Loc.Instance) is Delegate all)
        {
            Delegate? kept = all;
            foreach (var one in all.GetInvocationList())
                if (one.Target is HomeViewModel) kept = Delegate.Remove(kept, one);
            if (!ReferenceEquals(kept, all)) LocListeners.SetValue(Loc.Instance, kept);
        }
        Quietly(() => { if (Loc.Instance.Culture.Name != "en") Loc.Instance.SetCulture("en"); });
        Quietly(() => { if (UiScale.Factor != 1) UiScale.SetFactor(1); });
        Quietly(() => { if (AppGlass.IsActive) AppGlass.Clear(); });
        Quietly(() => OnlineMusicSearch.Current = null);
        Noctis.Models.Album.ShowSongCountOnCards = true;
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
