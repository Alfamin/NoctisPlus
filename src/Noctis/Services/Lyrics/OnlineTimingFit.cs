using System.Diagnostics;
using System.Globalization;

namespace Noctis.Services.Lyrics;

/// <summary>
/// Desktop decoder adapter for the portable Core signal-fit algorithm. This host keeps ffmpeg
/// decoding; Android can feed the same Core analyzer PCM from Media3 without importing ffmpeg.
/// </summary>
internal static class OnlineTimingFit
{
    public sealed record Word(double Start, double End, bool First);
    public sealed record Result(double? Shift, double Estimate, double Sharpness, double EnergyEstimate, double Significance, int Words);

    internal const int MinWords = OnlineTimingSignalFit.MinWords;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public static IReadOnlyList<Word> WordsOf(string? ttml) =>
        OnlineTimingSignalFit.WordsOf(ttml).Select(w => new Word(w.Start, w.End, w.First)).ToArray();

    public static Result Measure(IReadOnlyList<double> flux, IReadOnlyList<double> energy, IReadOnlyList<Word> words)
    {
        var coreWords = words.Select(w => new OnlineTimingSignalFit.Word(w.Start, w.End, w.First)).ToArray();
        return FromCore(OnlineTimingSignalFit.Measure(flux, energy, coreWords));
    }

    public static string Shift(string ttml, double seconds) => OnlineTimingSignalFit.Shift(ttml, seconds);

    /// <summary>Decodes a local file with the desktop ffmpeg host, then calls the shared Core analyzer.</summary>
    public static async Task<Result?> CheckAsync(string ffmpeg, string audioPath, string ttml, CancellationToken ct)
    {
        var words = OnlineTimingSignalFit.WordsOf(ttml);
        if (words.Count < MinWords) return new Result(null, 0, 0, 0, 0, words.Count);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        var psi = new ProcessStartInfo { FileName = ffmpeg, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-nostats", "-hide_banner", "-v", "error", "-t", "900", "-i", audioPath,
                     "-map", "0:a:0", "-ac", "1", "-ar", "16000", "-f", "f32le", "-" })
            psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p == null) return null;
            using var kill = timeout.Token.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } });
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException) { }
            var errors = p.StandardError.ReadToEndAsync(timeout.Token);
            var features = new OnlineTimingSignalFit.Features();
            var buffer = new byte[64 * 1024];
            int carry = 0, n;
            while ((n = await p.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(carry), timeout.Token)) > 0)
            {
                n += carry;
                int whole = n / 4 * 4;
                for (int i = 0; i < whole; i += 4) features.Add(BitConverter.ToSingle(buffer, i));
                carry = n - whole;
                if (carry > 0) Buffer.BlockCopy(buffer, whole, buffer, 0, carry);
            }
            await errors;
            await p.WaitForExitAsync(timeout.Token);
            return p.ExitCode == 0 ? FromCore(OnlineTimingSignalFit.Measure(features.Flux, features.Energy, words)) : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    }

    private static Result FromCore(OnlineTimingSignalFit.Result result) =>
        new(result.Shift, result.Estimate, result.Sharpness, result.EnergyEstimate, result.Significance, result.Words);
}
