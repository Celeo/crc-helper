using System.Text;

namespace CrcOverlay.Core;

/// <summary>
/// Follows a log file that another process appends to (like <c>tail -f</c>). Starts at the end of
/// the file by default, so a multi-gigabyte AFV.log is never read in full. Handles the file not
/// existing yet, and the file being truncated or replaced.
/// Callbacks run on a background thread.
/// </summary>
public sealed class LogTailer : IDisposable
{
    private readonly string _path;
    private readonly bool _startAtEnd;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>A complete line was appended to the file.</summary>
    public event Action<string>? LineReceived;

    /// <summary>The file was opened (true) or lost / not found (false).</summary>
    public event Action<bool>? AvailabilityChanged;

    public LogTailer(string path, bool startAtEnd = true)
    {
        _path = path;
        _startAtEnd = startAtEnd;
    }

    public void Start() => _loop ??= Task.Run(() => RunAsync(_cts.Token));

    private async Task RunAsync(CancellationToken ct)
    {
        bool? available = null;
        bool firstOpen = true;

        void SetAvailable(bool value)
        {
            if (available == value) return;
            available = value;
            AvailabilityChanged?.Invoke(value);
        }

        while (!ct.IsCancellationRequested)
        {
            FileStream? fs = null;
            try
            {
                fs = new FileStream(_path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, bufferSize: 64 * 1024);
                // On reopen (file recreated or truncated) read the new file from its start.
                fs.Seek(firstOpen && _startAtEnd ? fs.Length : 0, SeekOrigin.Begin);
                firstOpen = false;
                SetAvailable(true);
                await PumpAsync(fs, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) { }               // missing, locked, or vanished: retry below
            catch (UnauthorizedAccessException) { }
            finally { fs?.Dispose(); }

            SetAvailable(false);
            try { await Task.Delay(TimeSpan.FromSeconds(1), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Reads appended data until the file is truncated or replaced, then returns.</summary>
    private async Task PumpAsync(FileStream fs, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        var pending = new StringBuilder();
        // Latin-1 maps every byte to a char, so a multi-byte sequence split across reads can't
        // corrupt anything; callsigns are plain ASCII anyway.
        var encoding = Encoding.Latin1;
        var lastIdentityCheck = DateTime.UtcNow;

        while (!ct.IsCancellationRequested)
        {
            int read = await fs.ReadAsync(buffer, ct);
            if (read > 0)
            {
                pending.Append(encoding.GetString(buffer, 0, read));
                EmitLines(pending);
                continue; // drain everything available before sleeping
            }

            await Task.Delay(PollInterval, ct);

            // Every couple of seconds check that the path still names the file we hold open
            // and that it hasn't shrunk.
            if (DateTime.UtcNow - lastIdentityCheck > TimeSpan.FromSeconds(2))
            {
                lastIdentityCheck = DateTime.UtcNow;
                var info = new FileInfo(_path);
                if (!info.Exists) throw new IOException("Log file disappeared");
                if (info.Length < fs.Position) return; // truncated or replaced: reopen
            }
        }
    }

    private void EmitLines(StringBuilder pending)
    {
        int start = 0;
        for (int i = 0; i < pending.Length; i++)
        {
            if (pending[i] != '\n') continue;
            int end = i > start && pending[i - 1] == '\r' ? i - 1 : i;
            LineReceived?.Invoke(pending.ToString(start, end - start));
            start = i + 1;
        }
        pending.Remove(0, start);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        _cts.Dispose();
    }
}
