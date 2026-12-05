using System.Globalization;
using System.Text.RegularExpressions;

namespace CrcOverlay.Core;

public enum TxKind { Begin, End }

/// <summary>A station (pilot or controller) starting or stopping a transmission.</summary>
public readonly record struct StationTxEvent(TxKind Kind, long FrequencyHz, string Callsign);

/// <summary>
/// Parses lines from afv_native's AFV.log, e.g.
/// <c>Fri Dec  4 22:39:46 2026: ATCRadioSimulation: StationRxBegin event: 135450000: N72JW</c>
/// </summary>
public static partial class AfvLogParser
{
    [GeneratedRegex(@"StationRx(Begin|End) event: (\d+): (\S+)\s*$")]
    private static partial Regex StationRxRegex();

    /// <summary>Timestamp prefix: ctime style, day of month space-padded, local time, no zone.</summary>
    [GeneratedRegex(@"^\w{3} (\w{3}) +(\d{1,2}) (\d{2}:\d{2}:\d{2}) (\d{4}): ")]
    private static partial Regex TimestampRegex();

    public static bool TryParseStationEvent(string line, out StationTxEvent ev)
    {
        ev = default;
        if (!line.Contains("StationRx", StringComparison.Ordinal)) return false; // fast path
        var m = StationRxRegex().Match(line);
        if (!m.Success || !long.TryParse(m.Groups[2].ValueSpan, out var freq)) return false;
        ev = new StationTxEvent(
            m.Groups[1].ValueSpan.SequenceEqual("Begin") ? TxKind.Begin : TxKind.End,
            freq,
            m.Groups[3].Value);
        return true;
    }

    /// <summary>
    /// True for lines that mark the start or end of a CRC voice session; any transmissions still
    /// "open" at that point will never get their End event.
    /// </summary>
    public static bool IsSessionBoundary(string line) =>
        line.Contains(": FLAT: IMPL ", StringComparison.Ordinal) ||
        line.Contains("EventTransferManager: Shutdown completed", StringComparison.Ordinal) ||
        line.Contains("Disconnected from AFV API Server", StringComparison.Ordinal);

    /// <summary>Parses the line's local-time timestamp (1 s resolution). Used for replay only.</summary>
    public static bool TryParseTimestamp(string line, out DateTime local)
    {
        local = default;
        var m = TimestampRegex().Match(line);
        if (!m.Success) return false;
        var text = $"{m.Groups[1].Value} {m.Groups[2].Value.PadLeft(2, '0')} {m.Groups[3].Value} {m.Groups[4].Value}";
        return DateTime.TryParseExact(text, "MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal, out local);
    }

    /// <summary>Controller callsigns always contain an underscore (SEA_16_CTR); aircraft never do.</summary>
    public static bool IsController(string callsign) => callsign.Contains('_');

    /// <summary>135450000 → "135.450"</summary>
    public static string FormatFrequency(long hz) =>
        (hz / 1_000_000.0).ToString("0.000", CultureInfo.InvariantCulture);
}
