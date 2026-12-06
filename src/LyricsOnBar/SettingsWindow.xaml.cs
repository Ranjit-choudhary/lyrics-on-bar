using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LyricsOnBar;

public partial class SettingsWindow : Window
{
    private bool _loading;
    private string _displaySignature = string.Empty;
    private readonly Dictionary<string, DisplayControls> _displayControls = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CheckBox> _scriptBoxes = new(StringComparer.Ordinal);
    private readonly PlayerCard _topPreview;
    private readonly PlayerCard _bottomPreview;
    private bool _downloading;

    private sealed record DisplayControls(
        CheckBox Enabled, RadioButton Left, RadioButton Center, RadioButton Right,
        Slider Offset, TextBlock OffsetHint, Slider Width, TextBlock WidthHint, FrameworkElement Details);

    private static readonly (SecondLine Value, string Label)[] SecondLineOptions =
    [
        (SecondLine.None, "Next lyric line"),
        (SecondLine.EnglishMeaning, "English meaning"),
        (SecondLine.Original, "Original script")
    ];

    public SettingsWindow()
    {
        InitializeComponent();
        NavList.SelectionChanged += (_, _) => ShowPage((NavList.SelectedItem as ListBoxItem)?.Tag as string ?? "General");
        NavList.SelectedIndex = 0;
        SecondLineBox.ItemsSource = SecondLineOptions.Select(o => o.Label).ToList();
        FontBox.ItemsSource = Fonts.SystemFontFamilies
            .Select(f => f.Source)
            .Where(name => !name.StartsWith('@'))
            .Distinct()
            .OrderBy(name => name)
            .ToList();
        // One dropdown with a tick box per language; the closed box sums up the choice.
        foreach (var script in Settings.Scripts)
        {
            var box = new CheckBox { Content = $"{script.Name}   {script.Sample}", HorizontalAlignment = HorizontalAlignment.Stretch };
            var code = script.Code;
            box.Click += (_, _) => Set(s =>
            {
                s.ReadableScripts.Remove(code);
                if (box.IsChecked == true) s.ReadableScripts.Add(code);
            });
            _scriptBoxes[code] = box;
            ScriptsBox.Items.Add(box);
        }

        ScriptsBox.SelectionChanged += (_, _) =>
        {
            if (ScriptsBox.SelectedIndex < 0) return;
            // A click on the row but beside the tick box selects the row: treat it as a tick instead.
            var picked = ScriptsBox.SelectedItem as CheckBox;
            ScriptsBox.SelectedIndex = -1;
            if (picked is not null)
            {
                picked.IsChecked = !picked.IsChecked;
                picked.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }

            ShowScriptsSummary();
        };

        BuildAccentSwatches();
        _topPreview = PreviewSamples.Card(PanelControls.Top, SettingsStore.Current);
        _bottomPreview = PreviewSamples.Card(PanelControls.Bottom, SettingsStore.Current);
        TopPreviewHost.Child = _topPreview;
        BottomPreviewHost.Child = _bottomPreview;

        VersionText.Text = $"Lyrics on Bar {UpdateChecker.CurrentVersion.ToString(3)}";
        UpdateText.Text = ((App)Application.Current).AvailableUpdate is { } update
            ? $"Version {update.Version} is available."
            : "Free and open source.";
        Load(SettingsStore.Current);
        Wire();
        SettingsStore.Changed += OnSettingsChanged;
        Closed += (_, _) => SettingsStore.Changed -= OnSettingsChanged;
    }

    public void SetNowPlaying(NowPlaying? playing, string? lyricSource, bool searching)
    {
        if (playing is null)
        {
            NowPlayingText.Text = "Nothing playing";
            NowPlayingDetail.Text = "Play something in Spotify or another music app.";
            return;
        }

        NowPlayingText.Text = $"{playing.Track.Title} — {playing.Track.Artist}";
        NowPlayingDetail.Text = searching ? $"{playing.AppName} · searching lyrics…"
            : lyricSource is null ? $"{playing.AppName} · no synced lyrics found"
            : $"{playing.AppName} · lyrics from {lyricSource}";
    }

