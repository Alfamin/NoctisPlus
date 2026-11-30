using Avalonia;
using Avalonia.Controls;
using Noctis.Features.LyricMotion;
using Noctis.Models;

namespace Noctis.Controls;

/// <summary>
/// The Plus word row: upstream's placement (<see cref="LyricWrapPanel"/>: rows end at their edge, a right-to-left
/// line reads from the right, as its resting copy does), then, with Lyric Motion's right-to-left setting on, English
/// runs inside a right-to-left line are put back in left-to-right order.
/// </summary>
public sealed class LyricWordWrapPanel : LyricWrapPanel
{
    public static readonly StyledProperty<LyricLine?> LineProperty = AvaloniaProperty.Register<LyricWordWrapPanel, LyricLine?>(nameof(Line));
    public LyricLine? Line { get => GetValue(LineProperty); set => SetValue(LineProperty, value); }

    protected override bool ReadsRightToLeft => MotionWordCell.GetRightToLeftEnabled(this)
        ? Script.FlowsRightToLeft(Line?.Text, MotionWordCell.GetRightToLeftSong(this))
        : RightToLeft;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LineProperty || change.Property == MotionWordCell.RightToLeftEnabledProperty
            || change.Property == MotionWordCell.RightToLeftSongProperty) InvalidateArrange();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var result = base.ArrangeOverride(finalSize);
        if (!MotionWordCell.GetRightToLeftEnabled(this) || !ReadsRightToLeft) return result;
        // No per-frame work: only wrapping/resizing or a change of settings reaches here.
        var rows = Children.Where(c => c.IsVisible).GroupBy(c => Math.Round(c.Bounds.Y, 1));
        foreach (var row in rows)
        {
            var cells = row.ToArray();
            for (var i = 0; i < cells.Length; i++)
            {
                if (Direction(cells[i]) != Noctis.Features.LyricMotion.TextDirection.LeftToRight) continue;
                var last = i;   // the run's last English word; neutral cells after it stay where they are
                for (var end = i + 1; end < cells.Length && Direction(cells[end]) is Noctis.Features.LyricMotion.TextDirection.LeftToRight or Noctis.Features.LyricMotion.TextDirection.Neutral; end++)
                    if (Direction(cells[end]) == Noctis.Features.LyricMotion.TextDirection.LeftToRight) last = end;
                if (last == i) continue;
                // Placed mirrored (first word rightmost): the run takes the same span, first word leftmost.
                var x = cells[last].Bounds.X;
                for (var k = i; k <= last; k++)
                {
                    var box = cells[k].Bounds;
                    cells[k].Arrange(new Rect(x, box.Y, box.Width, box.Height));
                    x += box.Width;
                }
                i = last;
            }
        }
        return result;
    }

    private static Noctis.Features.LyricMotion.TextDirection Direction(Control cell) => Script.Of((cell.DataContext as WordTiming)?.Text);
}
