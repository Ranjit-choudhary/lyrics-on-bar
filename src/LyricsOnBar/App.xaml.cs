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
    private WidgetWindow? _hoverAnchor;
    private SettingsWindow? _settingsWindow;
    private DispatcherTimer? _tick;
    private DispatcherTimer? _hoverTimer;
    private DispatcherTimer? _layoutTimer;
    private Native.WinEventProc? _foregroundProc;
    private IntPtr _foregroundHook;
    private HwndSource? _messageWindow;
    private LyricView? _lastView;
    private int _currentIndex = -1;
    private bool _tickRunning;
    private bool _userHidden;
    private string _layoutSignature = string.Empty;
    private string? _lastTrackId;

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

        _activateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateName);
        ThreadPool.RegisterWaitForSingleObject(_activateSignal, (_, _) => Dispatcher.BeginInvoke(OpenSettings), null, -1, false);

        SystemIntegration.MigrateFromOldName();
        if (!SettingsStore.Current.CreatedDesktopShortcut)
        {
            SystemIntegration.CreateDesktopShortcut();
            SettingsStore.Update(s => s.CreatedDesktopShortcut = true);
        }
        else
        {
            SystemIntegration.RepairDesktopShortcut();
        }

        if (SettingsStore.Current.StartWithWindows) SystemIntegration.SetStartWithWindows(true);

        CreateTray();
        CreateMessageWindow();
        _engine = new LyricEngine();
        _media = new MediaWatcher(Dispatcher);
        _media.Changed += _ => OnMediaChanged();

        _tick = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(100) };
        _tick.Tick += async (_, _) => await TickAsync();
        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _hoverTimer.Tick += (_, _) => EvaluateHover();
        // Cheap safety net: taskbar moved, explorer restarted, a monitor plugged in, or a window covered the bar.
        _layoutTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _layoutTimer.Tick += (_, _) => RefreshLayout(force: false);
        _layoutTimer.Start();

        _foregroundProc = OnForegroundChanged;
        _foregroundHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _foregroundProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);

        SettingsStore.Changed += OnSettingsChanged;
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(() => RefreshLayout(force: true));
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(ApplyStyleEverywhere);

        RefreshLayout(force: true);
        await _media.StartAsync();

        if (!e.Args.Contains("--startup") && !e.Args.Contains("--background")) OpenSettingsIfFirstRun();
        _ = CheckForUpdatesAsync(silent: true);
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
            Icon = new System.Drawing.Icon(iconStream),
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
        if (_userHidden) _hover?.Hide();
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

    private void UpdateFullscreenState()
    {
        var hideFullscreen = SettingsStore.Current.HideInFullscreen;
        foreach (var widget in _widgets.Values)
        {
            widget.SetFullscreenHidden(hideFullscreen && widget.Bar is { } bar && Native.IsFullscreenOn(bar.Monitor));
        }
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
            var view = _userHidden ? null : BuildView(playing, frame);
            if (view != _lastView || _userHidden)
            {
                _lastView = view;
                foreach (var widget in _widgets.Values) widget.Show(view);
            }

            if (_hover is { IsVisible: true })
            {
                _hover.Update(playing, _engine.Document, _currentIndex, _engine.LyricSource,
                    playing is null ? 0 : _engine.GetOffsetMs(playing.Track), _engine.IsSearching);
            }

            // Only run fast while music plays (or lyrics are being fetched); otherwise sleep.
            var busy = playing is { IsPlaying: true } || _engine.IsSearching;
            _tick.Interval = playing is { IsPlaying: true } ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromMilliseconds(500);
            if (!busy && _hover is not { IsVisible: true }) _tick.Stop();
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

    private LyricView? BuildView(NowPlaying? playing, TaskbarLyrics.Core.Models.LyricDisplayFrame frame)
    {
        if (playing is null) return null;
        var settings = SettingsStore.Current;
        if (settings.HideWhenPaused && !playing.IsPlaying) return null;
        var paused = !playing.IsPlaying;

        var track = playing.Track;
        var heading = string.IsNullOrWhiteSpace(track.Artist) ? track.Title : $"{track.Title} — {track.Artist}";
        var doc = _engine!.Document;
        if (doc is null || doc.Lines.Count == 0 ||
            frame.CurrentLine == LyricSyncService.SearchingText || frame.CurrentLine == LyricSyncService.NoLyricsText)
        {
            var status = _engine.IsSearching ? "Searching lyrics…" : "No synced lyrics for this song";
            return new LyricView(heading, status, playing.Cover, IsStatus: true, paused);
        }

        if (frame.IsPureMusic) return new LyricView("♪  Instrumental", heading, playing.Cover, IsStatus: true, paused);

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

        return new LyricView(main, sub, playing.Cover, IsStatus: false, paused);
    }

    // ---------- Hover panel & menu ----------

    private void OnWidgetHover(WidgetWindow widget)
    {
        _hoverAnchor = widget;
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
        if (overWidget && _hover is not { IsVisible: true })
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
        if (_hover is null)
        {
            _hover = new HoverPanel();
            _hover.MouseLeave += (_, _) => _hoverTimer?.Start();
            _hover.Command += OnHoverCommand;
        }

        _hover.Update(_media.Current, _engine?.Document, _currentIndex, _engine?.LyricSource,
            _engine?.GetOffsetMs(_media.Current.Track) ?? 0, _engine?.IsSearching == true);
        _hover.ShowAbove(_hoverAnchor);
        // Size is known after first layout; place again so it hugs the taskbar.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (_hoverAnchor is not null) _hover.ShowAbove(_hoverAnchor); });
        _hoverTimer?.Start();
        EnsureTicking();
    }

    private async void OnHoverCommand(string command)
    {
        if (_media is null || _engine is null) return;
        var track = _media.Current?.Track;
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
            case "earlier" when track is not null: await _engine.NudgeOffsetAsync(track, +250); break;
            case "later" when track is not null: await _engine.NudgeOffsetAsync(track, -250); break;
            case "resetoffset" when track is not null: await _engine.ResetOffsetAsync(track); break;
            case "copy": CopyLyrics(); break;
            case "settings": _hover?.Hide(); OpenSettings(); break;
        }

        EnsureTicking();
    }

    private void CopyLyrics()
    {
        if (_engine?.Document is not { Lines.Count: > 0 } doc || _media?.Current is not { } playing) return;
        var sb = new StringBuilder();
        sb.AppendLine($"{playing.Track.Title} — {playing.Track.Artist}").AppendLine();
        foreach (var line in doc.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            sb.AppendLine(line.Text.Trim());
            if (!string.IsNullOrWhiteSpace(line.Translation)) sb.AppendLine($"   {line.Translation.Trim()}");
        }

        try
        {
            Clipboard.SetText(sb.ToString());
            _tray?.ShowBalloonTip(2500, "Lyrics copied", $"{playing.Track.Title} is on your clipboard.", Forms.ToolTipIcon.None);
        }
        catch
        {
            // Clipboard busy (another app holds it); ignore.
        }
    }

    private void ShowWidgetMenu(WidgetWindow widget)
    {
        _hover?.Hide();
        var s = SettingsStore.Current;
        var menu = new ContextMenu();
        menu.Items.Add(Item("Open Lyrics on Bar", OpenSettings, bold: true));
        menu.Items.Add(new Separator());

        var displays = new MenuItem { Header = "Show on" };
        foreach (var (display, index) in CurrentDisplays.Select((d, i) => (d, i)))
        {
            var layout = s.LayoutFor(display.Id);
            var id = display.Id;
            var item = Check(display.Label(index + 1), layout?.Enabled == true, () => SetDisplayEnabled(id, layout?.Enabled != true));
            item.IsEnabled = display.Taskbar is not null;
            displays.Items.Add(item);
        }

        menu.Items.Add(displays);

        if (widget.Bar is { } bar && s.LayoutFor(bar.DisplayId) is { } current)
        {
            var position = new MenuItem { Header = "Position on this display" };
            foreach (var (anchor, label) in new[] { (TaskbarAnchor.Left, "Left"), (TaskbarAnchor.Center, "Center"), (TaskbarAnchor.Right, "Right") })
            {
                position.Items.Add(Check(label, current.Anchor == anchor, () => SettingsStore.Update(x =>
                {
                    if (x.LayoutFor(bar.DisplayId) is { } l) { l.Anchor = anchor; l.Offset = 0; }
                })));
            }

            menu.Items.Add(position);
        }

        var second = new MenuItem { Header = "Second line" };
        foreach (var (mode, label) in new[] { (SecondLine.None, "Next lyric line"), (SecondLine.EnglishMeaning, "English meaning"), (SecondLine.Original, "Original script") })
            second.Items.Add(Check(label, s.SecondLine == mode, () => SettingsStore.Update(x => x.SecondLine = mode)));
        menu.Items.Add(second);

        menu.Items.Add(Check("Write lyrics in English letters", s.Romanize, () => SettingsStore.Update(x => x.Romanize = !x.Romanize)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Copy lyrics", CopyLyrics));
        menu.Items.Add(Item("Search lyrics again", ClearLyricCache));
        menu.Items.Add(Item("Hide for now  (Ctrl+Alt+L)", ToggleUserHidden));
        menu.Items.Add(Item("Exit Lyrics on Bar", ExitApp));

        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private static MenuItem Item(string header, Action action, bool bold = false)
    {
        var item = new MenuItem { Header = header, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        item.Click += (_, _) => action();
        return item;
    }

    private static MenuItem Check(string header, bool isChecked, Action action)
    {
        var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = isChecked };
        item.Click += (_, _) => action();
        return item;
    }
}
