using Noctis.Models;
using Xunit;

namespace Noctis.Tests;

/// <summary>The album page footer ("2 songs, 0 min" for a 40-second album): the length was cut
/// down to whole minutes instead of rounded, so a short album read 0 min and 3:59 read 3 min.</summary>
public class AlbumDurationFormatTests
{
    private static Album WithLength(TimeSpan length) => new() { TotalDuration = length };

    [Theory]
    [InlineData(40, "40 sec")]         // Noctis Plus: seconds under a minute
    [InlineData(239, "3 min")]         // Noctis Plus: whole minutes
    [InlineData(150, "2 min")]
    [InlineData(149, "2 min")]
    [InlineData(0, "")]
    [InlineData(3 * 3600 + 59, "3h 0m")]
    public void TotalDurationFormatted_RoundsToTheNearestMinute(int seconds, string expected)
        => Assert.Equal(expected, WithLength(TimeSpan.FromSeconds(seconds)).TotalDurationFormatted);
}