    /// <summary>Called by the app after it re-detects monitors.</summary>
    public void RefreshDisplays()
    {
        if (!_loading) Load(SettingsStore.Current);
    }

    private void OnSettingsChanged(Settings previous, Settings next)
    {
        // Another surface (right-click menu, tray) changed something: reflect it here.
        if (!_loading) Load(next);
    }

    private void Load(Settings s)
    {
        _loading = true;
        try
        {
            ApplyAccentResources();
            BuildDisplays(s);
            FontBox.SelectedItem = (FontBox.ItemsSource as List<string>)?.FirstOrDefault(f => f == s.FontFamily);
            SizeSlider.Value = s.FontSize;
            BoldBox.IsChecked = s.BoldLyrics;
            CoverBox.IsChecked = s.ShowAlbumArt;
            AnimateBox.IsChecked = s.AnimateLines;
            DimBox.IsChecked = s.DimWhenPaused;
            SecondOnBarBox.IsChecked = s.ShowSecondLineOnBar;
            ProgressBox.IsChecked = s.LineProgressStrip;
            GesturesBox.IsChecked = s.BarGestures;
            BarButtonsBox.IsChecked = s.BarButtons;
            BarPrevBox.IsChecked = s.BarPrevButton;
            HoverOpenBox.IsChecked = s.OpenPanelOnHover;
            HoverOpenHint.Text = s.OpenPanelOnHover
                ? "Rest the pointer on the lyrics to see the player. You can also click the bar."
                : "Off. Hovering does nothing; click the bar when you want the player.";
            TopRadio.IsChecked = s.PanelControls == PanelControls.Top;
            BottomRadio.IsChecked = s.PanelControls == PanelControls.Bottom;
            var accent = (Brush)FindResource("AccentFillColorDefaultBrush");
            var stroke = (Brush)FindResource("CardStrokeColorDefaultBrush");
            TopOption.BorderBrush = s.PanelControls == PanelControls.Top ? accent : stroke;
            BottomOption.BorderBrush = s.PanelControls == PanelControls.Bottom ? accent : stroke;
            PreviewSamples.Apply(_topPreview, PanelControls.Top, s);
            PreviewSamples.Apply(_bottomPreview, PanelControls.Bottom, s);
            SyncBox.IsChecked = s.ShowSyncControls;
            SyncHint.Text = s.ShowSyncControls
                ? "The −  0.00 s  + buttons nudge this song's lyrics by a quarter second."
                : "Off. Lyrics running early or late? Turn this on, or use Sync in the right-click menu on the bar.";
            TitleMatchBox.IsChecked = s.TitleMatchFallback;
            UpdateRecognizeUi(s);
            RomanizeBox.IsChecked = s.Romanize;
            foreach (var (code, box) in _scriptBoxes) box.IsChecked = s.ReadableScripts.Contains(code);
            ScriptsBox.IsEnabled = s.Romanize;
            LikeBox.IsChecked = s.LikeButton;
            ShowAccent(s);
            _topPreview.ApplyTheme();
            _bottomPreview.ApplyTheme();
            LikeOptions.Visibility = s.LikeButton ? Visibility.Visible : Visibility.Collapsed;
            ShowScriptsSummary();

            SecondLineBox.SelectedIndex = Array.FindIndex(SecondLineOptions, o => o.Value == s.SecondLine);
            StartupBox.IsChecked = s.StartWithWindows;
            HotkeyBox.IsChecked = s.HotkeyEnabled;
            PausedBox.IsChecked = s.HideWhenPaused;
            FullscreenBox.IsChecked = s.HideInFullscreen;
            AutoUpdateBox.IsChecked = s.CheckForUpdates;
            FontPreview.FontFamily = new FontFamily(s.FontFamily);
            SizeHint.Text = $"{s.FontSize:0.#} pt";
        }
        finally
        {
            _loading = false;
        }
    }

