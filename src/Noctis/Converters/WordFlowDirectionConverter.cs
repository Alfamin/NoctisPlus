using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Noctis.Converters;

/// <summary>
/// A lyric word is laid out in its own paragraph direction (upstream #269): in a left-to-right paragraph a Persian
/// word with a zero-width non-joiner ("می‌خواهم") drew its two halves swapped.
/// </summary>
public sealed class WordFlowDirectionConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text && Noctis.Controls.TextDirection.FirstStrong(text) is { } direction ? direction : FlowDirection.LeftToRight;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
