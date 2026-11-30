using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using TaskbarLyrics.Core.Services;
using Forms = System.Windows.Forms;

namespace LyricsOnBar;

public partial class App : Application
{
    private const string InstanceName = "Local\\LyricsOnBar.SingleInstance";
    private const string ActivateName = "Local\\LyricsOnBar.Activate";
    private const int HotkeyId = 0x4C42; // "LB"

    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateSignal;
    private MediaWatcher? _media;
    private LyricEngine? _engine;
    private Forms.NotifyIcon? _tray;
    private readonly Dictionary<string, WidgetWindow> _widgets = new(StringComparer.OrdinalIgnoreCase);
    private HoverPanel? _hover;
    private HoverPanel? _floating;
    private WidgetWindow? _hoverAnchor;
    private SettingsWindow? _settingsWindow;
    private DispatcherTimer? _tick;
    private DispatcherTimer? _hoverTimer;
    private DispatcherTimer? _layoutTimer;
    private Native.WinEventProc? _foregroundProc;
    private IntPtr _foregroundHook;
    private HwndSource? _messageWindow;
    private LyricView? _lastView;
    private DateTime? _emptySince;
    private int _taskbarMisses;
    private DispatcherTimer? _zOrderTimer;
    private int _currentIndex = -1;
    private bool _tickRunning;
    private bool _userHidden;
    private string _layoutSignature = string.Empty;
    private string? _lastTrackId;
    private VocalRecognizer? _recognizer;
    private string? _heardLine;
    private string? _heardForTrack;

    /// <summary>Monitors detected at the last layout pass (left to right).</summary>
    public List<DisplayInfo> CurrentDisplays { get; private set; } = [];

    public UpdateInfo? AvailableUpdate { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length == 2 && e.Args[0] == "--snapshot")
        {
#pragma warning disable WPF0001
            ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001
            base.OnStartup(e);
            Snapshot.Run(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length == 3 && e.Args[0] == "--listen-test")
        {
            // Developer aid: `LyricsOnBar.exe --listen-test <seconds> <log>` downloads the speech model if needed,
            // listens to whatever is playing, writes what it hears, and exits. No windows.
            base.OnStartup(e);
            await ListenTest.RunAsync(int.Parse(e.Args[1], System.Globalization.CultureInfo.InvariantCulture), e.Args[2]);
            Shutdown();
            return;
        }

        StartupTrace.Mark("OnStartup");
        _instanceMutex = new Mutex(true, InstanceName, out var isFirst);
        if (!isFirst)
        {
            // Already running: ask the first instance to open its window, then quit.
            try { EventWaitHandle.OpenExisting(ActivateName).Set(); } catch { }
            Shutdown();
            return;
        }

#pragma warning disable WPF0001
        ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001
        base.OnStartup(e);

        StartupTrace.Mark("theme + base");
        _activateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateName);
        ThreadPool.RegisterWaitForSingleObject(_activateSignal, (_, _) => Dispatcher.BeginInvoke(OpenSettings), null, -1, false);

