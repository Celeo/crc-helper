using CrcOverlay.Core;

namespace CrcOverlay.Core.Tests;

public class AfvLogParserTests
{
    [Theory]
    [InlineData("Fri Dec  4 22:39:46 2026: ATCRadioSimulation: StationRxBegin event: 135450000: N72JW", TxKind.Begin, 135450000L, "N72JW")]
    [InlineData("Fri Dec  4 22:39:47 2026: ATCRadioSimulation: StationRxEnd event: 135450000: N72JW\r", TxKind.End, 135450000L, "N72JW")]
    [InlineData("Fri Dec  4 22:39:47 2026: ATCRadioSimulation: StationRxBegin event: 135450000: SEA_16_CTR", TxKind.Begin, 135450000L, "SEA_16_CTR")]
    public void Parses_station_events(string line, TxKind kind, long freq, string callsign)
    {
        Assert.True(AfvLogParser.TryParseStationEvent(line, out var ev));
        Assert.Equal(new StationTxEvent(kind, freq, callsign), ev);
    }

    [Theory]
    [InlineData("Fri Oct 30 20:02:37 2026: ATCRadioSimulation: FrequencyRxBegin event: 128325000")]
    [InlineData("Fri Oct 30 20:02:37 2026: ATCRadioSimulation: XMIT XCVR ID:  17")]
    [InlineData("")]
    public void Ignores_other_lines(string line) =>
        Assert.False(AfvLogParser.TryParseStationEvent(line, out _));

    [Fact]
    public void Parses_space_padded_timestamp()
    {
        Assert.True(AfvLogParser.TryParseTimestamp("Fri Dec  4 22:39:46 2026: x: y", out var ts));
        Assert.Equal(new DateTime(2026, 12, 4, 22, 39, 46), ts);
    }

    [Fact]
    public void Detects_session_boundaries()
    {
        Assert.True(AfvLogParser.IsSessionBoundary(@"Fri Dec  4 22:39:31 2026: FLAT: IMPL CRC 2.18.3 resource C:\x base https://voice1.vatsim.net"));
        Assert.True(AfvLogParser.IsSessionBoundary("Fri Dec  4 22:41:59 2026: EventTransferManager: Shutdown completed"));
        Assert.False(AfvLogParser.IsSessionBoundary("Fri Dec  4 22:41:59 2026: afv::ATCClient: Audio Stopped"));
    }

    [Fact]
    public void Formats_frequency() => Assert.Equal("128.325", AfvLogParser.FormatFrequency(128325000));
}

