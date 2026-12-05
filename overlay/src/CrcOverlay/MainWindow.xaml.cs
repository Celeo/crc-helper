using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CrcOverlay.Core;

namespace CrcOverlay;

public partial class MainWindow : Window
{
    private readonly Settings _settings;
    private readonly StartupOptions _options;
    private readonly SpeakerTracker _tracker = new();
    private readonly ObservableCollection<SpeakerRow> _rows = new();
    private readonly DispatcherTimer _timer;
    private LogTailer? _tailer;
    private CancellationTokenSource? _replayCts;

    private static readonly Brush TxBrush = Frozen(Color.FromRgb(0x4C, 0xFF, 0x8A));
    private static readonly Brush IdleBrush = Frozen(Color.FromRgb(0xE8, 0xEC, 0xF0));
    private static readonly Brush DimBrush = Frozen(Color.FromRgb(0x7C, 0x87, 0x92));
    private static readonly Brush WarnBrush = Frozen(Color.FromRgb(0xFF, 0xB3, 0x47));
    private static readonly Brush ReplayBrush = Frozen(Color.FromRgb(0x5A, 0xB4, 0xFF));

    public MainWindow(Settings settings, StartupOptions options)
    {
        _settings = settings;
        _options = options;
        InitializeComponent();

        Rows.ItemsSource = _rows;
        ApplySettings();
        PlaceWindow();

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Normal,
            (_, _) => Refresh(), Dispatcher);
        _timer.Start();