        // Only what the bar needs to appear runs now; tray icon (loads WinForms), shortcut and autostart
        // upkeep, and the update check wait until the first lyric is on screen.
        SystemIntegration.MigrateFromOldName();
        StartupTrace.Mark("migrate");
        // The lyric engine (caches, sources) builds on a worker thread while WPF sets up windows here.
        var engineBuilding = Task.Run(() => new LyricEngine());
        _media = new MediaWatcher(Dispatcher);
        SpotifyAccount.Changed += OnSpotifyChanged;
        _media.Changed += _ => OnMediaChanged();
        var mediaStarting = _media.StartAsync(); // connect to Windows' media sessions while the rest is set up
        StartupTrace.Mark("media start kicked");
        CreateMessageWindow();
        StartupTrace.Mark("msg window");
        StartupTrace.Mark("engine + media");
        _tick = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(100) };
        _tick.Tick += async (_, _) => await TickAsync();
        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _hoverTimer.Tick += (_, _) => EvaluateHover();
        // Cheap safety net: taskbar moved, explorer restarted, a monitor plugged in, or a window covered the bar.
        _layoutTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _layoutTimer.Tick += (_, _) => RefreshLayout(force: false);
        _layoutTimer.Start();
        // The shell re-raises the taskbar over us when its flyouts close (quick settings, calendar, Start);
        // a z-order peek every 250 ms costs nothing and puts the bar back before anyone notices.
        _zOrderTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _zOrderTimer.Tick += (_, _) =>
        {
            // Also catches a browser video going fullscreen, which resizes the window without switching to another one.
            UpdateFullscreenState();
            foreach (var w in _widgets.Values) w.KeepAboveTaskbar();
        };
        _zOrderTimer.Start();

        _foregroundProc = OnForegroundChanged;
        _foregroundHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _foregroundProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);

        SettingsStore.Changed += OnSettingsChanged;
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(() => RefreshLayout(force: true));
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(ApplyStyleEverywhere);

        StartupTrace.Mark("timers + hooks");
        RefreshLayout(force: true);
        StartupTrace.Mark("layout");
        _engine = await engineBuilding;
        StartupTrace.Mark("engine ready");
        await mediaStarting;
        StartupTrace.Mark("media started");
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, FinishStartup);
        if (!e.Args.Contains("--startup") && !e.Args.Contains("--background")) OpenSettingsIfFirstRun();
    }

    /// <summary>Startup work the bar doesn't need to show its first lyric.</summary>
    private void FinishStartup()
    {
        CreateTray();
        StartupTrace.Mark("tray");
        if (SystemIntegration.IsPackaged)
        {
            // Store install: Start-menu entry comes with the package; no desktop shortcut without asking.
        }
        else if (!SettingsStore.Current.CreatedDesktopShortcut)
        {
            SystemIntegration.CreateDesktopShortcut();
            SettingsStore.Update(s => s.CreatedDesktopShortcut = true);
        }
        else
        {
            SystemIntegration.RepairDesktopShortcut();
        }

        if (SettingsStore.Current.StartWithWindows) SystemIntegration.SetStartWithWindows(true);
        StartupTrace.Mark("shortcut + autostart");
        if (!SystemIntegration.IsPackaged) _ = CheckForUpdatesAsync(silent: true); // the Store updates packaged installs
    }

    private void OpenSettingsIfFirstRun()
    {
        var marker = System.IO.Path.Combine(SettingsStore.Folder, ".welcomed");
        if (System.IO.File.Exists(marker)) return;
        System.IO.Directory.CreateDirectory(SettingsStore.Folder);
        System.IO.File.WriteAllText(marker, DateTime.Now.ToString("O"));
        OpenSettings();
    }

    // ---------- Tray, hotkey ----------

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Lyrics on Bar", null, (_, _) => OpenSettings());
        var showOn = new Forms.ToolStripMenuItem("Show on");
        menu.Items.Add(showOn);
        menu.Items.Add("Hide / show lyrics   Ctrl+Alt+L", null, (_, _) => ToggleUserHidden());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApp());
        menu.Opening += (_, _) =>
        {
            showOn.DropDownItems.Clear();
            foreach (var (display, index) in CurrentDisplays.Select((d, i) => (d, i)))
            {
                var layout = SettingsStore.Current.LayoutFor(display.Id);
                var item = new Forms.ToolStripMenuItem(display.Label(index + 1)) { Checked = layout?.Enabled == true, Enabled = display.Taskbar is not null };
                var id = display.Id;
                item.Click += (_, _) => SetDisplayEnabled(id, layout?.Enabled != true);
                showOn.DropDownItems.Add(item);
            }
        };

        using var iconStream = GetResourceStream(new Uri("pack://application:,,,/Assets/LyricsOnBar.ico"))!.Stream;
        _tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(iconStream, Forms.SystemInformation.SmallIconSize), // the sharp 16/20/24 px image, not a scaled 32
            Text = "Lyrics on Bar",
            Visible = true,
            ContextMenuStrip = menu
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) Dispatcher.BeginInvoke(OpenSettings);
        };
        _tray.BalloonTipClicked += (_, _) => Dispatcher.BeginInvoke(OpenSettings);
    }

    private void CreateMessageWindow()
    {
        var parameters = new HwndSourceParameters("LyricsOnBar.Messages") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) };
        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            const int WM_HOTKEY = 0x0312;
            if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                ToggleUserHidden();
                handled = true;
            }

            return IntPtr.Zero;
        });
        ApplyHotkey(SettingsStore.Current.HotkeyEnabled);
    }

    private void ApplyHotkey(bool enabled)
    {
        if (_messageWindow is null) return;
        Native.UnregisterHotKey(_messageWindow.Handle, HotkeyId);
        if (enabled)
        {
            const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;
            Native.RegisterHotKey(_messageWindow.Handle, HotkeyId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)'L');
        }
    }

    private void ToggleUserHidden()
    {
        _userHidden = !_userHidden;
        if (_userHidden) { _hover?.Hide(); _floating?.Hide(); }
        _lastView = null;
        EnsureTicking();
    }

    public void OpenSettings()
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            return;
        }

        RefreshLayout(force: false);
        _settingsWindow = new SettingsWindow();
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.SetNowPlaying(_media?.Current, _engine?.LyricSource, _engine?.IsSearching == true);
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    public void ClearLyricCache()
    {
        _engine?.ClearCache();
        _lastView = null;
        EnsureTicking();
    }

    public void RedetectDisplays() => RefreshLayout(force: true);

    internal void DetectDisplaysOnly() => CurrentDisplays = Displays.Detect();

    public void SetDisplayEnabled(string displayId, bool enabled) =>
        SettingsStore.Update(s =>
        {
            if (s.LayoutFor(displayId) is { } layout) layout.Enabled = enabled;
        });

    private void ExitApp()
    {
        if (_tray is not null) _tray.Visible = false;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_foregroundHook != IntPtr.Zero) Native.UnhookWinEvent(_foregroundHook);
        if (_messageWindow is not null) Native.UnregisterHotKey(_messageWindow.Handle, HotkeyId);
        _tray?.Dispose();
        _recognizer?.Dispose();
        SettingsStore.Flush();
        _media?.Dispose();
        _engine?.Dispose();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    // ---------- Updates ----------

    public async Task<UpdateInfo?> CheckForUpdatesAsync(bool silent)
    {
        if (silent && (!SettingsStore.Current.CheckForUpdates ||
                       DateTimeOffset.UtcNow - SettingsStore.Current.LastUpdateCheck < TimeSpan.FromHours(20)))
        {
            return AvailableUpdate;
        }

        var result = await UpdateChecker.CheckAsync();
        if (result is null) return null;
        SettingsStore.Update(s => s.LastUpdateCheck = DateTimeOffset.UtcNow);
        AvailableUpdate = result.IsNewer ? result : null;
        if (silent && result.IsNewer)
        {
            _tray?.ShowBalloonTip(8000, "Lyrics on Bar update", $"Version {result.Version} is available. Click to open.", Forms.ToolTipIcon.Info);
        }

        return result;
    }

    // ---------- Widgets per display ----------

    private void RefreshLayout(bool force)
    {
        var displays = Displays.Detect();
        CurrentDisplays = displays;
        var settings = SettingsStore.Current;
        var probe = settings.Clone();
        if (probe.EnsureLayouts(displays))
        {
            SettingsStore.Update(s => s.EnsureLayouts(displays)); // re-enters via OnSettingsChanged with force
            return;
        }

        // A taskbar can briefly fail to report its size (explorer busy, a shell flyout opening). Don't tear the
        // bar down for one miss; only after it has been gone for a few checks in a row.
        var taskbarMissing = displays.Any(d => d.Taskbar is null && _widgets.ContainsKey(d.Id));
        if (taskbarMissing && ++_taskbarMisses < 3) return;
        if (!taskbarMissing) _taskbarMisses = 0;

        var targets = displays
            .Where(d => d.Taskbar is not null && settings.LayoutFor(d.Id)?.Enabled == true)
            .Select(d => d.Taskbar!)
            .ToList();

        var signature = string.Join(';', targets.Select(t => $"{t.DisplayId}|{t.TaskbarRect}|{t.TrayRect}|{t.Scale}"));
        if (!force && signature == _layoutSignature)
        {
            foreach (var widget in _widgets.Values) widget.BringToFront();
            return;
        }

        _layoutSignature = signature;
        var keep = targets.Select(t => t.DisplayId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in _widgets.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            if (ReferenceEquals(_hoverAnchor, _widgets[key])) _hover?.Hide();
            _widgets[key].Close();
            _widgets.Remove(key);
        }

        foreach (var bar in targets)
        {
            if (!_widgets.TryGetValue(bar.DisplayId, out var widget))
            {
                widget = new WidgetWindow();
                widget.HoverStarted += OnWidgetHover;
                widget.HoverEnded += _ => _hoverTimer?.Start();
                widget.Clicked += OnWidgetClicked;
                widget.MenuRequested += ShowWidgetMenu;
                widget.Gesture += OnGesture;
                _widgets[bar.DisplayId] = widget;
            }

            widget.Attach(bar);
            widget.Show(_userHidden ? null : _lastView);
        }

        UpdateFullscreenState();
        _settingsWindow?.RefreshDisplays();
    }

    private void ApplyStyleEverywhere()
    {
        foreach (var widget in _widgets.Values) widget.ApplyStyle(SettingsStore.Current);
        _hover?.ApplyTheme();
        _hover?.ApplyLayout(SettingsStore.Current);
        _floating?.ApplyTheme();
        _floating?.ApplyLayout(SettingsStore.Current);
    }

    private void OnSettingsChanged(Settings previous, Settings next)
    {
        if (previous.StartWithWindows != next.StartWithWindows) SystemIntegration.SetStartWithWindows(next.StartWithWindows);
        if (previous.HotkeyEnabled != next.HotkeyEnabled) ApplyHotkey(next.HotkeyEnabled);
        var enabledBefore = string.Join(',', previous.DisplayLayouts.Where(l => l.Enabled).Select(l => l.Id).Order());
        var enabledAfter = string.Join(',', next.DisplayLayouts.Where(l => l.Enabled).Select(l => l.Id).Order());
        if (enabledBefore != enabledAfter || previous.DisplayLayouts.Count != next.DisplayLayouts.Count) RefreshLayout(force: true);
        ApplyStyleEverywhere();
        _engine?.ApplyReadability(next.Readability);
        if (previous.IncludeBrowsers != next.IncludeBrowsers) _media?.Schedule();
        _lastView = null;
        EnsureTicking();
    }

    private void OnForegroundChanged(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        // Clicking the taskbar raises it above us; put the bar back on top, and hide over fullscreen apps.
        foreach (var widget in _widgets.Values) widget.BringToFront();
        UpdateFullscreenState();
    }

    private System.Windows.Threading.DispatcherTimer? _fullscreenConfirm;

    /// <summary>
    /// Showing again is immediate; hiding waits until the fullscreen window has stayed in front for a moment,
    /// so windows that flash full-screen while switching (Alt+Tab, splash screens) don't blink the bar.
    /// </summary>
    private void UpdateFullscreenState(bool confirmed = false)
    {
        var hideFullscreen = SettingsStore.Current.HideInFullscreen;
        var pending = false;
        foreach (var widget in _widgets.Values)
        {
            var full = hideFullscreen && widget.Bar is { } bar && Native.IsFullscreenOn(bar.Monitor);
            if (full && !confirmed) { pending = true; continue; }
            widget.SetFullscreenHidden(full);
        }

        if (!pending) return;
        _fullscreenConfirm ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _fullscreenConfirm.Tick -= OnFullscreenConfirm;
        _fullscreenConfirm.Tick += OnFullscreenConfirm;
        if (!_fullscreenConfirm.IsEnabled) _fullscreenConfirm.Start(); // checked again shortly; don't keep pushing it back
    }

    private void OnFullscreenConfirm(object? sender, EventArgs e)
    {
        _fullscreenConfirm?.Stop();
        UpdateFullscreenState(confirmed: true);
    }

    // ---------- Lyrics loop ----------

    private void OnMediaChanged()
    {
        var trackId = _media?.Current?.Track.Id;
        if (trackId is not null && trackId != _lastTrackId)
        {
            _lastTrackId = trackId;
            // Once per song, after lyrics have loaded, hand unused memory back to Windows.
            var gc = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(15) };
            gc.Tick += (_, _) =>
            {
                gc.Stop();
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            };
            gc.Start();
        }

        EnsureTicking();
        _settingsWindow?.SetNowPlaying(_media?.Current, _engine?.LyricSource, _engine?.IsSearching == true);
    }

    private void EnsureTicking()
    {
        if (_tick is null) return;
        if (!_tick.IsEnabled) _tick.Start();
        _ = TickAsync();
    }

    private async Task TickAsync()
    {
        if (_tickRunning || _engine is null || _media is null || _tick is null) return;
        _tickRunning = true;
        try
        {
            var playing = _media.Current;
            var frame = await _engine.GetFrameAsync(playing);
            _currentIndex = frame.CurrentLineIndex;
            UpdateRecognizer(playing);
            var view = _userHidden ? null : BuildView(playing, frame);

            // Players briefly drop their media session between songs or while buffering; keep the last
            // view for a short grace period instead of blinking the bar off and on.
            if (view is null && !_userHidden && _lastView is not null && playing is null)
            {
                _emptySince ??= DateTime.UtcNow;
                if (DateTime.UtcNow - _emptySince < TimeSpan.FromSeconds(3))
                {
                    _tick.Interval = TimeSpan.FromMilliseconds(500);
                    return;
                }
            }
            else
            {
                _emptySince = null;
            }

            if (view != _lastView || _userHidden)
            {
                _lastView = view;
                foreach (var widget in _widgets.Values) widget.Show(view);
                if (view is not null) StartupTrace.Mark("first view shown");
            }

            if (view is { IsStatus: false } && playing is not null)
            {
                var progress = LineProgress(playing);
                foreach (var widget in _widgets.Values) widget.SetProgress(progress);
            }

            if (_hover is { IsVisible: true })
            {
                _hover.Update(playing, _engine.Document, _currentIndex, _engine.LyricSource,
                    playing is null ? 0 : _engine.GetOffsetMs(playing.Track), _engine.IsSearching, _media?.Modes, LikeFor(playing));
            }

            UpdateFloating(playing);

            // Only run fast while music plays (or lyrics are being fetched); otherwise sleep.
            var busy = playing is { IsPlaying: true } || _engine.IsSearching;
            _tick.Interval = playing is { IsPlaying: true } ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromMilliseconds(500);
            if (!busy && _hover is not { IsVisible: true } && _floating is not { IsVisible: true }) _tick.Stop();
            if (_settingsWindow is not null && frame.CurrentLineIndex <= 0)
                _settingsWindow.SetNowPlaying(playing, _engine.LyricSource, _engine.IsSearching);
        }
        catch
        {
            // Keep the loop alive; the next media event retries.
        }
        finally
        {
            _tickRunning = false;
        }
    }

    private static bool IsBrowserTrack(NowPlaying? playing) => playing?.Track.SourceApp == "Browser";

    private LyricView? BuildView(NowPlaying? playing, TaskbarLyrics.Core.Models.LyricDisplayFrame frame)
    {
        if (playing is null) return null;
        var settings = SettingsStore.Current;
        if (settings.HideWhenPaused && !playing.IsPlaying) return null;
        var paused = !playing.IsPlaying;

        var track = playing.Track;
        var heading = string.IsNullOrWhiteSpace(track.Artist) ? track.Title : $"{track.Title} — {track.Artist}";
        var trackLabel = string.IsNullOrWhiteSpace(track.Artist) ? track.Title : $"{track.Title} · {track.Artist}";
        var doc = _engine!.Document;
        if (doc is null || doc.Lines.Count == 0 ||
            frame.CurrentLine == LyricSyncService.SearchingText || frame.CurrentLine == LyricSyncService.NoLyricsText)
        {
            // Browsers play all kinds of videos; only songs with lyrics belong on the bar.
            if (IsBrowserTrack(playing)) return null;

            if (!_engine.IsSearching && _heardForTrack == track.Id && _heardLine is { } heard)
            {
                // Last resort: words recognised from the audio on this PC.
                return new LyricView(heard, paused ? "Paused" : "♪ heard from the song · may lag a few seconds", playing.Cover, IsStatus: false, paused, trackLabel);
            }

            var status = _engine.IsSearching ? "Searching lyrics…"
                : settings.RecognizeVocals && SpeechModel.IsReady && playing.IsPlaying ? "No lyrics online · listening to the song…"
                : "No synced lyrics for this song";
            return new LyricView(heading, status, playing.Cover, IsStatus: true, paused, trackLabel);
        }

        if (frame.IsPureMusic) return new LyricView("♪  Instrumental", heading, playing.Cover, IsStatus: true, paused, trackLabel);

        var main = string.IsNullOrWhiteSpace(frame.CurrentLine) ? "♪" : frame.CurrentLine.Trim();
        if (frame.CurrentLineIndex < 0) main = $"♪  {track.Title}";
        string sub;
        if (paused)
        {
            sub = "Paused";
        }
        else if (settings.SecondLine != SecondLine.None && frame.CurrentLineIndex >= 0 && !string.IsNullOrWhiteSpace(frame.CurrentTranslation))
        {
            sub = frame.CurrentTranslation.Trim();
        }
        else
        {
            sub = frame.CurrentLineIndex < 0
                ? (doc.Lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.Text))?.Text ?? string.Empty)
                : frame.NextLine?.Trim() ?? string.Empty;
        }

        return new LyricView(main, sub, playing.Cover, IsStatus: false, paused, trackLabel);
    }

    /// <summary>How far playback is through the current line (0…1), for the strip under the lyric.</summary>
    private double LineProgress(NowPlaying playing)
    {
        if (_engine?.Document is not { Lines.Count: > 0 } doc || _currentIndex < 0 || _currentIndex >= doc.Lines.Count) return 0;
        var position = playing.CurrentPosition + TimeSpan.FromMilliseconds(_engine.GetOffsetMs(playing.Track));
        var start = doc.Lines[_currentIndex].Timestamp;
        var end = _currentIndex + 1 < doc.Lines.Count ? doc.Lines[_currentIndex + 1].Timestamp : start + TimeSpan.FromSeconds(5);
        if (playing.Track.Duration > TimeSpan.Zero && end > playing.Track.Duration) end = playing.Track.Duration;
        var length = (end - start).TotalMilliseconds;
        return length <= 0 ? 1 : Math.Clamp((position - start).TotalMilliseconds / length, 0, 1);
    }

    /// <summary>Runs the opt-in audio recogniser only while a playing song has no lyrics at all.</summary>
    private void UpdateRecognizer(NowPlaying? playing)
    {
        var needed = SettingsStore.Current.RecognizeVocals && SpeechModel.IsReady && !_userHidden &&
                     playing is { IsPlaying: true } && !IsBrowserTrack(playing) &&
                     _engine is { IsSearching: false, Document: null or { Lines.Count: 0 } };
        if (playing?.Track.Id != _heardForTrack)
        {
            _heardForTrack = playing?.Track.Id;
            _heardLine = null;
            _recognizer?.Stop(); // restarts below with the new song's language
        }

        if (needed && _recognizer is not { IsRunning: true })
        {
            if (_recognizer is null)
            {
                _recognizer = new VocalRecognizer();
                _recognizer.Heard += text => Dispatcher.BeginInvoke(() =>
                {
                    _heardLine = text;
                    _lastView = null;
                    EnsureTicking();
                });
            }

            _recognizer.Start(VocalRecognizer.GuessLanguage(playing!.Track.Title, playing.Track.Artist));
        }
        else if (!needed && _recognizer is { IsRunning: true })
        {
            _recognizer.Stop();
        }
    }

    private void OnGesture(string gesture)
    {
        if (gesture is "playpause" or "prev" or "next")
        {
            OnHoverCommand(gesture);
            return;
        }

        if (_engine?.Document is not { Lines.Count: > 0 } doc) return;
        var target = gesture == "line-prev" ? _currentIndex - 1 : _currentIndex + 1;
        target = Math.Clamp(target, 0, doc.Lines.Count - 1);
        OnHoverCommand($"seek:{(long)doc.Lines[target].Timestamp.TotalMilliseconds}");
    }

    // ---------- Hover panel & menu ----------

    private void OnWidgetHover(WidgetWindow widget)
    {
        _hoverAnchor = widget;
        if (!SettingsStore.Current.OpenPanelOnHover && _hover is not { IsVisible: true }) return; // click-only mode
        _hoverTimer?.Stop();
        _hoverTimer?.Start();
    }

    private void OnWidgetClicked(WidgetWindow widget)
    {
        _hoverAnchor = widget;
        ShowHover();
    }

    private void EvaluateHover()
    {
        _hoverTimer?.Stop();
        var overWidget = _hoverAnchor?.IsMouseInside == true;
        var overPanel = _hover?.IsMouseInside == true;
        if (overWidget && _hover is not { IsVisible: true } && SettingsStore.Current.OpenPanelOnHover && _hoverAnchor?.IsMouseOnButtons != true)
        {
            ShowHover();
        }
        else if (!overWidget && !overPanel && _hover is { IsVisible: true })
        {
            _hover.Hide();
        }
        else if (_hover is { IsVisible: true })
        {
            _hoverTimer?.Start(); // keep checking while the pointer is around
        }
    }

    private void ShowHover()
    {
        if (_hoverAnchor is null || _media?.Current is null || _userHidden) return;
        if (_floating is { IsVisible: true }) return; // the floating player already shows everything
        if (_hover is null)
        {
            _hover = new HoverPanel();
            _hover.MouseLeave += (_, _) => _hoverTimer?.Start();
            _hover.Command += OnHoverCommand;
            _hover.ApplyLayout(SettingsStore.Current);
        }

        _hover.Update(_media.Current, _engine?.Document, _currentIndex, _engine?.LyricSource,
            _engine?.GetOffsetMs(_media.Current.Track) ?? 0, _engine?.IsSearching == true, _media.Modes, LikeFor(_media.Current));
        _hover.ShowAbove(_hoverAnchor);
        // Size is known after first layout; place again so it hugs the taskbar.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (_hoverAnchor is not null) _hover.ShowAbove(_hoverAnchor); });
        _hoverTimer?.Start();
        EnsureTicking();
    }

    // ---------- Floating player ----------

    /// <summary>Pin button on the hover panel: turn it into a floating player right where it is.</summary>
    private void PinFloating()
    {
        var (x, y) = _hover is { IsVisible: true } ? _hover.ScreenPosition : (200, 200);
        _hover?.Hide();
        SettingsStore.Update(s => { s.FloatingPlayer = true; s.FloatingX = x; s.FloatingY = y; });
        UpdateFloating(_media?.Current);
        EnsureTicking();
    }

    private void UnpinFloating()
    {
        SettingsStore.Update(s => s.FloatingPlayer = false);
        _floating?.Hide();
    }

    /// <summary>Shows, refreshes or hides the floating player: while pinned, music is playing and nothing is fullscreen.</summary>
    private void UpdateFloating(NowPlaying? playing)
    {
        var s = SettingsStore.Current;
        var fullscreen = _widgets.Values.Any(w => w.IsFullscreenHidden);
        // A browser video without lyrics (not a song) doesn't get the floating player either.
        var notASong = IsBrowserTrack(playing) && _engine is { IsSearching: false, Document: null or { Lines.Count: 0 } };
        var want = s.FloatingPlayer && playing is not null && !_userHidden && !fullscreen && !notASong && _engine is not null;
        if (!want)
        {
            if (_floating is { IsVisible: true } && (!s.FloatingPlayer || _userHidden || fullscreen || notASong || playing is null)) _floating.Hide();
            return;
        }

        if (_floating is null)
        {
            _floating = new HoverPanel();
            _floating.MakeFloating();
            _floating.ApplyLayout(s);
            _floating.Command += c => { if (c == "pin") UnpinFloating(); else OnHoverCommand(c); };
            _floating.Moved += (x, y) => SettingsStore.Update(st => { st.FloatingX = x; st.FloatingY = y; });
        }

        _floating.Update(playing, _engine!.Document, _currentIndex, _engine.LyricSource,
            _engine.GetOffsetMs(playing!.Track), _engine.IsSearching, _media?.Modes, LikeFor(playing));
        if (!_floating.IsVisible)
        {
            var (x, y) = OnScreen(s.FloatingX ?? 200, s.FloatingY ?? 200);
            _floating.ShowFloatingAt(x, y);
        }
    }

    /// <summary>The saved position, moved onto a screen if that monitor is gone.</summary>
    private static (int X, int Y) OnScreen(int x, int y)
    {
        foreach (var screen in Forms.Screen.AllScreens)
        {
            var area = screen.WorkingArea;
            if (x >= area.Left - 40 && x < area.Right - 80 && y >= area.Top - 10 && y < area.Bottom - 60) return (x, y);
        }

        var main = Forms.Screen.PrimaryScreen!.WorkingArea;
        return (main.Left + 80, main.Top + 80);
    }

    // ---------- Like (Spotify account, optional) ----------
    private string? _likeKey;
    private string? _likeUri;
    private LikeState _likeState = LikeState.Hidden;

    /// <summary>
    /// Heart state for the hover panel. Only for Spotify; checks Liked Songs once per song, and only while the panel is open.
    /// </summary>
    private LikeState LikeFor(NowPlaying? playing)
    {
        if (!SettingsStore.Current.LikeButton) return LikeState.Hidden; // additional feature, off unless turned on
        if (playing is null || !playing.AppName.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return LikeState.Hidden;
        if (!SpotifyAccount.IsConnected) return LikeState.NeedsAccount;
        var key = playing.Track.Id;
        if (key != _likeKey)
        {
            _likeKey = key;
            _likeUri = null;
            _likeState = LikeState.Checking;
            _ = CheckLikeAsync(key, playing.Track.Title);
        }

        return _likeState;
    }

    private async Task CheckLikeAsync(string key, string title)
    {
        var uri = await SpotifyAccount.CurrentTrackUriAsync(key, title);
        bool? liked = uri is null ? null : await SpotifyAccount.IsLikedAsync(uri);
        if (key != _likeKey) return; // song changed meanwhile
        _likeUri = uri;
        _likeState = liked switch { true => LikeState.Liked, false => LikeState.NotLiked, _ => LikeState.Unavailable };
        EnsureTicking();
    }

    private async Task ToggleLikeAsync()
    {
        if (_likeUri is not { } uri || _likeState is not (LikeState.Liked or LikeState.NotLiked)) return;
        var key = _likeKey;
        var want = _likeState == LikeState.NotLiked;
        _likeState = want ? LikeState.Liked : LikeState.NotLiked;
        if (!await SpotifyAccount.SetLikedAsync(uri, want) && key == _likeKey)
        {
            _likeState = want ? LikeState.NotLiked : LikeState.Liked; // put it back
        }
    }

    /// <summary>Forget the cached heart state after connecting or disconnecting the account.</summary>
    private void OnSpotifyChanged() => Dispatcher.BeginInvoke(() =>
    {
        _likeKey = null;
        _likeState = LikeState.Hidden;
        EnsureTicking();
    });

    private async void OnHoverCommand(string command)
    {
        if (_media is null || _engine is null) return;
        var track = _media.Current?.Track;
        if (command.StartsWith("seekto:", StringComparison.Ordinal) && track is not null &&
            long.TryParse(command[7..], out var rawMs))
        {
            // From the progress bar: an exact song position, no sync offset.
            await _media.SeekAsync(TimeSpan.FromMilliseconds(Math.Max(0, rawMs)));
            EnsureTicking();
            return;
        }

        if (command.StartsWith("seek:", StringComparison.Ordinal) && track is not null &&
            long.TryParse(command[5..], out var ms))
        {
            // The bar shows a line once (position + sync offset) reaches it, so land just inside the line.
            var target = TimeSpan.FromMilliseconds(Math.Max(0, ms - _engine.GetOffsetMs(track) + 40));
            await _media.SeekAsync(target);
            EnsureTicking();
            return;
        }

        switch (command)
        {
            case "prev": await _media.PreviousAsync(); break;
            case "next": await _media.NextAsync(); break;
            case "playpause": await _media.TogglePlayPauseAsync(); break;
            case "shuffle": await _media.ToggleShuffleAsync(); break;
            case "repeat": await _media.CycleRepeatAsync(); break;
            case "earlier" when track is not null: await _engine.NudgeOffsetAsync(track, +250); break;
            case "later" when track is not null: await _engine.NudgeOffsetAsync(track, -250); break;
            case "resetoffset" when track is not null: await _engine.ResetOffsetAsync(track); break;
            case "settings": _hover?.Hide(); OpenSettings(); break;
            case "pin": PinFloating(); break;
            case "spotify-connect": _hover?.Hide(); OpenSettings(); _settingsWindow?.ShowPage("Advanced"); break;
            case "like": await ToggleLikeAsync(); break;
        }

        EnsureTicking();
    }

    /// <summary>
    /// Short right-click menu, opened just below the bar (above it for a bottom taskbar) so it never covers the lyric.
    /// Flat rows with no icon gutter; sync works here too, even when its buttons are hidden from the hover panel.
    /// </summary>
    private void ShowWidgetMenu(WidgetWindow widget)
    {
        _hover?.Hide();
        var menu = BuildMenu();
        var topTaskbar = widget.Bar is { } bar && bar.TaskbarRect.Top <= bar.MonitorRect.Top;
        menu.PlacementTarget = widget.Pill;
        menu.Placement = topTaskbar ? System.Windows.Controls.Primitives.PlacementMode.Bottom : System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.VerticalOffset = topTaskbar ? 6 : -6;
        CloseWhenFocusLeaves(menu);
        menu.IsOpen = true;
    }

    /// <summary>
    /// The bar never takes focus, so Windows doesn't tell its menu about clicks elsewhere. Close it when the user
    /// clicks anywhere outside it, or when another window comes to the front (Alt+Tab, Start).
    /// </summary>
    private void CloseWhenFocusLeaves(ContextMenu menu)
    {
        var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) }; // only runs while the menu is open
        IntPtr popup = IntPtr.Zero;
        IntPtr startForeground = IntPtr.Zero;
        var buttonWasDown = true; // ignore the right-click that opened it
        menu.Opened += (_, _) =>
        {
            // Don't take focus: activating the menu's window makes WPF drop its mouse capture and close it at once.
            if (PresentationSource.FromVisual(menu) is System.Windows.Interop.HwndSource source) popup = source.Handle;
            startForeground = Native.GetForegroundWindow();
            buttonWasDown = Native.AnyMouseButtonDown(); // the click that opened it doesn't count

            watch.Start();
        };
        menu.Closed += (_, _) => watch.Stop();
        watch.Tick += (_, _) =>
        {
            if (!menu.IsOpen || popup == IntPtr.Zero) { watch.Stop(); return; }
            var down = Native.AnyMouseButtonDown();
            var pressed = down && !buttonWasDown;
            buttonWasDown = down;
            Native.GetCursorPos(out var at);
            Native.GetWindowRect(popup, out var r);
            var inside = at.X >= r.Left && at.X < r.Right && at.Y >= r.Top && at.Y < r.Bottom || InOpenSubmenu(menu, at);
            var foreground = Native.GetForegroundWindow();
            var otherWindowInFront = foreground != startForeground && foreground != popup && foreground != IntPtr.Zero && !IsOwnWindow(foreground);
            if ((pressed && !inside) || otherWindowInFront) menu.IsOpen = false;
        };
    }

    /// <summary>True when the pointer is over a side list (like Second line's) that is open from this menu.</summary>
    private static bool InOpenSubmenu(ContextMenu menu, Native.POINT at)
    {
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (!item.IsSubmenuOpen || item.Template?.FindName("PART_Popup", item) is not System.Windows.Controls.Primitives.Popup { Child: { } child }) continue;
            if (PresentationSource.FromVisual(child) is not System.Windows.Interop.HwndSource source) continue;
            Native.GetWindowRect(source.Handle, out var r);
            if (at.X >= r.Left && at.X < r.Right && at.Y >= r.Top && at.Y < r.Bottom) return true;
        }

        return false;
    }

    private static bool IsOwnWindow(IntPtr hwnd)
    {
        _ = Native.GetWindowThreadProcessId(hwnd, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    internal ContextMenu BuildMenu()
    {
        var s = SettingsStore.Current;
        var menu = new ContextMenu { Style = (Style)FindResource("FlatMenu") };
        ApplyMenuTheme(menu.Resources);

        if (_media is null || _media.Current is not null)
        {
            menu.Items.Add(PlayerRow());
            menu.Items.Add(Divider());
        }

        menu.Items.Add(Item("Open Lyrics on Bar", OpenSettings, bold: true));
        menu.Items.Add(Divider());

        if (_media?.Current?.Track is { } track && _engine?.LyricSource is not null)
        {
            menu.Items.Add(SyncRow(track));
        }
        else if (_media is null)
        {
            menu.Items.Add(SyncRow(PreviewSamples.Track)); // --snapshot preview
        }

        var modes = new[] { (SecondLine.None, "Next line"), (SecondLine.EnglishMeaning, "English meaning"), (SecondLine.Original, "Original script") };
        // Second line: opens a small list to the side; the current choice has a tick.
        var second = new MenuItem
        {
            Header = "Second line",
            InputGestureText = modes.First(m => m.Item1 == s.SecondLine).Item2,
            Style = (Style)FindResource("FlatSubmenuItem")
        };
        foreach (var (mode, name) in modes)
        {
            var choice = Item(name, () => SettingsStore.Update(x => x.SecondLine = mode), hint: mode == s.SecondLine ? "✓" : null);
            if (mode == s.SecondLine) choice.FontWeight = FontWeights.SemiBold;
            second.Items.Add(choice);
        }

        menu.Items.Add(second);

        var romanize = Item("English letters", () => { }, hint: s.Romanize ? "On" : "Off");
        romanize.StaysOpenOnClick = true;
        romanize.Click += (_, _) =>
        {
            SettingsStore.Update(x => x.Romanize = !x.Romanize);
            romanize.InputGestureText = SettingsStore.Current.Romanize ? "On" : "Off";
        };
        menu.Items.Add(romanize);
        menu.Items.Add(Divider());
        menu.Items.Add(Item("Search lyrics again", ClearLyricCache));
        menu.Items.Add(Item("Hide for now", ToggleUserHidden, hint: "Ctrl+Alt+L"));
        menu.Items.Add(Item("Exit", ExitApp));
        return menu;
    }

    internal static void ApplyMenuTheme(ResourceDictionary resources)
    {
        var light = PlayerCard.IsAppsLight();
        System.Windows.Media.SolidColorBrush Brush(byte a, byte r, byte g, byte b) => new(System.Windows.Media.Color.FromArgb(a, r, g, b));
        resources["MenuBg"] = light ? Brush(0xFF, 0xF9, 0xF9, 0xFB) : Brush(0xFF, 0x2A, 0x2A, 0x30);
        resources["MenuFg"] = light ? Brush(0xFF, 0x18, 0x18, 0x1C) : Brush(0xFF, 0xF2, 0xF2, 0xF5);
        resources["MenuHover"] = light ? Brush(0x12, 0, 0, 0) : Brush(0x1C, 0xFF, 0xFF, 0xFF);
        resources["MenuBorder"] = light ? Brush(0x1C, 0, 0, 0) : Brush(0x26, 0xFF, 0xFF, 0xFF);
    }

    /// <summary>"Sync   −  +0.25 s  +" row; the buttons keep the menu open so several nudges are quick.</summary>
    private MenuItem SyncRow(TaskbarLyrics.Core.Models.TrackInfo track)
    {
        var label = new TextBlock { Text = "Sync", VerticalAlignment = VerticalAlignment.Center };
        var value = new TextBlock { MinWidth = 50, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 };
        void Refresh()
        {
            var ms = _engine?.GetOffsetMs(track) ?? 0;
            value.Text = ms == 0 ? "0.00 s" : $"{ms / 1000.0:+0.00;-0.00} s";
        }

        Button Mini(string glyph, string tip, Func<Task> act)
        {
            var b = new Button { Content = glyph, ToolTip = tip, Style = (Style)FindResource("MenuMiniButton") };
            b.Click += async (_, e) =>
            {
                e.Handled = true;
                await act();
                Refresh();
                EnsureTicking();
            };
            return b;
        }

        var row = new Grid { MinWidth = 196 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, -4, -6, -4) };
        controls.Children.Add(Mini("", "Lyrics late? Show them 0.25 s earlier", () => _engine!.NudgeOffsetAsync(track, +250)));
        controls.Children.Add(value);
        controls.Children.Add(Mini("", "Lyrics early? Show them 0.25 s later", () => _engine!.NudgeOffsetAsync(track, -250)));
        Grid.SetColumn(controls, 1);
        row.Children.Add(label);
        row.Children.Add(controls);
        Refresh();
        return new MenuItem { Header = row, StaysOpenOnClick = true, Style = (Style)FindResource("FlatMenuItem") };
    }

    /// <summary>
    /// Media-player row: shuffle · previous · play/pause · next · repeat. Shuffle and repeat light up in the accent
    /// colour when on, and are dimmed when the player doesn't let other apps change them. The menu stays open.
    /// </summary>
    private MenuItem PlayerRow()
    {
        var accent = PlayerCard.Accent(PlayerCard.IsAppsLight());
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -2, 0, -2) };

        Button Make(string tip, double size = 32, double font = 13)
        {
            var b = new Button { ToolTip = tip, Width = size, Height = size, FontSize = font, Margin = new Thickness(3, 0, 3, 0), Style = (Style)FindResource("MenuMiniButton") };
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            row.Children.Add(b);
            return b;
        }

        var shuffle = Make("Shuffle");
        var prev = Make("Previous");
        var play = Make("Play / pause", 36, 15);
        var next = Make("Next");
        var repeat = Make("Repeat");
        prev.Content = "";
        next.Content = "";
        shuffle.Content = "";

        void Refresh()
        {
            var playing = _media?.Current?.IsPlaying ?? true;
            play.Content = playing ? "" : ""; // pause / play
            var modes = _media is null
                ? new PlayerModes(true, global::Windows.Media.MediaPlaybackAutoRepeatMode.None) // --snapshot preview
                : _media.Modes;

            shuffle.IsEnabled = modes?.Shuffle is not null;
            shuffle.Opacity = shuffle.IsEnabled ? 1 : 0.35;
            shuffle.Foreground = modes?.Shuffle == true ? accent : (System.Windows.Media.Brush)shuffle.FindResource("MenuFg");
            shuffle.ToolTip = modes?.Shuffle switch { true => "Shuffle: on", false => "Shuffle: off", _ => "This player doesn't allow shuffle from other apps" };

            var mode = modes?.Repeat;
            repeat.IsEnabled = mode is not null;
            repeat.Opacity = repeat.IsEnabled ? 1 : 0.35;
            repeat.Content = mode == global::Windows.Media.MediaPlaybackAutoRepeatMode.Track ? "" : ""; // repeat one / all
            repeat.Foreground = mode is global::Windows.Media.MediaPlaybackAutoRepeatMode.List or global::Windows.Media.MediaPlaybackAutoRepeatMode.Track
                ? accent
                : (System.Windows.Media.Brush)repeat.FindResource("MenuFg");
            repeat.ToolTip = mode switch
            {
                global::Windows.Media.MediaPlaybackAutoRepeatMode.List => "Repeat: all",
                global::Windows.Media.MediaPlaybackAutoRepeatMode.Track => "Repeat: this song",
                global::Windows.Media.MediaPlaybackAutoRepeatMode.None => "Repeat: off",
                _ => "This player doesn't allow repeat from other apps"
            };
        }

        void On(Button b, Func<Task> act) => b.Click += async (_, e) =>
        {
            e.Handled = true;
            if (_media is null) return;
            await act();
            // Players confirm the change a moment later.
            await Task.Delay(250);
            Refresh();
            EnsureTicking();
        };

        On(shuffle, () => _media!.ToggleShuffleAsync());
        On(prev, () => _media!.PreviousAsync());
        On(play, () => _media!.TogglePlayPauseAsync());
        On(next, () => _media!.NextAsync());
        On(repeat, () => _media!.CycleRepeatAsync());
        row.Loaded += (_, _) => Refresh();

        return new MenuItem { Header = row, StaysOpenOnClick = true, Style = (Style)FindResource("FlatMenuItem"), Focusable = false };
    }

    private Separator Divider() => new() { Style = (Style)FindResource("FlatSeparator") };

    private MenuItem Item(string header, Action action, bool bold = false, string? hint = null)
    {
        var item = new MenuItem
        {
            Header = header,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            InputGestureText = hint ?? string.Empty,
            Style = (Style)FindResource("FlatMenuItem")
        };
        item.Click += (_, _) => action();
        return item;
    }
}