    // ---------------- Per-display cards ----------------

    private void BuildDisplays(Settings s)
    {
        var displays = ((App)Application.Current).CurrentDisplays;
        var signature = string.Join(';', displays.Select(d => $"{d.Id}|{d.Taskbar is not null}|{s.LayoutFor(d.Id)?.Enabled}"));
        if (signature != _displaySignature)
        {
            _displaySignature = signature;
            _displayControls.Clear();
            DisplaysPanel.Children.Clear();
            for (var i = 0; i < displays.Count; i++)
            {
                DisplaysPanel.Children.Add(BuildDisplayCard(displays[i], i + 1, s.LayoutFor(displays[i].Id)));
            }

            if (displays.Count == 0)
            {
                DisplaysPanel.Children.Add(new Border
                {
                    Style = (Style)FindResource("CardBorder"),
                    Child = new TextBlock { Text = "No displays detected.", Opacity = 0.7 }
                });
            }
        }

        foreach (var (id, c) in _displayControls)
        {
            if (s.LayoutFor(id) is not { } layout) continue;
            c.Enabled.IsChecked = layout.Enabled;
            c.Left.IsChecked = layout.Anchor == TaskbarAnchor.Left;
            c.Center.IsChecked = layout.Anchor == TaskbarAnchor.Center;
            c.Right.IsChecked = layout.Anchor == TaskbarAnchor.Right;
            c.Offset.Value = layout.Offset;
            c.Width.Value = layout.Width;
            c.OffsetHint.Text = layout.Offset == 0 ? "Snapped to the chosen side" : $"Moved {Math.Abs(layout.Offset):0} px {(layout.Offset < 0 ? "left" : "right")}";
            c.WidthHint.Text = $"Up to {layout.Width:0} px · the bar is only as wide as the lyric needs";
            c.Details.Visibility = layout.Enabled ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private Border BuildDisplayCard(DisplayInfo display, int number, DisplayLayout? layout)
    {
        var id = display.Id;
        var card = new Border { Style = (Style)FindResource("CardBorder") };
        var root = new StackPanel();
        card.Child = root;

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new StackPanel();
        title.Children.Add(new TextBlock { Text = display.Label(number), FontSize = 14, FontWeight = FontWeights.SemiBold });
        title.Children.Add(new TextBlock
        {
            Text = display.Taskbar is null
                ? "Windows isn't showing a taskbar on this display (Settings → Personalization → Taskbar → show on all displays)."
                : $"Scale {display.Scale * 100:0}%  ·  {(!display.Taskbar.IsHorizontal
                    ? (display.Taskbar.TaskbarRect.Left <= display.Bounds.Left ? "taskbar on the left" : "taskbar on the right")
                    : display.Taskbar.TaskbarRect.Top <= display.Bounds.Top ? "taskbar at the top" : "taskbar at the bottom")}",
            Style = (Style)FindResource("RowHint")
        });
        header.Children.Add(title);
        var enabled = new CheckBox { Content = "Show lyrics here", VerticalAlignment = VerticalAlignment.Center, IsEnabled = display.Taskbar is not null };
        Grid.SetColumn(enabled, 1);
        header.Children.Add(enabled);
        root.Children.Add(header);

        var details = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        root.Children.Add(details);

        var anchorRow = Row("Position on the taskbar", "Right sits next to the clock and tray icons.", out var anchorHost);
        var anchors = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var group = "anchor-" + number;
        var left = new RadioButton { Content = "Left", GroupName = group, Margin = new Thickness(0, 0, 12, 0) };
        var center = new RadioButton { Content = "Center", GroupName = group, Margin = new Thickness(0, 0, 12, 0) };
        var right = new RadioButton { Content = "Right", GroupName = group };
        anchors.Children.Add(left);
        anchors.Children.Add(center);
        anchors.Children.Add(right);
        anchorHost.Child = anchors;
        details.Children.Add(anchorRow);
        details.Children.Add(new Separator { Margin = new Thickness(0, 10, 0, 10), Opacity = 0.4 });

        var offsetRow = Row("Fine-tune position", string.Empty, out var offsetHost, out var offsetHint);
        var offset = new Slider { Minimum = -900, Maximum = 900, SmallChange = 4, LargeChange = 40, Width = 260, VerticalAlignment = VerticalAlignment.Center };
        offsetHost.Child = offset;
        details.Children.Add(offsetRow);
        details.Children.Add(new Separator { Margin = new Thickness(0, 10, 0, 10), Opacity = 0.4 });

        var widthRow = Row("Maximum width", string.Empty, out var widthHost, out var widthHint);
        var width = new Slider { Minimum = 200, Maximum = 900, SmallChange = 10, LargeChange = 50, Width = 260, VerticalAlignment = VerticalAlignment.Center };
        widthHost.Child = width;
        details.Children.Add(widthRow);

        var reset = new Button { Content = "Reset position", Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        details.Children.Add(reset);

        void Layout(Action<DisplayLayout> change) => Set(s =>
        {
            if (s.LayoutFor(id) is { } l) change(l);
        });

        enabled.Click += (_, _) => Layout(l => l.Enabled = enabled.IsChecked == true);
        left.Checked += (_, _) => Layout(l => l.Anchor = TaskbarAnchor.Left);
        center.Checked += (_, _) => Layout(l => l.Anchor = TaskbarAnchor.Center);
        right.Checked += (_, _) => Layout(l => l.Anchor = TaskbarAnchor.Right);
        offset.ValueChanged += (_, e) => Layout(l => l.Offset = Math.Round(e.NewValue));
        width.ValueChanged += (_, e) => Layout(l => l.Width = Math.Round(e.NewValue));
        reset.Click += (_, _) => Layout(l => { l.Anchor = TaskbarAnchor.Right; l.Offset = 0; l.Width = 420; });

        _displayControls[id] = new DisplayControls(enabled, left, center, right, offset, offsetHint, width, widthHint, details);
        details.Visibility = layout?.Enabled == true ? Visibility.Visible : Visibility.Collapsed;
        return card;
    }

    private Grid Row(string label, string hint, out Border host) => Row(label, hint, out host, out _);

    private Grid Row(string label, string hint, out Border host, out TextBlock hintBlock)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("RowLabel") });
        hintBlock = new TextBlock { Text = hint, Style = (Style)FindResource("RowHint") };
        text.Children.Add(hintBlock);
        grid.Children.Add(text);
        host = new Border();
        Grid.SetColumn(host, 1);
        grid.Children.Add(host);
        return grid;
    }

    // ---------------- Other controls ----------------

    private void Wire()
    {
        DetectButton.Click += (_, _) =>
        {
            _displaySignature = string.Empty;
            ((App)Application.Current).RedetectDisplays();
            Load(SettingsStore.Current);
            DetectButton.Content = $"Found {((App)Application.Current).CurrentDisplays.Count} display(s) ✓";
        };
        FontBox.SelectionChanged += (_, _) =>
        {
            if (FontBox.SelectedItem is string font) Set(s => s.FontFamily = font);
        };
        SizeSlider.ValueChanged += (_, e) => Set(s => s.FontSize = e.NewValue);
        BoldBox.Click += (_, _) => Set(s => s.BoldLyrics = BoldBox.IsChecked == true);
        CoverBox.Click += (_, _) => Set(s => s.ShowAlbumArt = CoverBox.IsChecked == true);
        AnimateBox.Click += (_, _) => Set(s => s.AnimateLines = AnimateBox.IsChecked == true);
        DimBox.Click += (_, _) => Set(s => s.DimWhenPaused = DimBox.IsChecked == true);
        SecondOnBarBox.Click += (_, _) => Set(s => s.ShowSecondLineOnBar = SecondOnBarBox.IsChecked == true);
        ProgressBox.Click += (_, _) => Set(s => s.LineProgressStrip = ProgressBox.IsChecked == true);
        GesturesBox.Click += (_, _) => Set(s => s.BarGestures = GesturesBox.IsChecked == true);
        TopRadio.Checked += (_, _) => Set(s => s.PanelControls = PanelControls.Top);
        BottomRadio.Checked += (_, _) => Set(s => s.PanelControls = PanelControls.Bottom);
        TopOption.MouseLeftButtonUp += (_, _) => TopRadio.IsChecked = true;
        BottomOption.MouseLeftButtonUp += (_, _) => BottomRadio.IsChecked = true;
        SyncBox.Click += (_, _) => Set(s => s.ShowSyncControls = SyncBox.IsChecked == true);
        BarButtonsBox.Click += (_, _) => Set(s => s.BarButtons = BarButtonsBox.IsChecked == true);
        BarPrevBox.Click += (_, _) => Set(s => s.BarPrevButton = BarPrevBox.IsChecked == true);
        HoverOpenBox.Click += (_, _) => Set(s => s.OpenPanelOnHover = HoverOpenBox.IsChecked == true);
        TitleMatchBox.Click += (_, _) => Set(s => s.TitleMatchFallback = TitleMatchBox.IsChecked == true);
        RecognizeBox.Click += (_, _) => Set(s => s.RecognizeVocals = RecognizeBox.IsChecked == true);
        ModelButton.Click += async (_, _) => await DownloadModelAsync();
        RomanizeBox.Click += (_, _) => Set(s => s.Romanize = RomanizeBox.IsChecked == true);
        SecondLineBox.SelectionChanged += (_, _) => Set(s => s.SecondLine = SecondLineOptions[Math.Max(0, SecondLineBox.SelectedIndex)].Value);
        StartupBox.Click += (_, _) => Set(s => s.StartWithWindows = StartupBox.IsChecked == true);
        HotkeyBox.Click += (_, _) => Set(s => s.HotkeyEnabled = HotkeyBox.IsChecked == true);
        PausedBox.Click += (_, _) => Set(s => s.HideWhenPaused = PausedBox.IsChecked == true);
        FullscreenBox.Click += (_, _) => Set(s => s.HideInFullscreen = FullscreenBox.IsChecked == true);
        AutoUpdateBox.Click += (_, _) => Set(s => s.CheckForUpdates = AutoUpdateBox.IsChecked == true);
        PrivacyButton.Click += (_, _) => OpenUrl("https://github.com/Ranjit-choudhary/lyrics-on-bar/blob/main/PRIVACY.md");
        SiteButton.Click += (_, _) => OpenUrl("https://ranjit.cc");
        ProfileButton.Click += (_, _) => OpenUrl("https://github.com/Ranjit-choudhary");
        EmailButton.Click += (_, _) =>
        {
            try { Clipboard.SetText("ranjit.choudhary0123@gmail.com"); EmailButton.Content = "Email copied"; } catch { }
        };
        WireSpotify();
        if (SystemIntegration.IsPackaged)
        {
            // Store installs: the Store updates the app and the package gives it a Start-menu entry.
            UpdateButton.Visibility = Visibility.Collapsed;
            AutoUpdateBox.Visibility = Visibility.Collapsed;
            ShortcutButton.Visibility = Visibility.Collapsed;
            UpdateText.Text = "Updates arrive through Microsoft Store.";
        }

        ShortcutButton.Click += (_, _) =>
        {
            var ok = SystemIntegration.CreateDesktopShortcut();
            ShortcutButton.Content = ok ? "Shortcut created ✓" : "Couldn't create shortcut";
        };
        ClearCacheButton.Click += (_, _) =>
        {
            ((App)Application.Current).ClearLyricCache();
            ClearCacheButton.Content = "Cache cleared ✓";
        };
        UpdateButton.Click += async (_, _) =>
        {
            UpdateButton.IsEnabled = false;
            UpdateText.Text = "Checking…";
            var result = await ((App)Application.Current).CheckForUpdatesAsync(silent: false);
            UpdateButton.IsEnabled = true;
            if (result is null)
            {
                UpdateText.Text = "Couldn't reach GitHub. Try again later.";
            }
            else if (result.IsNewer)
            {
                UpdateText.Text = $"Version {result.Version} is available — opening the download page.";
                OpenUrl(result.PageUrl);
            }
            else
            {
                UpdateText.Text = "You have the latest version.";
            }
        };
        GitHubButton.Click += (_, _) => OpenUrl($"https://github.com/{UpdateChecker.Repository}");
    }

    private void UpdateRecognizeUi(Settings s)
    {
        var ready = SpeechModel.IsReady;
        RecognizeBox.IsChecked = s.RecognizeVocals && ready;
        RecognizeBox.IsEnabled = ready;
        ModelPanel.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        if (!_downloading)
        {
            RecognizeHint.Text = ready
                ? "Runs only while a song has no lyrics anywhere. Uses an on-device Whisper model; audio never leaves this PC. The words show a few seconds after they're sung and may be imperfect."
                : "Needs a one-time 57 MB download of an on-device speech model (Whisper base). Off until you turn it on.";
        }
    }

    private async Task DownloadModelAsync()
    {
        if (_downloading) return;
        _downloading = true;
        ModelButton.IsEnabled = false;
        ModelProgress.Visibility = Visibility.Visible;
        RecognizeHint.Text = "Downloading the speech model…";
        try
        {
            var progress = new Progress<double>(p => ModelProgress.Value = Math.Min(1, p));
            await Task.Run(() => VocalRecognizer.DownloadModelAsync(progress, CancellationToken.None));
            _downloading = false;
            Set(s => s.RecognizeVocals = true);
        }
        catch (Exception exception)
        {
            _downloading = false;
            RecognizeHint.Text = $"Download failed ({exception.Message}). Check your connection and try again.";
        }
        finally
        {
            ModelButton.IsEnabled = true;
            ModelProgress.Visibility = Visibility.Collapsed;
            UpdateRecognizeUi(SettingsStore.Current);
        }
    }

    // ---------- Pages ----------
    /// <summary>Shows one page of the left menu: General, Appearance, Lyrics, Advanced or About.</summary>
    public void ShowPage(string name)
    {
        foreach (var (page, tag) in new (FrameworkElement, string)[]
                 {
                     (PageGeneral, "General"), (PageAppearance, "Appearance"), (PageLyrics, "Lyrics"),
                     (PageAdvanced, "Advanced"), (PageAbout, "About")
                 })
        {
            page.Visibility = tag == name ? Visibility.Visible : Visibility.Collapsed;
        }

        foreach (ListBoxItem item in NavList.Items)
        {
            if ((string)item.Tag == name && !ReferenceEquals(NavList.SelectedItem, item)) NavList.SelectedItem = item;
        }

        PageScroller.ScrollToTop();
    }

    // ---------- Accent colour ----------
    private readonly Dictionary<string, Border> _swatches = new();

    /// <summary>One round swatch per colour; the chosen one gets a ring.</summary>
    private void BuildAccentSwatches()
    {
        var dark = !PlayerCard.IsAppsLight();
        foreach (var (code, name, darkColor, lightColor) in PlayerCard.AccentChoices)
        {
            var fill = code == "album"
                ? (Brush)new LinearGradientBrush(
                    [new GradientStop(Color.FromRgb(0xF4, 0x72, 0xB6), 0), new GradientStop(Color.FromRgb(0xFB, 0xBF, 0x24), 0.5), new GradientStop(Color.FromRgb(0x38, 0xBD, 0xF8), 1)],
                    new Point(0, 0), new Point(1, 1))
                : new SolidColorBrush(dark ? darkColor : lightColor);
            var dot = new System.Windows.Shapes.Ellipse { Width = 22, Height = 22, Fill = fill };
            var ring = new Border
            {
                Width = 32, Height = 32, CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(2),
                Margin = new Thickness(4, 0, 0, 0), Child = dot, Cursor = System.Windows.Input.Cursors.Hand,
                Background = Brushes.Transparent, ToolTip = name
            };
            System.Windows.Automation.AutomationProperties.SetName(ring, name);
            var picked = code;
            ring.MouseLeftButtonUp += (_, _) => Set(s => s.Accent = picked);
            _swatches[code] = ring;
            AccentPanel.Children.Add(ring);
        }
    }

    /// <summary>Checkboxes, sliders, radio buttons and the menu pill use the app's colour instead of Windows blue.</summary>
    private void ApplyAccentResources()
    {
        // Written app-wide: the Fluent theme looks its colours up from the application's resources.
        var res = Application.Current.Resources;
        var light = PlayerCard.IsAppsLight();
        // The cover-colour choice has no single colour; Settings shows violet for it.
        var choice = PlayerCard.AccentChoices.FirstOrDefault(c => c.Code == SettingsStore.Current.Accent);
        if (choice.Code is null or "album") choice = PlayerCard.AccentChoices[0];
        var main = light ? choice.Light : choice.Dark;
        Color Mix(Color c, Color with, double t) => Color.FromRgb(
            (byte)(c.R + (with.R - c.R) * t), (byte)(c.G + (with.G - c.G) * t), (byte)(c.B + (with.B - c.B) * t));
        var toward = light ? Colors.Black : Colors.White;
        void Put(string key, Color c, byte alpha = 0xFF)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            brush.Freeze();
            res[key] = brush;
        }

        Put("AccentFillColorDefaultBrush", main);
        Put("AccentFillColorSecondaryBrush", main, 0xE6);
        Put("AccentFillColorTertiaryBrush", main, 0xCC);
        Put("AccentFillColorSelectedTextBackgroundBrush", main);
        Put("AccentTextFillColorPrimaryBrush", Mix(main, toward, 0.25));
        Put("AccentTextFillColorSecondaryBrush", Mix(main, toward, 0.35));
        Put("AccentTextFillColorTertiaryBrush", main);
        Put("TextOnAccentFillColorPrimaryBrush", light ? Colors.White : Color.FromRgb(0x14, 0x10, 0x1E));
        Put("TextOnAccentFillColorSecondaryBrush", light ? Colors.White : Color.FromRgb(0x14, 0x10, 0x1E), 0xB3);
        Put("SystemFillColorAttentionBrush", main);
        // The theme's checkbox, radio and slider colours are copies made at start-up, so set them too.
        foreach (var key in new[] { "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked",
                     "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedStroke", "SliderThumbBackground" })
            Put(key, main);
        foreach (var key in new[] { "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundStrokeCheckedPointerOver",
                     "RadioButtonCheckOuterEllipseCheckedFillPointerOver", "RadioButtonOuterEllipseCheckedStrokePointerOver", "SliderThumbBackgroundPointerOver" })
            Put(key, main, 0xE6);
        foreach (var key in new[] { "CheckBoxCheckBackgroundFillCheckedPressed", "CheckBoxCheckBackgroundStrokeCheckedPressed",
                     "RadioButtonCheckOuterEllipseCheckedFillPressed", "RadioButtonCheckOuterEllipseCheckedStrokePressed" })
            Put(key, main, 0xCC);
        Put("CheckBoxCheckGlyphForeground", light ? Colors.White : Color.FromRgb(0x14, 0x10, 0x1E));
        Put("CheckBoxCheckGlyphForegroundPressed", light ? Colors.White : Color.FromRgb(0x14, 0x10, 0x1E), 0xB3);
        Put("RadioButtonCheckGlyphFill", light ? Colors.White : Color.FromRgb(0x14, 0x10, 0x1E));
        res["SystemAccentColor"] = main;
        res["SystemAccentColorLight1"] = Mix(main, Colors.White, 0.2);
        res["SystemAccentColorLight2"] = Mix(main, Colors.White, 0.4);
        res["SystemAccentColorLight3"] = Mix(main, Colors.White, 0.6);
        res["SystemAccentColorDark1"] = Mix(main, Colors.Black, 0.2);
        res["SystemAccentColorDark2"] = Mix(main, Colors.Black, 0.4);
        res["SystemAccentColorDark3"] = Mix(main, Colors.Black, 0.6);
    }

    private void ShowAccent(Settings s)
    {
        var ringBrush = TryFindResource("TextFillColorPrimaryBrush") as Brush ?? Brushes.White;
        foreach (var (code, ring) in _swatches) ring.BorderBrush = code == s.Accent ? ringBrush : Brushes.Transparent;
        var name = PlayerCard.AccentChoices.FirstOrDefault(c => c.Code == s.Accent).Name ?? "Violet";
        AccentHint.Text = s.Accent == "album" ? "Changes with every song, taken from its cover." : $"{name}: play button, progress and the current line.";
    }

    private void ShowScriptsSummary()
    {
        var picked = Settings.Scripts.Where(x => _scriptBoxes[x.Code].IsChecked == true).Select(x => x.Name.Split(' ')[0]).ToList();
        ScriptsBox.Text = picked.Count switch
        {
            0 => "None (all in English letters)",
            <= 2 => string.Join(", ", picked),
            _ => $"{picked[0]}, {picked[1]} +{picked.Count - 2} more"
        };
    }

    // ---------- Spotify account ----------
    private CancellationTokenSource? _spotifyCancel;

    private void WireSpotify()
    {
        RedirectRun.Text = SpotifyAccount.RedirectUri;
        SpotifyClientIdBox.Text = SettingsStore.Current.SpotifyClientId;
        SpotifyDashboardLink.Click += (_, _) => OpenUrl("https://developer.spotify.com/dashboard");
        CopyRedirectLink.Click += (_, _) => { try { Clipboard.SetText(SpotifyAccount.RedirectUri); } catch { } };
        SpotifyClientIdBox.LostFocus += (_, _) => SaveClientId();
        LikeBox.Click += (_, _) => Set(s => s.LikeButton = LikeBox.IsChecked == true);
        SpotifyButton.Click += async (_, _) =>
        {
            if (SpotifyAccount.IsConnected)
            {
                SpotifyAccount.Disconnect();
                ShowSpotify(null);
                return;
            }

            if (_spotifyCancel is not null)
            {
                _spotifyCancel.Cancel(); // second click while waiting: stop waiting
                return;
            }

            SaveClientId();
            _spotifyCancel = new CancellationTokenSource();
            SpotifyButton.Content = "Cancel";
            SpotifyStatus.Text = "Finish signing in to Spotify in your browser…";
            var error = await SpotifyAccount.ConnectAsync(SpotifyClientIdBox.Text, _spotifyCancel.Token);
            _spotifyCancel = null;
            ShowSpotify(error);
        };
        ShowSpotify(null);
    }

    private void SaveClientId()
    {
        var id = SpotifyClientIdBox.Text.Trim();
        if (id != SettingsStore.Current.SpotifyClientId) Set(s => s.SpotifyClientId = id);
    }

    private void ShowSpotify(string? error)
    {
        var connected = SpotifyAccount.IsConnected;
        SpotifyButton.Content = connected ? "Disconnect" : "Connect Spotify";
        SpotifySetup.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        SpotifyStatus.Text = error ?? (connected
            ? "Connected. Hover the bar while Spotify plays and click the heart to add or remove the song from Liked Songs."
            : "Not connected. The heart in the hover panel needs your Spotify account.");
    }

    /// <summary>
    /// Opens a web page in the browser. Only https addresses are opened: Windows would also "open" a file path or a
    /// program name passed here, so anything else (for example from a tampered update reply) is refused.
    /// </summary>
    internal static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
    }

    private void Set(Action<Settings> change)
    {
        if (_loading) return;
        _loading = true;
        try
        {
            SettingsStore.Update(change);
        }
        finally
        {
            _loading = false;
        }

        Load(SettingsStore.Current);
    }
}
