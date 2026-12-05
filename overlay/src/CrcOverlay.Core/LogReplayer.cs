namespace CrcOverlay.Core;

/// <summary>
/// Replays a saved AFV.log excerpt in (scaled) real time, using each line's own timestamp.
/// For testing the overlay without being connected. Long idle gaps are shortened.
/// </summary>
public static class LogReplayer
{
    public static async Task ReplayAsync(string path, Action<string> onLine, double speed,
        CancellationToken ct, TimeSpan? maxGap = null)
    {
        var gapCap = maxGap ?? TimeSpan.FromSeconds(5);
        DateTime? previous = null;

        foreach (var line in File.ReadLines(path))
        {
            ct.ThrowIfCancellationRequested();
            if (AfvLogParser.TryParseTimestamp(line, out var ts))
            {
                if (previous is { } p && ts > p)
                {
                    var gap = TimeSpan.FromTicks((long)((ts - p).Ticks / speed));
                    await Task.Delay(gap < gapCap ? gap : gapCap, ct);
                }
                previous = ts;
            }
            onLine(line);
        }
    }
}
