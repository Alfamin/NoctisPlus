using Avalonia;
using Avalonia.Controls;
using Noctis.Models;

namespace Noctis.Tests;

/// <summary>
/// Noctis Plus draws lyric words with its own cells (a "word-base" TextBlock inside MotionWordCell), not upstream's
/// KaraokeWordText: upstream's layout tests measure those.
/// </summary>
internal static class PlusWordCells
{
    public static bool IsWord(Visual v) => v is TextBlock { DataContext: WordTiming } t
        && (t is Noctis.Controls.KaraokeWordText ? t.Classes.Contains("word-sweep") : t.Classes.Contains("word-base"));

    /// <summary>Where the word's glyphs start and end inside its TextBlock (what LyricWrapPanel aligns rows by).</summary>
    public static (double Left, double Right) GlyphSpan(TextBlock t)
    {
        if (t is Noctis.Controls.KaraokeWordText upstream) return upstream.GlyphSpan;   // the phone's page
        var glyphs = t.TextLayout.Width;
        var left = (t.DataContext as WordTiming)?.IsRightToLeft == true
            ? System.Math.Max(t.Padding.Left, t.Bounds.Width - t.Padding.Right - glyphs)
            : t.Padding.Left;
        return (left, left + glyphs);
    }
}