        SourceInitialized += (_, _) => MakeNonActivating();
        // Some full-screen/borderless apps push topmost windows down; re-assert it.
        Deactivated += (_, _) => { Topmost = false; Topmost = true; };
        Loaded += (_, _) => StartSource();
        Closing += (_, _) => Shutdown();
        Refresh();
    }

    // ---- Data source -------------------------------------------------------------------

    private void StartSource()
    {
        if (_options.ReplayPath is { } replay)
        {
            SetStatus(ReplayBrush, "REPLAY");
            _replayCts = new CancellationTokenSource();
            var ct = _replayCts.Token;
            Task.Run(async () =>
            {
                try { await LogReplayer.ReplayAsync(replay, OnLine, _options.ReplaySpeed, ct); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { _ = Dispatcher.BeginInvoke(() => SetStatus(WarnBrush, "REPLAY ERROR", ex.Message)); return; }
                _ = Dispatcher.BeginInvoke(() => SetStatus(DimBrush, "REPLAY DONE"));
            });
            return;
        }

        _tailer = new LogTailer(_options.LogPath);
        _tailer.LineReceived += OnLine;
        _tailer.AvailabilityChanged += ok => Dispatcher.BeginInvoke(() =>
        {
            if (ok) SetStatus(TxBrush, "LIVE", _options.LogPath);
            else SetStatus(WarnBrush, "NO AFV.LOG", $"Waiting for {_options.LogPath}");
        });
        _tailer.Start();
    }

    /// <summary>Called on a background thread for every new log line.</summary>
    private void OnLine(string line)
    {
        // Stamp with arrival time: the log's own timestamps are only to the second.
        var at = DateTimeOffset.Now;
        if (AfvLogParser.TryParseStationEvent(line, out var ev))
            Dispatcher.BeginInvoke(() => { _tracker.Apply(ev, at); Refresh(); });
        else if (AfvLogParser.IsSessionBoundary(line))
            Dispatcher.BeginInvoke(() => { _tracker.EndAll(at); Refresh(); });
    }

    // ---- Rendering ---------------------------------------------------------------------

    private void Refresh()
    {
        var now = DateTimeOffset.Now;
        var speakers = _tracker.Snapshot(now);
        double retention = _tracker.Retention.TotalSeconds;

        // Reconcile in place (keyed by callsign) so rows don't flicker.
        for (int i = _rows.Count - 1; i >= 0; i--)
            if (!speakers.Any(s => s.Callsign == _rows[i].Callsign)) _rows.RemoveAt(i);

        for (int i = 0; i < speakers.Count; i++)
        {
            var s = speakers[i];
            int existing = IndexOf(s.Callsign);
            SpeakerRow row;
            if (existing < 0) { row = new SpeakerRow(s.Callsign); _rows.Insert(i, row); }
            else
            {
                row = _rows[existing];
                if (existing != i) _rows.Move(existing, i);
            }

            row.Frequency = AfvLogParser.FormatFrequency(s.FrequencyHz);
            row.FrequencyVisibility = _settings.ShowFrequency ? Visibility.Visible : Visibility.Collapsed;
            if (s.IsTransmitting)
            {
                row.Age = "TX";
                row.Fade = 1.0;
                row.CallsignBrush = TxBrush;
                row.AgeBrush = TxBrush;
                row.TxVisibility = Visibility.Visible;
            }
            else
            {
                var since = (now - s.EndedAt!.Value).TotalSeconds;
                row.Age = $"{Math.Max(0, (int)since)}s";
                row.Fade = 1.0 - 0.6 * Math.Clamp(since / retention, 0, 1);
                row.CallsignBrush = IdleBrush;
                row.AgeBrush = DimBrush;
                row.TxVisibility = Visibility.Hidden;
            }
        }

        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = $"No transmissions in last {(int)retention}s";
        LastTxText.Text = _tracker.LastTransmissionAt is { } last
            ? $"LAST {last.LocalDateTime:HH:mm:ss}"
            : "LAST --:--:--";
    }

    private int IndexOf(string callsign)
    {
        for (int i = 0; i < _rows.Count; i++)
            if (_rows[i].Callsign == callsign) return i;
        return -1;
    }

    private void SetStatus(Brush brush, string text, string? tooltip = null)
    {
        StatusDot.Fill = brush;
        StatusText.Text = text;
        Card.ToolTip = tooltip;
    }

    // ---- Settings & menu ---------------------------------------------------------------

    private void ApplySettings()
    {
        _tracker.Retention = TimeSpan.FromSeconds(Math.Clamp(_settings.RetentionSeconds, 5, 600));
        _tracker.IgnoreControllers = !_settings.ShowControllers;
        Card.Opacity = Math.Clamp(_settings.Opacity, 0.3, 1.0);
        Scale.ScaleX = Scale.ScaleY = Math.Clamp(_settings.Scale, 0.5, 3.0);
        ShowFrequencyItem.IsChecked = _settings.ShowFrequency;
        ShowControllersItem.IsChecked = _settings.ShowControllers;
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.ShowFrequency = ShowFrequencyItem.IsChecked;
        _settings.ShowControllers = ShowControllersItem.IsChecked;
        ApplySettings();
        Refresh();
        _settings.Save();
    }

    private void Scale_Click(object sender, RoutedEventArgs e) => SetFromTag(sender, v => _settings.Scale = v);
    private void Opacity_Click(object sender, RoutedEventArgs e) => SetFromTag(sender, v => _settings.Opacity = v);

    private void SetFromTag(object sender, Action<double> set)
    {
        if (sender is MenuItem { Tag: string tag } &&
            double.TryParse(tag, System.Globalization.CultureInfo.InvariantCulture, out var v))
        {
            set(v);
            ApplySettings();
            _settings.Save();
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e) { _tracker.Clear(); Refresh(); }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        DragMove();
        _settings.Left = Left;
        _settings.Top = Top;
        _settings.Save();
    }

    private void PlaceWindow()
    {
        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vw = SystemParameters.VirtualScreenWidth, vh = SystemParameters.VirtualScreenHeight;

        if (_settings.Left is { } l && _settings.Top is { } t &&
            l >= vl && t >= vt && l < vl + vw - 40 && t < vt + vh - 40)
        {
            Left = l;
            Top = t;
        }
        else
        {
            // Default: top-right of the primary work area.
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - 240;
            Top = wa.Top + 40;
        }
    }

    private void Shutdown()
    {
        _timer.Stop();
        _replayCts?.Cancel();
        _tailer?.Dispose();
        _settings.Left = Left;
        _settings.Top = Top;
        _settings.Save();
    }

    // ---- Win32: never take focus away from CRC, and stay out of Alt+Tab ----------------

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    private void MakeNonActivating()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var style = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)(style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

public sealed class SpeakerRow(string callsign) : INotifyPropertyChanged
{
    public string Callsign { get; } = callsign;

    private string _frequency = "";
    private string _age = "";
    private double _fade = 1;
    private Brush? _callsignBrush;
    private Brush? _ageBrush;
    private Visibility _txVisibility = Visibility.Hidden;
    private Visibility _frequencyVisibility = Visibility.Visible;

    public string Frequency { get => _frequency; set => Set(ref _frequency, value); }
    public string Age { get => _age; set => Set(ref _age, value); }
    public double Fade { get => _fade; set => Set(ref _fade, value); }
    public Brush? CallsignBrush { get => _callsignBrush; set => Set(ref _callsignBrush, value); }
    public Brush? AgeBrush { get => _ageBrush; set => Set(ref _ageBrush, value); }
    public Visibility TxVisibility { get => _txVisibility; set => Set(ref _txVisibility, value); }
    public Visibility FrequencyVisibility { get => _frequencyVisibility; set => Set(ref _frequencyVisibility, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
