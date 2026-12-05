namespace CrcOverlay.Core;

public sealed record Speaker(
    string Callsign,
    long FrequencyHz,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt)
{
    public bool IsTransmitting => EndedAt is null;

    /// <summary>When this speaker was last heard: now if still transmitting, else when they stopped.</summary>
    public DateTimeOffset LastHeard(DateTimeOffset now) => EndedAt ?? now;
}

/// <summary>
/// Keeps the set of recent speakers. Not thread-safe: call from one thread (the UI thread).
/// Times are supplied by the caller (arrival time of the log line), since the log's own
/// timestamps only have one-second resolution.
/// </summary>
public sealed class SpeakerTracker
{
    private readonly Dictionary<string, Speaker> _speakers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How long a speaker stays listed after they stop transmitting.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Safety net for a missed End event: treat a transmission this long as ended.</summary>
    public TimeSpan MaxTransmission { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Drop controller callsigns (anything containing '_').</summary>
    public bool IgnoreControllers { get; set; } = true;

    /// <summary>When any pilot most recently started transmitting.</summary>
    public DateTimeOffset? LastTransmissionAt { get; private set; }

    public void Apply(StationTxEvent ev, DateTimeOffset at)
    {
        if (IgnoreControllers && AfvLogParser.IsController(ev.Callsign)) return;

        if (ev.Kind == TxKind.Begin)
        {
            // A new transmission moves the speaker to the top, even if they were already listed.
            _speakers[ev.Callsign] = new Speaker(ev.Callsign, ev.FrequencyHz, at, null);
            LastTransmissionAt = at;
        }
        else if (_speakers.TryGetValue(ev.Callsign, out var s) && s.IsTransmitting)
        {
            _speakers[ev.Callsign] = s with { EndedAt = at };
        }
        // An End with no matching Begin (e.g. we started tailing mid-transmission) is ignored:
        // we don't know when it started, so it can't be placed chronologically.
    }

    /// <summary>Marks every open transmission as ended (voice session started or stopped).</summary>
    public void EndAll(DateTimeOffset at)
    {
        foreach (var s in _speakers.Values.Where(s => s.IsTransmitting).ToList())
            _speakers[s.Callsign] = s with { EndedAt = at };
    }

    public void Clear()
    {
        _speakers.Clear();
        LastTransmissionAt = null;
    }

    /// <summary>
    /// Current speakers, newest first (by when they began their latest transmission).
    /// Removes expired entries.
    /// </summary>
    public IReadOnlyList<Speaker> Snapshot(DateTimeOffset now)
    {
        foreach (var s in _speakers.Values.ToList())
        {
            if (s.IsTransmitting && now - s.StartedAt > MaxTransmission)
                _speakers[s.Callsign] = s with { EndedAt = s.StartedAt + MaxTransmission };
        }
        foreach (var s in _speakers.Values.ToList())
        {
            if (s.EndedAt is { } ended && now - ended > Retention)
                _speakers.Remove(s.Callsign);
        }
        return _speakers.Values
            .OrderByDescending(s => s.StartedAt)
            .ThenBy(s => s.Callsign, StringComparer.Ordinal)
            .ToList();
    }
}