public class SpeakerTrackerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 22, 0, 0, TimeSpan.Zero);
    private static StationTxEvent Begin(string cs) => new(TxKind.Begin, 128325000, cs);
    private static StationTxEvent End(string cs) => new(TxKind.End, 128325000, cs);

    [Fact]
    public void Newest_first_and_transmitting_state()
    {
        var t = new SpeakerTracker();
        t.Apply(Begin("AAL1"), T0);
        t.Apply(End("AAL1"), T0.AddSeconds(2));
        t.Apply(Begin("DAL2"), T0.AddSeconds(3));

        var snap = t.Snapshot(T0.AddSeconds(4));
        Assert.Equal(["DAL2", "AAL1"], snap.Select(s => s.Callsign));
        Assert.True(snap[0].IsTransmitting);
        Assert.False(snap[1].IsTransmitting);
        Assert.Equal(T0.AddSeconds(3), t.LastTransmissionAt);
    }

    [Fact]
    public void Speaking_again_moves_to_top_without_duplicate()
    {
        var t = new SpeakerTracker();
        t.Apply(Begin("AAL1"), T0);
        t.Apply(End("AAL1"), T0.AddSeconds(1));
        t.Apply(Begin("DAL2"), T0.AddSeconds(2));
        t.Apply(End("DAL2"), T0.AddSeconds(3));
        t.Apply(Begin("AAL1"), T0.AddSeconds(4));

        Assert.Equal(["AAL1", "DAL2"], t.Snapshot(T0.AddSeconds(5)).Select(s => s.Callsign));
    }

    [Fact]
    public void Expires_after_retention_measured_from_end()
    {
        var t = new SpeakerTracker { Retention = TimeSpan.FromSeconds(30) };
        t.Apply(Begin("AAL1"), T0);
        t.Apply(End("AAL1"), T0.AddSeconds(10));

        Assert.Single(t.Snapshot(T0.AddSeconds(39)));
        Assert.Empty(t.Snapshot(T0.AddSeconds(41)));
    }

    [Fact]
    public void Filters_controllers_by_default()
    {
        var t = new SpeakerTracker();
        t.Apply(Begin("SEA_16_CTR"), T0);
        Assert.Empty(t.Snapshot(T0));
        Assert.Null(t.LastTransmissionAt);

        t.IgnoreControllers = false;
        t.Apply(Begin("SEA_16_CTR"), T0);
        Assert.Single(t.Snapshot(T0));
    }

    [Fact]
    public void Missed_end_is_capped()
    {
        var t = new SpeakerTracker { MaxTransmission = TimeSpan.FromMinutes(2), Retention = TimeSpan.FromSeconds(30) };
        t.Apply(Begin("AAL1"), T0);
        Assert.False(t.Snapshot(T0.AddMinutes(2.1))[0].IsTransmitting);
        Assert.Empty(t.Snapshot(T0.AddMinutes(3)));
    }

    [Fact]
    public void Session_boundary_ends_open_transmissions()
    {
        var t = new SpeakerTracker();
        t.Apply(Begin("AAL1"), T0);
        t.EndAll(T0.AddSeconds(1));
        Assert.False(t.Snapshot(T0.AddSeconds(2))[0].IsTransmitting);
    }

    [Fact]
    public void Real_log_blocked_transmissions()
    {
        // Real AFV.log excerpt: four pilots keyed up at once on 128.325 (Oct 30 2026).
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "afv-sample.log");
        var t = new SpeakerTracker();
        int n = 0;
        bool sawFourAtOnce = false;
        foreach (var line in File.ReadLines(path))
        {
            if (!AfvLogParser.TryParseStationEvent(line, out var ev)) continue;
            var at = T0.AddMilliseconds(100 * n++); // preserve order, distinct times
            t.Apply(ev, at);
            sawFourAtOnce |= t.Snapshot(at).Count(s => s.IsTransmitting) == 4;
        }

        Assert.True(sawFourAtOnce);
        var snap = t.Snapshot(T0.AddMilliseconds(100 * n));
        Assert.Equal(8, snap.Count); // distinct pilots in the excerpt
        Assert.Equal("SWA3878", snap[0].Callsign); // last to key up
        Assert.Equal(snap.Count, snap.Select(s => s.Callsign).Distinct().Count());
    }
}

public class LogTailerTests
{
    [Fact]
    public async Task Follows_appended_lines_from_end()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "AFV.log");
        await File.WriteAllTextAsync(path, "old line that must be skipped\r\n");

        var lines = new List<string>();
        using var tailer = new LogTailer(path) { PollInterval = TimeSpan.FromMilliseconds(20) };
        var opened = new TaskCompletionSource();
        tailer.AvailabilityChanged += ok => { if (ok) opened.TrySetResult(); };
        tailer.LineReceived += l => { lock (lines) lines.Add(l); };
        tailer.Start();
        await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await using (var w = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            await w.WriteAsync("first\r\nsec"u8.ToArray());
            await w.FlushAsync();
            await Task.Delay(100);
            await w.WriteAsync("ond\r\n"u8.ToArray()); // a line split across writes
        }

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline) { lock (lines) if (lines.Count >= 2) break; await Task.Delay(20); }

        lock (lines) Assert.Equal(["first", "second"], lines);
        dir.Delete(recursive: true);
    }
}
