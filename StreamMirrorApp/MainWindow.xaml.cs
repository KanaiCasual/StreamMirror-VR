using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace StreamMirror;

public partial class MainWindow : Window
{
    private readonly string _configPath = ConfigFile.DefaultPath;
    private Dictionary<string, string> _values = Settings.Defaults();
    private readonly Dictionary<string, Action<string>> _controlSetters = [];
    private readonly Dictionary<string, ComboBox> _choiceCombos = []; // Choice rows whose items are switched on and off later.
    private bool _configLoaded; // The ring settings have been read: keys the app fills in by itself may be written.
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _loading;
    private readonly HashSet<string> _dirtyKeys = [];
    private FileSystemWatcher? _configWatcher;
    private DateTime _ownWriteUntil = DateTime.MinValue;
    private readonly DispatcherTimer _outsideChangeTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    // The window's place is saved this long after it last moved, changed size or was maximized: not only at closing, which
    // an app ended in Task Manager, a crash or a power cut never reaches.
    private readonly DispatcherTimer _placementSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly AppSettings _appSettings = AppSettings.Load();
    private ReleaseInfo? _availableUpdate;

    public MainWindow()
    {
        InitializeComponent();
        // Read before anything saves app.json: a 2.3 build has used this PC's settings already (it sets this once).
        var twoThreeRanBefore = _appSettings.PictureAidsCalm;
        var hadSettingsFile = File.Exists(_configPath);

        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };
        _previewTimer.Tick += (_, _) => { _previewTimer.Stop(); RenderPreview(); };
        _liveTimer.Tick += (_, _) => UpdateLive();
        _outsideChangeTimer.Tick += (_, _) => { _outsideChangeTimer.Stop(); ApplyOutsideChange(); };

        BuildNav();
        BuildSettingsUi();
        BuildAboutRows();
        BuildQuadViewsUi();
        BuildCropUi();
        BuildMirrorUi();
        BuildCoverUi();
        BuildDesktopRingUi();
        BuildQuickSwitches();
        BuildShell();
        BuildExplanations();
        BuildTourLayer();
        BuildUndo();
        LoadQuadViews();
        AboutText.Text =
            "StreamMirror VR mirrors your VR view for OBS and window capture, with a ring that shows where you look.\n\n" +
            "Its parts:\n" +
            "  - the mirror layer (OpenXR games) and the SteamVR helper (SteamVR games) make the picture: cropped, steadied, with the ring;\n" +
            "  - the OBS plugin \"StreamMirror VR\" and the mirror window show it;\n" +
            "  - the quad views layer, if you switch it on, renders sharp where you look and cheaper elsewhere;\n" +
            "  - this app holds the settings.\n\n" +
            "This project wrote the mirror, the helper, the OBS plugin and this app (MIT licence; the OBS plugin under the GPL-2, as OBS plugins are). " +
            "The quad views layer is built on Quad-Views-Foveated by Matthieu Bucchianeri (MIT) and changed by this project. The SteamVR helper uses Valve's OpenVR library. " +
            "Please do not ask those authors for support with this app.\n\n" +
            "The licence texts are in the install folder under Program Files.\n\n" +
            "Release builds are code-signed. Some games' anti-cheat software may still refuse OpenXR layers.\n\n" +
            "The Quad Views page edits the same settings as QuadViews Companion by TallyMouse and follows its slider logic, so you can use both on the same file. " +
            "TallyMouse did not make this app and does not endorse it.\n\n" +
            "This app edits the settings files below. It runs without administrator rights: " +
            "switch a layer on or off on the Layers page and Windows asks for permission, then Windows' own reg.exe changes that one value.\n\n" +
            "An installer (an update) starts at your click, and Windows asks there too.\n\n" +
            "Ring and mirror settings:\n  " + _configPath + "\n" +
            "Quad views settings:\n  " + QuadViewsFile.DefaultPath;

        InitializeUpdateUi();
        InitializeTrayUi();
        LoadConfig();
        KeepOldGazePort(hadSettingsFile, twoThreeRanBefore);
        RefreshStatus();
        StartWatchingConfigFile();
        Tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.OriginalSource, Tabs)) { UpdateLiveTimer(); UpdatePanels(); if (ReferenceEquals(Tabs.SelectedItem, CoverTab)) UpdateCoverDrawing(); } };
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(UpdatePanels); // after the layout pass that raised it
        Loaded += (_, _) => UpdatePanels();
        // The saved place in screen pixels, once the window has a handle and before it shows (or stays in the tray).
        SourceInitialized += (_, _) => RestoreWindowPlacement();
        // The window's own place while it is neither maximized nor minimized: what a maximized window comes back down to.
        _placementSaveTimer.Tick += (_, _) => { _placementSaveTimer.Stop(); SaveWindowPlacement(); };
        LocationChanged += (_, _) => PlacementChanged();
        SizeChanged += (_, _) => PlacementChanged();
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) _wasMaximized = WindowState == WindowState.Maximized;
            PlacementChanged();
        };
        Closing += (_, _) => { _placementSaveTimer.Stop(); SaveWindowPlacement(); AppLog.Write("Closing."); };
        Activated += (_, _) => UpdateLiveTimer();
        Deactivated += (_, _) => UpdateLiveTimer();
        UpdateLiveTimer();
    }

    /// <summary>The once-a-second gaze light only ticks while it can be seen: Status tab showing and the window active.</summary>
    private void UpdateLiveTimer()
    {
        var visible = (ReferenceEquals(Tabs.SelectedItem, StatusTab) || ReferenceEquals(Tabs.SelectedItem, GazeTab)) && IsActive;
        if (visible == _liveTimer.IsEnabled) return;
        if (visible) { UpdateLive(); _liveTimer.Start(); } else { _liveTimer.Stop(); }
    }

    // ------------------------------------------------------------------ the rail

    /// <summary>One line of the rail: a page - its name, the icon that stands for it (alone when the window is narrow), the
    /// page itself and a dot while it has something live to say - or the heading of a group of pages (no page; it cannot
    /// be chosen).</summary>
    public sealed class NavItem(string title, string icon, TabItem? tab, bool isHeading = false) : System.ComponentModel.INotifyPropertyChanged
    {
        public string Title { get; } = title;
        public string Icon { get; } = icon;
        public TabItem? Tab { get; } = tab;
        public bool IsHeading { get; } = isHeading;

        private Brush? _dot;
        public Brush? Dot
        {
            get => _dot;
            set { _dot = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Dot))); }
        }

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    // Glyphs of Segoe Fluent Icons that Segoe MDL2 Assets (Windows 10) has too.
    private static readonly Dictionary<string, string> PageIcons = new()
    {
        ["Status"] = "\uE9D9", ["Mirror"] = "\uE7A8", ["Gaze"] = "\uE890", ["Ring"] = "\uEA3A", ["Desktop ring"] = "\uE7F8",
        ["Desktop cover"] = "\uE7F4", ["Quad Views"] = "\uE8A9", ["Layers"] = "\uE81E", ["About"] = "\uE946",
    };

    private NavItem? _statusNav; // The Status page's line: it carries the dot that says a game is being mirrored.
    private Brush? _liveDot;

    private bool _navQuadViews = true;

    /// <summary>The rail lists the pages; it and the page control select together.</summary>
    private void BuildNav()
    {
        FillNav();
        Nav.SelectionChanged += (_, _) => { if (Nav.SelectedItem is NavItem { Tab: { } tab } && !ReferenceEquals(Tabs.SelectedItem, tab)) Tabs.SelectedItem = tab; };
        Tabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, Tabs)) return;
            Nav.SelectedItem = Nav.Items.Cast<NavItem>().FirstOrDefault(i => ReferenceEquals(i.Tab, Tabs.SelectedItem));
        };
        RailVersion.Text = UpdateChecker.CurrentVersionText;
        Title = $"StreamMirror VR {UpdateChecker.CurrentVersionText}"; // The version in the title bar too (it is what people quote).
    }

    /// <summary>The Quad Views page is only listed while Quad-Views-Foveated is installed: there is nothing to set otherwise.</summary>
    private void ShowQuadViewsPage(bool show)
    {
        if (show == _navQuadViews) return;
        _navQuadViews = show;
        FillNav();
    }

    private void FillNav()
    {
        // The pages in their order, with a heading where a group begins: what goes to the stream comes first (Status,
        // Mirror, Desktop cover); the ring's pages stand together; then what belongs to the headset; About last.
        TabItem[] order = [StatusTab, CropTab, CoverTab, GazeTab, LookTab, DesktopRingTab, QuadViewsTab, LayersTab, AboutTab];
        var items = new List<NavItem>();
        foreach (var tab in order.Concat(Tabs.Items.Cast<TabItem>().Except(order)).Where(t => _navQuadViews || !ReferenceEquals(t, QuadViewsTab)))
        {
            if (ReferenceEquals(tab, GazeTab)) items.Add(new NavItem("Gaze ring", "", null, isHeading: true));
            if (ReferenceEquals(tab, QuadViewsTab) || (ReferenceEquals(tab, LayersTab) && !_navQuadViews)) items.Add(new NavItem("Headset", "", null, isHeading: true));
            if (ReferenceEquals(tab, AboutTab)) items.Add(new NavItem("", "", null, isHeading: true));
            items.Add(new NavItem((string)tab.Header, PageIcons.GetValueOrDefault((string)tab.Header) ?? "\uE713", tab));
        }
        _statusNav = items.FirstOrDefault(i => ReferenceEquals(i.Tab, Tabs.Items[0]));
        if (_statusNav != null) _statusNav.Dot = _liveDot;
        MenuDot.Fill = _liveDot;
        Nav.ItemsSource = items;
        if (!items.Any(i => i.Tab != null && ReferenceEquals(i.Tab, Tabs.SelectedItem))) Tabs.SelectedIndex = 0;
        Nav.SelectedItem = items.FirstOrDefault(i => ReferenceEquals(i.Tab, Tabs.SelectedItem));
    }

    // ------------------------------------------------------------------ settings UI

    /// <summary>The Gaze page's cards, one topic each; a key of its group not named here goes in the last card.</summary>
    private static readonly (string Title, string[] Keys)[] PlacementCards =
    [
        ("Where the ring lands", ["projection", "focus_distance", "offset_x", "offset_y"]),
        ("Headset gaze circle", ["headset_gaze_circle", "headset_gaze_circle_strength", "headset_gaze_circle_size", "headset_gaze_circle_focus"]),
        ("Calibration", ["headset_marker", "use_raw_gaze"]),
    ];

    /// <summary>The Ring page's first card: what most people set (a preset does the rest).</summary>
    private static readonly string[] RingBasics = ["enabled", "style", "color", "radius"];

    /// <summary>
    /// The rest of the ring, in sections that fold away: each a few topics with a small heading. A key of a section's
    /// group that is named nowhere goes at the end of the last section of that group.
    /// </summary>
    private static readonly (string Key, string Header, string Group, (string Title, string[] Keys)[] Topics)[] RingSections =
    [
        ("ring-look", "More of the look: line, glow and blending", Settings.GroupLook,
        [
            ("Line", ["thickness", "feather"]),
            ("Glow and blending", ["glow", "glow_strength", "opacity", "blend", "solidity", "fill_opacity", "shadow_opacity"]),
        ]),
        ("ring-tail", "Tail: the trace behind the ring", Settings.GroupTail,
        [
            ("Tail", ["tail_opacity", "trail_ms", "blob_trail_ms", "tail_space", "tail_max"]),
            ("Heatmap style", ["heat_ms", "heat_cool_ms"]),
        ]),
        ("ring-motion", "Motion: smoothing, dwell and blinks", Settings.GroupMotion,
        [
            ("Smoothing", ["filter", "filter_min_cutoff", "filter_beta", "smoothing_ms"]),
            ("Dwell", ["dwell_ms", "dwell_shrink"]),
            ("Blinks and tracking loss", ["hold_ms", "fade_ms", "timeout_ms"]),
        ]),
    ];

    private readonly Dictionary<string, FrameworkElement> _rowsByKey = [];

    /// <summary>"Ignore Quad-Views-Foveated's focus offsets" only means something with the Legacy placement method: it is shown with it alone.</summary>
    private void UpdateDependentRows()
    {
        if (_rowsByKey.TryGetValue("use_raw_gaze", out var row)) row.Visibility = (_values.GetValueOrDefault("projection") ?? "layer") == "producer" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BuildSettingsUi()
    {
        var placed = new HashSet<string>();
        void AddRows(Panel body, string group, IEnumerable<string> keys)
        {
            foreach (var key in keys)
            {
                var def = Settings.All.FirstOrDefault(d => d.Key == key && d.Group == group);
                if (def == null) continue;
                var row = BuildRow(def);
                _rowsByKey[key] = row;
                body.Children.Add(row);
                placed.Add(key);
            }
        }
        IEnumerable<string> NotPlaced(string group) => Settings.All.Where(d => d.Group == group && !placed.Contains(d.Key)).Select(d => d.Key).ToList();

        // ---- the Gaze page: cards, one topic each
        for (var i = 0; i < PlacementCards.Length; i++)
        {
            var body = new StackPanel();
            AddRows(body, Settings.GroupPlacement, PlacementCards[i].Keys);
            if (i == PlacementCards.Length - 1) AddRows(body, Settings.GroupPlacement, NotPlaced(Settings.GroupPlacement));
            PanelPlacement.Children.Add(NewCard(PlacementCards[i].Title, body, i == 0 ? 0 : 10));
        }

        // ---- the Ring page: the presets, one card with what most people set, and the rest in sections that fold away
        LookHeaderBar.Children.Add(BuildPresets());
        var basics = new StackPanel();
        AddRows(basics, Settings.GroupLook, RingBasics);
        PanelLook.Children.Add(NewCard("Ring", basics, 0));
        for (var i = 0; i < RingSections.Length; i++)
        {
            var (key, header, group, topics) = RingSections[i];
            var body = new StackPanel();
            foreach (var (topic, keys) in topics)
            {
                body.Children.Add(new TextBlock { Text = topic, Style = (Style)FindResource("SubTitle"), Margin = new Thickness(0, body.Children.Count == 0 ? 0 : 12, 0, 4) });
                AddRows(body, group, keys);
            }
            if (i == RingSections.Length - 1 || RingSections[i + 1].Group != group) AddRows(body, group, NotPlaced(group));
            PanelLook.Children.Add(NewSection(key, header, body));
        }
    }

    /// <summary>A section that folds away under its heading; the app remembers the ones left open.</summary>
    private Expander NewSection(string key, string header, UIElement content)
    {
        var section = new Expander { Header = header, Content = content, Margin = new Thickness(0, 10, 0, 0), IsExpanded = _appSettings.OpenSections.Contains(key) || Environment.GetEnvironmentVariable("STREAMMIRROR_SCREENSHOT_EXPANDED") == "1" };
        void Remember(bool open, RoutedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, section) || App.Headless) return; // not a fold inside it
            _appSettings.OpenSections.Remove(key);
            if (open) _appSettings.OpenSections.Add(key);
            _appSettings.Save();
        }
        section.Expanded += (_, e) => Remember(true, e);
        section.Collapsed += (_, e) => Remember(false, e);
        return section;
    }

    /// <summary>
    /// Cards that stand side by side while there is room and one under another when there is not. Side by side they share
    /// a height; stacked, each keeps its own (a grid of uniform cells would stretch the short ones to the tallest).
    /// </summary>
    private static void LayOutCards(Grid grid, bool sideBySide)
    {
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (var i = 0; i < grid.Children.Count; i++)
        {
            if (sideBySide) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            else grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(grid.Children[i], sideBySide ? i : 0);
            Grid.SetRow(grid.Children[i], sideBySide ? 0 : i);
        }
    }

    /// <summary>A card with its small-capitals title over the content.</summary>
    private Border NewCard(string title, UIElement content, double marginTop = 10)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("CardTitle") });
        stack.Children.Add(content);
        return new Border { Style = (Style)FindResource("Card"), Child = stack, Margin = new Thickness(0, marginTop, 0, 0) };
    }

    // ---- compact rows: label | editor | value | (i). The explanation lives in the tooltip, so a tab fits without scrolling.

    private const double RowLabelWidth = 172, RowValueWidth = 104;

    /// <summary>A tooltip that reads in blocks: the texts put a blank line between paragraphs, and **marked** words (an
    /// option's name at the start of its paragraph) are bold.</summary>
    private static ToolTip WrappedToolTip(string text)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 400 };
        var parts = text.Split("**");
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length > 0) block.Inlines.Add(new System.Windows.Documents.Run(parts[i]) { FontWeight = i % 2 == 1 ? FontWeights.SemiBold : FontWeights.Normal });
        }
        return new ToolTip { Content = block };
    }

    /// <summary>The plain text without the bold marks, for screen readers and the settings file's comments.</summary>
    internal static string PlainText(string text) => text.Replace("**", "");

    // Tooltips given as plain text (most of them in the XAML) open as blocks too.
    static MainWindow() => EventManager.RegisterClassHandler(typeof(FrameworkElement), ToolTipOpeningEvent, new ToolTipEventHandler((sender, _) =>
    {
        if (sender is FrameworkElement { ToolTip: string text } element && !System.Windows.Data.BindingOperations.IsDataBound(element, ToolTipProperty))
            element.ToolTip = WrappedToolTip(text);
    }));

    private static void ShowToolTipsPatiently(DependencyObject element)
    {
        ToolTipService.SetInitialShowDelay(element, 250);
        ToolTipService.SetShowDuration(element, 60000);
    }

    /// <summary>One settings row. The editor goes in column 1 (or 1-2 when there is no value text); column 3 is the info mark.</summary>
    private Grid NewRow(string description)
    {
        var row = new Grid { MinHeight = 30, Margin = new Thickness(0, 1, 0, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(RowLabelWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(RowValueWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });

        var info = new TextBlock
        {
            Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14,
            Foreground = (Brush)FindResource("Muted"), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Help,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, ToolTip = WrappedToolTip(description),
        };
        ShowToolTipsPatiently(info);
        Grid.SetColumn(info, 3);
        row.Children.Add(info);
        return row;
    }

    private TextBlock AddRowLabel(Grid row, string label, string description)
    {
        var text = new TextBlock
        {
            Text = label, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0), ToolTip = WrappedToolTip("**" + label + "**\n\n" + description),
        };
        ShowToolTipsPatiently(text);
        row.Children.Add(text);
        return text;
    }

    /// <summary>The value next to a slider. With <paramref name="typed"/>, a click on it turns it into a box to type the
    /// number in: Enter (or leaving the box) takes it, Esc leaves the value as it was.</summary>
    private TextBlock AddRowValue(Grid row, Action<string>? typed = null)
    {
        var value = new TextBlock
        {
            Foreground = (Brush)FindResource("Muted"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(value, 2);
        row.Children.Add(value);
        if (typed == null) return value;

        value.Background = Brushes.Transparent;
        value.Cursor = System.Windows.Input.Cursors.IBeam;
        value.ToolTip = "Click to type a value";
        var box = new TextBox
        {
            Visibility = Visibility.Collapsed, MinWidth = 0, MinHeight = 0, Padding = new Thickness(4, 1, 4, 1), FontSize = 12, Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right,
        };
        Grid.SetColumn(box, 2);
        row.Children.Add(box);
        void Close(bool take)
        {
            if (box.Visibility != Visibility.Visible) return;
            box.Visibility = Visibility.Collapsed;
            value.Visibility = Visibility.Visible;
            if (take) typed(box.Text);
        }
        value.MouseLeftButtonUp += (_, _) =>
        {
            // The number alone goes into the box; its unit stays in mind.
            box.Text = new string(value.Text.TakeWhile(ch => char.IsDigit(ch) || ch is '.' or '-').ToArray());
            value.Visibility = Visibility.Hidden;
            box.Visibility = Visibility.Visible;
            box.Focus();
            box.SelectAll();
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key is not (System.Windows.Input.Key.Enter or System.Windows.Input.Key.Escape)) return;
            Close(take: e.Key == System.Windows.Input.Key.Enter);
            e.Handled = true;
        };
        box.LostKeyboardFocus += (_, _) => Close(take: true);
        return value;
    }

    /// <summary>
    /// What a setting's own control says about itself: its name and explanation for a screen reader, and the explanation
    /// as its tooltip - which the keyboard reaches too (a tooltip shows when its control takes the focus), while the (i)
    /// at the end of the row is for the mouse. It opens under the control and after a moment, out of the way of a drag.
    /// </summary>
    private static void Describe(FrameworkElement editor, string name, string explanation)
    {
        System.Windows.Automation.AutomationProperties.SetName(editor, name);
        System.Windows.Automation.AutomationProperties.SetHelpText(editor, PlainText(explanation));
        editor.ToolTip = WrappedToolTip(explanation);
        ToolTipService.SetInitialShowDelay(editor, 900);
        ToolTipService.SetShowDuration(editor, 60000);
        ToolTipService.SetPlacement(editor, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    private static void AddRowEditor(Grid row, FrameworkElement editor, int column = 1, int span = 1)
    {
        editor.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(editor, column);
        Grid.SetColumnSpan(editor, span);
        row.Children.Add(editor);
    }

    private FrameworkElement BuildRow(SettingDef def)
    {
        var row = NewRow(def.Description);
        switch (def.Kind)
        {
            case SettingKind.Toggle:
            {
                var box = new CheckBox { Content = def.Label, FontWeight = FontWeights.SemiBold, ToolTip = WrappedToolTip(def.Description) };
                ShowToolTipsPatiently(box);
                _toggleBoxes[def.Key] = box;
                box.Checked += (_, _) => OnValueChanged(def.Key, "1");
                box.Unchecked += (_, _) => OnValueChanged(def.Key, "0");
                _controlSetters[def.Key] = v => box.IsChecked = v != "0";
                AddRowEditor(row, box, column: 0, span: 3);
                return row;
            }
            case SettingKind.Choice:
            {
                AddRowLabel(row, def.Label, def.Description);
                var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
                Describe(combo, def.Label, def.Description);
                _choiceCombos[def.Key] = combo;
                foreach (var choice in def.Choices) combo.Items.Add(new ComboBoxItem { Content = choice.Label, Tag = choice.Value });
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedItem is ComboBoxItem { Tag: string value }) OnValueChanged(def.Key, value);
                };
                _controlSetters[def.Key] = v =>
                    combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == v) ?? combo.Items[0];
                AddRowEditor(row, combo, column: 1, span: 2);
                return row;
            }
            case SettingKind.Slider:
            {
                AddRowLabel(row, def.Label, def.Description);
                var slider = new Slider
                {
                    Minimum = def.Min, Maximum = def.Max, SmallChange = def.Step, LargeChange = def.Step * 10,
                    TickFrequency = def.Step, IsSnapToTickEnabled = true,
                };
                // A setting that runs the other way sits mirrored on its slider (the same sum both ways), so that the
                // slider fills from the left like every other one while the number shown is the real value.
                double Mirrored(double value) => def.Reversed ? def.Min + def.Max - value : value;
                var standard = Math.Clamp(Settings.ParseDouble(def.Default, def.Min), def.Min, def.Max);
                var valueText = AddRowValue(row, text => { if (def.Parse(text) is { } number) slider.Value = Mirrored(number); });
                slider.MouseDoubleClick += (_, _) => slider.Value = Mirrored(standard);
                Describe(slider, def.Label, def.Description + $"\n\nDouble-click the slider for the default ({def.Format(standard)}). Click the value to type one.");
                slider.ValueChanged += (_, e) =>
                {
                    var value = Mirrored(e.NewValue);
                    valueText.Text = def.Format(value);
                    OnValueChanged(def.Key, def.Serialize(value));
                };
                _controlSetters[def.Key] = v =>
                {
                    slider.Value = Mirrored(Math.Clamp(Settings.ParseDouble(v, standard), def.Min, def.Max));
                    valueText.Text = def.Format(Mirrored(slider.Value));
                };
                AddRowEditor(row, slider);
                return row;
            }
            default:
                return BuildColorEditor(def, row);
        }
    }

    /// <summary>Quick picks in the row itself; the full picker is folded away underneath until it is wanted.</summary>
    private FrameworkElement BuildColorEditor(SettingDef def, Grid row)
    {
        AddRowLabel(row, def.Label, def.Description);
        var picker = new ColorPicker { Margin = new Thickness(0, 6, 0, 0) };
        // The colour in use, as a swatch: a click opens the picker for any colour.
        var current = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderBrush = (Brush)FindResource("Text"), BorderThickness = new Thickness(2) };
        var currentButton = new Button
        {
            Style = (Style)FindResource("FlatButton"), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Content = current,
        };
        System.Windows.Automation.AutomationProperties.SetName(currentButton, $"{def.Label}: the colour in use; opens the picker");
        Grid.SetColumn(currentButton, 2);
        row.Children.Add(currentButton);
        var expander = new Expander { Header = "Any colour", Content = picker, Margin = new Thickness(RowLabelWidth, 0, 0, 4) };
        currentButton.Click += (_, _) => expander.IsExpanded = !expander.IsExpanded;
        void ShowCurrent(byte r, byte g, byte b)
        {
            current.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
            currentButton.ToolTip = $"The colour in use (red {r}, green {g}, blue {b}). Click for any colour.";
        }

        void Publish(byte r, byte g, byte b)
        {
            ShowCurrent(r, g, b);
            OnValueChanged(def.Key, $"{r},{g},{b}");
        }
        picker.ColorChanged += Publish;

        var swatches = new WrapPanel();
        var presets = new (string Name, string Value)[]
        {
            ("Sky blue", "40,170,245"), ("Cyan", "0,210,255"), ("White", "255,255,255"), ("Green", "80,255,120"),
            ("Yellow", "255,235,0"), ("Orange", "255,140,0"), ("Red", "255,70,60"), ("Magenta", "235,80,255"),
        };
        foreach (var (name, value) in presets)
        {
            var (r, g, b) = Settings.ParseColor(value);
            var swatch = new Button
            {
                Style = (Style)FindResource("FlatButton"), Padding = new Thickness(2), Margin = new Thickness(-2, 0, 4, 0), ToolTip = name,
                Content = new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(Color.FromRgb(r, g, b)),
                    BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1),
                },
            };
            System.Windows.Automation.AutomationProperties.SetName(swatch, $"{def.Label}: {name}");
            swatch.Click += (_, _) => { picker.SetColor(r, g, b); Publish(r, g, b); };
            swatches.Children.Add(swatch);
        }
        AddRowEditor(row, swatches);

        _controlSetters[def.Key] = value =>
        {
            var (r, g, b) = Settings.ParseColor(value);
            picker.SetColor(r, g, b);
            ShowCurrent(r, g, b);
        };
        var panel = new StackPanel();
        panel.Children.Add(row);
        panel.Children.Add(expander);
        return panel;
    }

    private Panel? _ringPresetBar;
    /// <summary>Called on every change to the ring's values: the bar says whether the picked preset was edited since it was saved.</summary>
    private Action? _ringPresetsChanged;

    private Panel BuildRingPresetBar(out Action changed) => (Panel)BuildPresetBar("ring", _appSettings.RingPresets, "look", CaptureRingSlot,
        values => ApplyValues(values.Where(kv => Settings.All.Any(d => d.Key == kv.Key && IsRingSlotKey(d))).ToDictionary(kv => kv.Key, kv => kv.Value)),
        DescribeRingSlot, out changed);

    private FrameworkElement BuildPresets()
    {
        var bar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(new TextBlock { Text = "Presets", Style = (Style)FindResource("Hint"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        foreach (var preset in Settings.Presets)
        {
            var button = new Button { Content = preset.Name, ToolTip = WrappedToolTip(preset.Description + "\n\nPresets leave motion and placement alone."), Margin = new Thickness(0, 2, 6, 2) };
            button.Click += (_, _) => ApplyValues(preset.Values);
            bar.Children.Add(button);
        }
        var mine = _ringPresetBar = BuildRingPresetBar(out _ringPresetsChanged);
        mine.Margin = new Thickness(10, 0, 0, 0);
        bar.Children.Add(mine);

        var reset = new Button { Content = "Reset all", ToolTip = "Resets the ring's settings to their defaults", Margin = new Thickness(10, 2, 0, 2) };
        reset.Click += OnResetAll;
        bar.Children.Add(reset);
        return bar;
    }

    // ---- the user's own presets, by name (kept in the app's own app.json, not in any settings file a layer reads)

    /// <summary>
    /// "My presets [list] Save, Save as..., [...]", worked like the Mirror page's profiles. Picking a preset applies it. Changes
    /// after that apply at once too, but a preset only keeps them when Save is pressed: nothing saves into a preset by itself.
    /// While the values differ from the picked preset, Save lights up and a line says so. The pick is remembered under page.
    /// Save as... names the current values (a name in use takes them); the menu renames or deletes. changed: call it whenever
    /// the values change.
    /// </summary>
    private FrameworkElement BuildPresetBar(string page, List<SavedPreset> presets, string what, Func<Dictionary<string, string>> capture,
        Action<Dictionary<string, string>> apply, Func<Dictionary<string, string>, string> describe, out Action changed)
    {
        var picker = new ComboBox { MinWidth = 150, Margin = new Thickness(0, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center, DisplayMemberPath = nameof(SavedPreset.Name) };
        var save = new Button { Content = "Save", Margin = new Thickness(0, 2, 6, 2), ToolTip = WrappedToolTip($"Keeps the current {what} in this preset.\n\nChanges apply at once, but the preset keeps them only when you press Save. Save lights up when there is something to keep.") };
        var reload = new Button { Content = "Reload", Margin = new Thickness(0, 2, 6, 2), ToolTip = WrappedToolTip($"Back to this preset as saved: drops the changes made since.\n\nLights up when the {what} differ from the preset.") };
        var saveAs = new Button { Content = "Save as...", Margin = new Thickness(0, 2, 6, 2), ToolTip = $"Keeps the current {what} as a new preset" };
        var nameBox = new TextBox { Width = 140, MinWidth = 0, MaxLength = 80, Margin = new Thickness(0, 2, 4, 2), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Name of the preset. Enter saves, Esc cancels." };
        var ok = new Button { Content = "OK", Margin = new Thickness(0, 2, 0, 2) };
        var namePanel = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 6, 0), Children = { nameBox, ok } };
        var rename = new MenuItem { Header = "Rename..." };
        var delete = new MenuItem { Header = "Delete..." };
        var more = new Button
        {
            Margin = new Thickness(0, 2, 0, 2), Padding = new Thickness(8, 5, 8, 5), ToolTip = "Rename or delete this preset",
            Content = new TextBlock { Style = (Style)FindResource("Icon"), Text = "\uE712", FontSize = 12 },
            ContextMenu = new ContextMenu { Items = { rename, delete } },
        };
        System.Windows.Automation.AutomationProperties.SetName(more, "More preset actions: rename, delete");
        var note = new TextBlock { Foreground = (Brush)FindResource("Warn"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
        var bar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(new TextBlock { Text = "My presets", Style = (Style)FindResource("Hint"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        foreach (var element in new UIElement[] { picker, save, reload, saveAs, namePanel, more, note }) bar.Children.Add(element);
        // Each preset in the open list shows its settings on hover, as the picked one does on the closed box.
        var itemStyle = new Style(typeof(ComboBoxItem), (Style)FindResource(typeof(ComboBoxItem)));
        itemStyle.Setters.Add(new EventSetter(LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is ComboBoxItem { DataContext: SavedPreset preset } item)
                item.ToolTip = WrappedToolTip($"{preset.Name}, saved {preset.SavedAt:g}\n\n{describe(preset.Values)}");
        })));
        picker.ItemContainerStyle = itemStyle;
        ToolTipService.SetShowOnDisabled(picker, true);
        ToolTipService.SetShowOnDisabled(save, true);
        ToolTipService.SetShowOnDisabled(reload, true);
        ShowToolTipsPatiently(picker);

        var listing = false;
        var renaming = false;
        SavedPreset? Chosen() => picker.SelectedItem as SavedPreset;

        // Values the app stored back may be written a little differently (0.050 for 0.05): numbers compare as numbers.
        static bool Same(string a, string b) =>
            string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ||
            (double.TryParse(a, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) &&
             double.TryParse(b, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y) &&
             Math.Abs(x - y) <= 1e-9 * Math.Max(1, Math.Abs(x)));

        // Settings added after a preset was saved are not in it: they do not count as an edit.
        bool Edited(SavedPreset preset)
        {
            var now = capture();
            return preset.Values.Any(kv => now.TryGetValue(kv.Key, out var value) && !Same(value, kv.Value));
        }

        void Remember(SavedPreset? preset)
        {
            if (preset == null) _appSettings.PickedPresets.Remove(page);
            else _appSettings.PickedPresets[page] = preset.Name;
            _appSettings.Save();
        }

        void ShowState()
        {
            var chosen = Chosen();
            var edited = chosen != null && Edited(chosen);
            picker.IsEnabled = presets.Count > 0;
            more.IsEnabled = chosen != null;
            save.IsEnabled = reload.IsEnabled = edited;
            // Accent while something waits to be saved; otherwise the theme's own button look (a null Style would drop the theme).
            save.Style = (Style)FindResource(edited ? "AccentButtonStyle" : typeof(Button));
            // Short, so it fits a line of its own in the bar (a text in a wrapping row cannot wrap); the tooltip says the rest.
            Tell(edited ? $"Edited: Save to keep it in \"{chosen!.Name}\", Save as..., or Reload to go back" : "");
            note.ToolTip = edited ? WrappedToolTip($"You changed the {what} since you saved \"{chosen!.Name}\". The changes apply already, and the app keeps them through a restart.\n\nThe preset itself keeps its saved values until you press Save. Save as... keeps the changes in a new preset instead, and Reload goes back to the preset as saved.") : null;
            picker.ToolTip = WrappedToolTip(chosen != null
                ? $"{chosen.Name}, saved {chosen.SavedAt:g}\n\n{describe(chosen.Values)}\n\nPicking a preset sets the {what}. Changes after that apply at once, and the preset keeps them only when you press Save."
                : presets.Count == 0 ? $"No presets of your own yet. Set the {what}, then Save as... keeps them under a name."
                : $"Pick one of your presets to set the {what}.");
        }

        void Tell(string text)
        {
            note.Text = text;
            note.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void List(SavedPreset? select)
        {
            namePanel.Visibility = Visibility.Collapsed;
            Tell("");
            listing = true;
            // Off first: the box draws its name once per pick, so picking the same preset again after a rename redraws it.
            picker.SelectedItem = null;
            picker.ItemsSource = presets.ToList();
            picker.SelectedItem = select;
            listing = false;
            ShowState();
        }

        void Store(SavedPreset select)
        {
            Remember(select);
            List(select);
        }

        void AskName(bool forRename, string suggested)
        {
            renaming = forRename;
            nameBox.Text = suggested;
            namePanel.Visibility = Visibility.Visible;
            nameBox.Focus();
            nameBox.SelectAll();
        }

        void Confirm()
        {
            var name = nameBox.Text.Trim();
            if (name.Length == 0) return;
            var named = presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (renaming)
            {
                if (Chosen() is not { } chosen) return;
                if (named != null && !ReferenceEquals(named, chosen))
                {
                    Tell($"A preset called \"{named.Name}\" exists already: choose another name.");
                    return;
                }
                chosen.Name = name;
                Store(chosen);
                return;
            }
            if (named == null) presets.Add(named = new SavedPreset { Name = name });
            named.SavedAt = DateTime.Now;
            named.Values = capture();
            Store(named);
        }

        picker.SelectionChanged += (_, _) =>
        {
            if (listing) return;
            if (Chosen() is { } chosen) apply(new Dictionary<string, string>(chosen.Values));
            Remember(Chosen());
            ShowState();
        };
        save.Click += (_, _) =>
        {
            if (Chosen() is not { } chosen) return;
            chosen.SavedAt = DateTime.Now;
            chosen.Values = capture();
            Store(chosen);
        };
        reload.Click += (_, _) =>
        {
            if (Chosen() is not { } chosen) return;
            apply(new Dictionary<string, string>(chosen.Values));
            ShowState();
        };
        saveAs.Click += (_, _) => AskName(false, "");
        rename.Click += (_, _) => { if (Chosen() is { } chosen) AskName(true, chosen.Name); };
        delete.Click += (_, _) =>
        {
            if (Chosen() is not { } chosen) return;
            if (!App.Headless && MessageBox.Show(this, $"Delete your preset \"{chosen.Name}\"? This cannot be undone.", "Delete preset",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            presets.Remove(chosen);
            Remember(null);
            List(null);
        };
        more.Click += (_, _) =>
        {
            more.ContextMenu.PlacementTarget = more;
            more.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            more.ContextMenu.IsOpen = true;
        };
        ok.Click += (_, _) => Confirm();
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) Confirm();
            if (e.Key == System.Windows.Input.Key.Escape) { namePanel.Visibility = Visibility.Collapsed; ShowState(); }
        };
        List(presets.FirstOrDefault(p => p.Name == _appSettings.PickedPresets.GetValueOrDefault(page)));
        changed = ShowState;
        return bar;
    }

    /// <summary>
    /// Development aid for --screenshots: saves, picks, edits, renames and deletes presets through a bar's own controls.
    /// builtIn applies a built-in preset (0 or 1), so there are two different sets of values to save.
    /// </summary>
    private string ExercisePresetBar(string page, Panel bar, Func<Panel> buildAgain, List<SavedPreset> presets, Action<int> builtIn,
        Func<Dictionary<string, string>> capture, Action<string> snapshot)
    {
        var report = new System.Text.StringBuilder();
        var picker = bar.Children.OfType<ComboBox>().Single();
        var namePanel = bar.Children.OfType<StackPanel>().Single();
        var nameBox = namePanel.Children.OfType<TextBox>().Single();
        var menu = bar.Children.OfType<Button>().Last().ContextMenu.Items.OfType<MenuItem>().ToList();
        Button Named(Panel panel, string content) => panel.Children.OfType<Button>().Single(b => Equals(b.Content, content));
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        void Menu(string header) => menu.Single(m => Equals(m.Header, header)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        string Names() => string.Join(", ", picker.Items.OfType<SavedPreset>().Select(p => p.Name));
        var note = bar.Children.OfType<TextBlock>().Last();
        // What the closed list draws: the text in its box (the preset object behind it can be right while this is not).
        string BoxText()
        {
            picker.UpdateLayout();
            var texts = new List<string>();
            void Walk(DependencyObject element)
            {
                if (element is TextBlock { Text.Length: > 0 } text) texts.Add(text.Text);
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++) Walk(VisualTreeHelper.GetChild(element, i));
            }
            Walk(picker);
            return texts.FirstOrDefault() ?? "";
        }
        bool ShowsEdited(Panel panel) => panel.Children.OfType<Button>().Single(b => Equals(b.Content, "Save")).IsEnabled &&
                                         panel.Children.OfType<TextBlock>().Last().Visibility == Visibility.Visible;
        void Check(bool ok, string what) => report.AppendLine($"{(ok ? "ok  " : "FAIL")} {what}");
        void SaveAs(int preset, string name)
        {
            builtIn(preset);
            Click(Named(bar, "Save as..."));
            nameBox.Text = name;
            Click(Named(namePanel, "OK"));
        }

        bar.BringIntoView();
        report.AppendLine($"from the file: {(picker.Items.Count == 0 ? "none" : Names())}");
        snapshot("start");
        presets.Clear();
        SaveAs(0, "First");
        var first = capture();
        SaveAs(1, "Second");
        snapshot("saved");
        Check(Names() == "First, Second" && (picker.SelectedItem as SavedPreset)?.Name == "Second", $"two saved, the second picked: {Names()}");
        Check(!first.SequenceEqual(capture()), "the two built-in presets differ");
        picker.SelectedIndex = 0;
        Check(first.SequenceEqual(capture()), "picking First brings its values back");
        Check(!ShowsEdited(bar) && _appSettings.PickedPresets.GetValueOrDefault(page) == "First", "picked and not edited: Save is off, the pick is remembered");
        builtIn(1);
        Check(presets[0].Values.SequenceEqual(first) && !first.SequenceEqual(capture()), "an edit applies, and the preset keeps its saved values until Save");
        Check(ShowsEdited(bar), $"edited: Save lights up and the line says so ({note.Text})");
        snapshot("edited");
        var again = buildAgain();
        var pickerAgain = again.Children.OfType<ComboBox>().Single();
        Check((pickerAgain.SelectedItem as SavedPreset)?.Name == "First" && ShowsEdited(again), "built again, as at a restart: First is picked and shows as edited");
        Click(Named(bar, "Reload"));
        Check(first.SequenceEqual(capture()) && !ShowsEdited(bar) && !Named(bar, "Reload").IsEnabled, "Reload brings the preset back as saved, and the edited line goes");
        builtIn(1);
        Menu("Rename...");
        nameBox.Text = "second";
        Click(Named(namePanel, "OK"));
        Check(Names() == "First, Second" && namePanel.Visibility == Visibility.Visible, "renaming to a name in use is refused");
        nameBox.Text = "Renamed";
        Click(Named(namePanel, "OK"));
        Check(Names() == "Renamed, Second" && (picker.SelectedItem as SavedPreset)?.Name == "Renamed", $"renamed: {Names()}");
        Check(BoxText() == "Renamed", $"the list's box shows the new name: {BoxText()}");
        picker.IsDropDownOpen = true;
        picker.UpdateLayout();
        picker.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
        var listed = Enumerable.Range(0, picker.Items.Count).Select(i => picker.ItemContainerGenerator.ContainerFromIndex(i) as ComboBoxItem).ToList();
        static string Said(ComboBoxItem? item) => item?.ToolTip is ToolTip { Content: TextBlock block }
            ? string.Concat(block.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text)) : "";
        Check(listed.All(item => Said(item).StartsWith(((SavedPreset)item!.DataContext).Name + ", saved") && Said(item).Contains(':')),
              $"each preset in the open list shows its own settings on hover ({string.Join(" | ", listed.Select(item => Said(item).Split('\n')[0]))})");
        snapshot("list");
        picker.IsDropDownOpen = false;
        Click(Named(bar, "Save"));
        Check(presets[0].Values.SequenceEqual(capture()) && !ShowsEdited(bar), "Save keeps the current values in the preset picked, and the edited line goes");
        Check(_appSettings.PickedPresets.GetValueOrDefault(page) == "Renamed", "the remembered pick follows the rename");
        Menu("Delete...");
        Check(Names() == "Second" && picker.SelectedItem == null && !_appSettings.PickedPresets.ContainsKey(page), $"deleted, nothing picked: {Names()}");
        snapshot("after");
        return report.ToString();
    }

    /// <summary>Development aid for --screenshots: the presets of the Ring and Quad Views pages.</summary>
    public string ExercisePresets(string page, Action<string> snapshot) => page == "ring"
        ? ExercisePresetBar(page, _ringPresetBar!, () => BuildRingPresetBar(out _), _appSettings.RingPresets, i => ApplyValues(Settings.Presets[i].Values),
            CaptureRingSlot, name => snapshot("ring-presets-" + name))
        : ExercisePresetBar(page, (Panel)QuadViewsSlots.Children[0], () => BuildQuadViewsPresetBar(out _), _appSettings.QuadViewsPresets,
            i => ApplyQuadViewsPreset(QuadViewsSetting.Presets[i].Values.ToDictionary(kv => kv.Key, kv => kv.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture))),
            CaptureQuadViewsPreset, name => snapshot("qv-presets-" + name));

    /// <summary>A ring preset holds what the built-in ring presets cover: the Look and Tail tabs, but not the on/off switch.</summary>
    private static bool IsRingSlotKey(SettingDef def) => (def.Group == Settings.GroupLook || def.Group == Settings.GroupTail) && def.Key != "enabled";

    private Dictionary<string, string> CaptureRingSlot() =>
        Settings.All.Where(IsRingSlotKey).ToDictionary(d => d.Key, d => _values.GetValueOrDefault(d.Key) ?? d.Default);

    private static string DescribeRingSlot(Dictionary<string, string> values) =>
        string.Join("\n", Settings.All.Where(d => IsRingSlotKey(d) && values.ContainsKey(d.Key)).Select(d =>
            d.Kind == SettingKind.Slider ? $"{d.Label}: {d.Format(Settings.ParseDouble(values[d.Key], 0))}"
            : d.Kind == SettingKind.Choice ? $"{d.Label}: {d.Choices.FirstOrDefault(c => c.Value == values[d.Key])?.Label ?? values[d.Key]}"
            : $"{d.Label}: {values[d.Key]}"));

    // ---- layout: the preview stands beside the ring's pages, or under them in a narrow window; a page keeps a readable width

    private const double PreviewBesideNeedsWindowWidth = 860;
    private const int PreviewBesideSize = 260, PreviewStripSize = 132;
    private bool _previewStrip;

    private void UpdatePanels()
    {
        UpdateShell();
        var selected = Tabs.SelectedItem;
        // The preview only means something next to the ring's own settings (the Gaze and Ring pages).
        var ringTab = ReferenceEquals(selected, LookTab) || ReferenceEquals(selected, GazeTab);
        var showPreview = ringTab && _appSettings.ShowPreview;
        var strip = showPreview && ActualWidth < PreviewBesideNeedsWindowWidth;
        RingPanel.Visibility = showPreview ? Visibility.Visible : Visibility.Collapsed;
        PreviewShow.Visibility = ringTab && !_appSettings.ShowPreview ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(RingPanel, strip ? 0 : 1);
        Grid.SetColumnSpan(RingPanel, strip ? 2 : 1);
        Grid.SetRow(RingPanel, strip ? 2 : 0);
        Grid.SetRowSpan(RingPanel, strip ? 1 : 2);
        RingPanel.Margin = strip ? new Thickness(20, 8, 20, 12) : new Thickness(0, 16, 20, 0);
        // In the strip the picture is small and its choices stand beside it.
        PreviewFrame.Width = PreviewFrame.Height = strip ? PreviewStripSize : PreviewBesideSize;
        Grid.SetRow(PreviewOptions, strip ? 1 : 2);
        Grid.SetColumn(PreviewOptions, strip ? 1 : 0);
        PreviewOptions.Margin = strip ? new Thickness(16, 0, 0, 0) : new Thickness(0, 6, 0, 0);
        PreviewOptions.VerticalAlignment = strip ? VerticalAlignment.Center : VerticalAlignment.Top;
        PreviewOptions.HorizontalAlignment = strip ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        PreviewOptions.MinWidth = strip ? 200 : 0;
        if (strip != _previewStrip)
        {
            _previewStrip = strip;
            if (IsLoaded) RenderPreview();
        }
        // Set the column too: a Grid does not always re-measure an Auto column when its only child collapses during a layout pass.
        PreviewColumn.Width = showPreview && !strip ? GridLength.Auto : new GridLength(0);
        // A page of settings keeps a readable width in a wide window; the Mirror page gives all the room to its picture.
        TabsColumn.MaxWidth = ReferenceEquals(selected, CropTab) ? double.PositiveInfinity : ringTab ? 740 : 1040;
        (Tabs.Parent as UIElement)?.InvalidateMeasure();
    }

    private void OnPreviewHide(object sender, RoutedEventArgs e) => ShowPreview(false);

    private void OnPreviewShow(object sender, RoutedEventArgs e) => ShowPreview(true);

    private void ShowPreview(bool show)
    {
        _appSettings.ShowPreview = show;
        _appSettings.Save();
        UpdatePanels();
    }

    /// <summary>The mark at the foot of the rail (and in the top bar): a few words on the last save, the whole sentence as its tooltip; orange when a save failed.</summary>
    private void SetSaveMark(string brief, string full, bool problem = false)
    {
        SaveMark.Visibility = _shellForm == ShellForm.Expanded ? Visibility.Visible : Visibility.Collapsed; // the other forms have it in the top bar
        TopSaveMark.Visibility = Visibility.Visible;
        if (TopSaveMarkText.Text.Length != brief.Length) _barNeeds = null; // the top bar measures its parts again
        SaveMarkText.Text = TopSaveMarkText.Text = brief;
        SaveMarkIcon.Text = TopSaveMarkIcon.Text = problem ? "\uE7BA" : "\uE73E";
        SaveMarkIcon.Foreground = SaveMarkText.Foreground = TopSaveMarkIcon.Foreground = TopSaveMarkText.Foreground = (Brush)FindResource(problem ? "Warn" : "Muted");
        SaveMark.ToolTip = WrappedToolTip(full);
        TopSaveMark.ToolTip = WrappedToolTip(full);
    }

    // The normal (not maximized) place, and whether a minimized window was maximized before.
    private int[]? _normalBounds;
    private bool _wasMaximized;

    // The window's place is kept in screen pixels. In units of the window (1/96 inch) it came back wrong across monitors
    // of different scaling: WPF turns them into pixels at the main monitor's scaling before the window is on its own
    // monitor, so a window left on a 100 % monitor beside a 150 % one came back half past that monitor's edge.
    private void RestoreWindowPlacement()
    {
        if (App.Headless || _appSettings.WindowBounds is not [var left, var top, var right, var bottom] || right - left < 200 || bottom - top < 120) return;
        // Where it was, on the monitor it was on. Only if that no longer fits (a monitor gone, another resolution): on the
        // monitor the place lies on most, or the nearest, inside its work area, shrunk to fit it if need be.
        var wanted = new NativeRect { Left = left, Top = top, Right = right, Bottom = bottom };
        var info = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromRect(ref wanted, MonitorDefaultToNearest), ref info)) return;
        var work = info.Work;
        var width = Math.Min(right - left, work.Right - work.Left);
        var height = Math.Min(bottom - top, work.Bottom - work.Top);
        var x = Math.Clamp(left, work.Left, work.Right - width);
        var y = Math.Clamp(top, work.Top, work.Bottom - height);
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        // Twice: moving onto a monitor of another scaling has Windows rescale the window on the way; the second lands it
        // at the exact size. Neither shows a window that is to stay hidden (the tray).
        for (var i = 0; i < 2; i++) SetWindowPos(handle, IntPtr.Zero, x, y, width, height, SwpNoZOrder | SwpNoActivate);
        _normalBounds = [x, y, x + width, y + height];
        // Maximized on that monitor, as it was left.
        if (_appSettings.WindowMaximized) WindowState = WindowState.Maximized;
    }

    private void PlacementChanged()
    {
        if (App.Headless) return;
        RememberNormalBounds();
        _placementSaveTimer.Stop();
        _placementSaveTimer.Start();
    }

    private void RememberNormalBounds()
    {
        if (App.Headless) return;
        // Windows' own state, not WindowState: a window that maximizes has moved and grown before WPF says Maximized, and
        // that rectangle is not the one to come back to.
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || IsZoomed(handle) || IsIconic(handle)) return;
        if (GetWindowRect(handle, out var bounds)) _normalBounds = [bounds.Left, bounds.Top, bounds.Right, bounds.Bottom];
    }

    private void SaveWindowPlacement()
    {
        if (App.Headless) return;
        RememberNormalBounds();
        if (_normalBounds == null) return;
        // Closed minimized, it opens as it was before that (a window that opens minimized looks as if it never opened).
        _appSettings.WindowBounds = _normalBounds;
        _appSettings.WindowMaximized = WindowState == WindowState.Maximized || WindowState == WindowState.Minimized && _wasMaximized;
        _appSettings.Save();
    }

    private const uint MonitorDefaultToNearest = 2, SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref NativeRect rect, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    private void ApplyValues(IReadOnlyDictionary<string, string> changes)
    {
        _loading = true;
        foreach (var (key, value) in changes)
        {
            _values[key] = value;
            _dirtyKeys.Add(key);
            if (_controlSetters.TryGetValue(key, out var setter)) setter(value);
        }
        _loading = false;
        _previewTimer.Stop(); _previewTimer.Start();
        _saveTimer.Stop(); _saveTimer.Start();
        _ringPresetsChanged?.Invoke();
    }

    /// <summary>
    /// 2.3.0 moved the gaze input port's default from 9005 to 9006. A settings file from an earlier version with no port
    /// of its own had the helper listen on 9005, and a sender set up then (SRanibro's Raw gaze OSC) still sends there: that
    /// file gets 9005 written in, so the ring keeps its gaze after the update. A new install (no file yet) and a file a
    /// 2.3 build has already used keep the new default. Looked at once.
    /// </summary>
    private void KeepOldGazePort(bool hadSettingsFile, bool twoThreeRanBefore)
    {
        if (App.Headless || _appSettings.GazePortChecked) return;
        _appSettings.GazePortChecked = true;
        _appSettings.Save();
        if (!KeepsOldGazePort(hadSettingsFile, twoThreeRanBefore, _values.GetValueOrDefault("raw_gaze_port"))) return;
        OnValueChanged("raw_gaze_port", "9005");
        AppLog.Write("Gaze input port: this settings file is from before 2.3.0 and names no port, so it keeps 9005, the port its sender was set up for.");
    }

    internal static bool KeepsOldGazePort(bool hadSettingsFile, bool twoThreeRanBefore, string? port) =>
        hadSettingsFile && !twoThreeRanBefore && string.IsNullOrEmpty(port);

    private void OnValueChanged(string key, string value)
    {
        if (_loading) return;
        RecordUndo(key, _values.GetValueOrDefault(key), value);
        _values[key] = value;
        _dirtyKeys.Add(key);
        if (key == "headset_marker") RefreshStatus();
        if (key == "gaze_source") RefreshMirrorLive(); // The Gaze card shows or hides its VRChat part.
        if (key == "projection") UpdateDependentRows();
        OnProfileValueChanged(key, value);
        if (key.StartsWith("crop_follow", StringComparison.Ordinal)) DrawCrop();
        if (key.StartsWith("stabilize", StringComparison.Ordinal)) ApplyCropMargin(moveBox: true);
        if (key == "stabilize_tilt" || key == "output_max_side" || key == "output_ring_only") DrawCrop();
        if (key == "output_ring_only") UpdateDesktopRingInUse();
        if (!_previewTimer.IsEnabled) _previewTimer.Start();
        _saveTimer.Stop(); _saveTimer.Start();
        _ringPresetsChanged?.Invoke();
    }

    // ------------------------------------------------------------------ config file

    private void LoadConfig()
    {
        var existed = File.Exists(_configPath);
        _loading = true;
        _values = ConfigFile.Load(_configPath);
        foreach (var (key, setter) in _controlSetters) setter(_values.GetValueOrDefault(key) ?? "");
        _loading = false;
        _configLoaded = true;
        _dirtyKeys.Clear();
        UpdateDependentRows();
        SyncFixedFocusKeys();
        // The Mirror page opens its profile before this file is read: the file's own line would hide it from the mirror.
        TellMirrorOpenProfile();
        _ringPresetsChanged?.Invoke();
        AppLog.Write(existed ? $"Ring settings loaded from {_configPath} ({_values.Count} keys)." : $"No ring settings file yet ({_configPath}); defaults shown.");
        if (existed) SetSaveMark("Saves by itself", "Loaded your current settings. Changes save by themselves and reach a running game at once.");
        else SetSaveMark("Defaults", "No settings file yet, so these are the defaults. The app creates the file at your first change.");
        RenderPreview();
    }

    /// <summary>
    /// The layer writes to this file too (Ctrl+Alt+arrow nudges in game), and so can a text editor. Anything changed on
    /// disk that the user has not just changed here wins, so this app never writes stale values back over it.
    /// </summary>
    private bool MergeFromDisk()
    {
        if (!File.Exists(_configPath)) return false;
        var changed = false;
        _loading = true;
        foreach (var (key, value) in ConfigFile.Load(_configPath))
        {
            if (_dirtyKeys.Contains(key) || _values.GetValueOrDefault(key) == value) continue;
            _values[key] = value;
            if (_controlSetters.TryGetValue(key, out var setter)) setter(value);
            changed = true;
        }
        _loading = false;
        if (changed) _ringPresetsChanged?.Invoke();
        return changed;
    }

    private void SaveNow()
    {
        try
        {
            MergeFromDisk();
            // Which profile is open is the app's to say, whatever the file read last held.
            _values["open_crop_profile"] = _selectedProfile?.Name ?? "";
            _ownWriteUntil = DateTime.UtcNow.AddMilliseconds(600);
            ConfigFile.Save(_configPath, _values);
            _dirtyKeys.Clear();
            _saveFailures = 0;
            // The game never polls this file; telling it is what makes the change go live.
            SetSaveMark($"Saved {DateTime.Now:t}", LiveLink.NotifySettingsChanged()
                ? $"Saved at {DateTime.Now:T} and applied to the running game."
                : $"Saved at {DateTime.Now:T}. No game is running; the next one reads the settings at its start.");
            RenderPreview();
        }
        catch (Exception e)
        {
            // The last change would stay unsaved (nothing else saves it): try again shortly, a few times.
            var again = ++_saveFailures <= 5;
            SetSaveMark("Not saved", "Could not save: " + e.Message + (again ? " Trying again." : " Change a setting to try again."), problem: true);
            AppLog.Write("Could not save the ring settings", e);
            if (again) _saveTimer.Start();
        }
    }

    private int _saveFailures;

    /// <summary>
    /// Windows tells us when the settings file changes (no polling): that is how in-game calibration nudges show up here
    /// live, and how edits made in a text editor reach a running game while this app is open.
    /// </summary>
    private void StartWatchingConfigFile()
    {
        try
        {
            var folder = System.IO.Path.GetDirectoryName(_configPath)!;
            Directory.CreateDirectory(folder);
            _configWatcher = new FileSystemWatcher(folder, System.IO.Path.GetFileName(_configPath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            FileSystemEventHandler changed = (_, _) => Dispatcher.BeginInvoke(OnConfigFileChangedOutside);
            _configWatcher.Changed += changed;
            _configWatcher.Created += changed;
            _configWatcher.Renamed += (_, _) => Dispatcher.BeginInvoke(OnConfigFileChangedOutside);
        }
        catch
        {
            // Without the watcher the app still works; outside changes then only show after "Reload from file".
        }
    }

    private void OnConfigFileChangedOutside()
    {
        // Our own save triggers the watcher too; so does a save that is about to happen.
        if (DateTime.UtcNow < _ownWriteUntil || _saveTimer.IsEnabled) return;
        _outsideChangeTimer.Stop();
        _outsideChangeTimer.Start(); // Editors write in several steps: wait for the file to settle.
    }

    private void ApplyOutsideChange()
    {
        try
        {
            if (!MergeFromDisk()) return;
            // A text editor changed it (the layer already holds the values it wrote itself): make a running game reload.
            LiveLink.NotifySettingsChanged();
            SetSaveMark($"Read {DateTime.Now:t}", $"Picked up a change made outside this app at {DateTime.Now:T}.");
            AppLog.Write("Picked up a change to the ring settings made outside the app.");
            RefreshMirrorLive(); // The helper's calibration result arrives this way.
            if (_values.ContainsKey("headset_marker")) RefreshStatus();
            RenderPreview();
        }
        catch
        {
            // The file may still be mid-write; the next change notification tries again.
        }
    }

    private void OnResetAll(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Reset the settings to their defaults?\n\nThe crop box and the VRChat gaze calibration stay as they are.", Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
        {
            // Ring settings only: the crop box belongs to the OBS scene, not to the look of the ring.
            var cropKeys = Settings.All.Where(d => d.Group == Settings.GroupCrop).Select(d => d.Key).ToHashSet();
            ApplyValues(Settings.Defaults().Where(kv => !cropKeys.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value));
        }
    }

    private void OnOpenConfig(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(_configPath)) SaveNow();
        OpenFileOrShow(_configPath);
    }

    private void OnReloadConfig(object sender, RoutedEventArgs e) => LoadConfig();

    // ------------------------------------------------------------------ preview

    private void OnPreviewOptionChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) RenderPreview();
    }

    private void RenderPreview()
    {
        var background = BgTerrain.IsChecked == true ? PreviewBackground.Terrain
                       : BgSky.IsChecked == true ? PreviewBackground.Sky
                       : BgBlack.IsChecked == true ? PreviewBackground.Black
                       : BgCockpit.IsChecked == true ? PreviewBackground.Cockpit
                       : PreviewBackground.Game;
        PreviewImage.Source = RingPreview.Render(_values, background, PreviewMoving.IsChecked == true, _previewStrip ? PreviewStripSize : PreviewBesideSize,
            background == PreviewBackground.Game ? Backdrop() : null);
    }

    private System.Windows.Media.Imaging.BitmapSource? _backdropSource;
    private GameBackdrop? _backdrop;

    /// <summary>The Mirror page's picture as the preview's backdrop, centred on the crop box; converted once per picture.</summary>
    private GameBackdrop? Backdrop()
    {
        var source = _cropImage.Source as System.Windows.Media.Imaging.BitmapSource ?? _pictureFirst;
        if (source == null) return null;
        var (left, top, width, height) = _values.GetValueOrDefault("crop_enabled") == "1" ? _crop.Rect() : (0, 0, 1, 1);
        if (!ReferenceEquals(source, _backdropSource))
        {
            var bgra = new System.Windows.Media.Imaging.FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
            _backdropSource = source;
            _backdrop = new GameBackdrop(pixels, bgra.PixelWidth, bgra.PixelHeight, 0.5, 0.5);
        }
        return _backdrop! with { CenterU = left + width / 2, CenterV = top + height / 2 };
    }

    // ------------------------------------------------------------------ status tab (read-only)

    private void RefreshStatus()
    {
        SystemStatus status;
        try
        {
            status = LayerStatus.Get();
        }
        catch (Exception e)
        {
            StatusRows.Children.Clear();
            _statusRowsInto = StatusRows;
            AddStatusRow("\uE7BA", "Could not read the OpenXR layer setup", e.Message, Colors.Firebrick, "Problem");
            AppLog.Write("Could not read the OpenXR layer setup", e);
            return;
        }

        // STREAMMIRROR_SCREENSHOT_FAULTS=1 (a screenshot run only): the page as it looks when things are wrong.
        if (App.Headless && Environment.GetEnvironmentVariable("STREAMMIRROR_SCREENSHOT_FAULTS") == "1")
        {
            status = status with
            {
                StreamMirror = new LayerReport(LayerHealth.NotActive, "Not installed. Run the StreamMirror VR installer (.msi), or its Repair option."),
                ObsPath = status.ObsPath ?? @"C:\Program Files\obs-studio", ObsPluginPresent = false, OrderCorrect = false, Layers = [.. status.Layers.Reverse()], GameLayersFirst = false,
            };
            SetSaveMark("Not saved", "Could not save: the settings file is in use by another program.", problem: true);
        }

        StatusRows.Children.Clear();
        ShowQuadViewsPage(true);
        ShowQuadViewsLayer(status);
        _obsPluginMissing = status.ObsPath != null && !status.ObsPluginPresent;
        UpdateStartSteps();
        AppLog.Write($"Status: gaze mirror layer {status.StreamMirror.Health} ({status.StreamMirror.Detail}); OBS {(status.ObsPath == null ? "not found" : status.ObsPluginPresent ? "plugin present" : "plugin missing")}; " +
                     $"Quad-Views-Foveated {(status.QuadViewsInstalled ? status.QuadViews.Health.ToString() : "not installed")}; own quad views layer {(status.OwnQuadViewsInstalled ? status.OwnQuadViews.Health.ToString() : "not installed")}; " +
                     $"layer order {(status.OrderCorrect switch { true => "ok", false => "WRONG", null => "n/a" })}; " +
                     $"game layers {status.GameLayers.Health}{(status.GameLayersFirst ? ", first" : ", NOT first")}; {status.Layers.Count} layers.");
        var helper = HelperState();
        var layerActive = status.StreamMirror.Health == LayerHealth.Active;
        var obsReady = status.ObsPath != null && status.ObsPluginPresent;
        var marker = _values.GetValueOrDefault("headset_marker") == "1";
        // While all is well, one line on top says so; the parts follow, always listed.
        var gameLayersWell = status.GameLayers.Health == LayerHealth.Active && status.GameLayersFirst;
        var allWell = layerActive && obsReady && (helper.Color == Colors.SeaGreen || helper.Color == Colors.Gray) && status.QuadViews.Health != LayerHealth.Duplicate && !marker && status.OrderCorrect != false
                      && gameLayersWell;
        _statusRowsInto = StatusRows;
        _layerActive = layerActive;
        // An active layer needs no more than the word; where it is installed is its tooltip.
        AddStatusRow("\uE81E", "Mirror layer", layerActive ? "Takes the picture inside OpenXR games." : status.StreamMirror.Detail, layerActive ? Colors.SeaGreen : Colors.Firebrick,
            layerActive ? "Active" : "Missing", tip: layerActive ? status.StreamMirror.Detail : null);
        // The game-layers layer: with it first in the list, Show other tools' panels can leave the game's own panels in.
        AddStatusRow("\uE737", "Game's own panels",
            gameLayersWell ? "Menus and the game's text stay in the picture."
            : status.GameLayers.Health == LayerHealth.Active
                ? "Another layer sits above the game-layers layer, so the mirror cannot tell the game's panels from other tools'.\n\n" +
                  "With Show other tools' panels off, the game's own panels go too. Fix order puts it first again (one Windows prompt); a game takes the new order at its next start."
            : status.GameLayers.Health == LayerHealth.Duplicate ? status.GameLayers.Detail
            : status.GameLayers.Detail + "\n\nWithout it, Show other tools' panels off hides the game's own panels too.",
            gameLayersWell ? Colors.SeaGreen : status.GameLayers.Health == LayerHealth.Active ? Colors.DarkOrange : Colors.Firebrick,
            gameLayersWell ? "Always shown" : status.GameLayers.Health == LayerHealth.Active ? "Order" : "Missing",
            button: status.GameLayers.Health == LayerHealth.Active && !status.GameLayersFirst ? ("Fix order", OnStatusFixOrder) : null,
            tip: status.GameLayers.Detail);
        AddStatusRow("\uE714", "OBS plugin",
            status.ObsPath == null ? "The app found no OBS Studio on this PC."
            : status.ObsPluginPresent ? "In OBS, add a \"StreamMirror VR\" source, then press Ctrl+F once to fit it."
            : $"Not in OBS yet ({status.ObsPath}). Run the installer again now that OBS is there, or use its Repair option.",
            obsReady ? Colors.SeaGreen : status.ObsPath == null ? Colors.Gray : Colors.Firebrick,
            obsReady ? "Installed" : status.ObsPath == null ? "No OBS" : "Missing");
        AddStatusRow("\uE7FC", "SteamVR helper", helper.Text + " It mirrors games that use SteamVR directly.", helper.Color,
            helper.Color == Colors.SeaGreen ? (MirrorLive.IsHelperRunning() ? "Running" : "Ready") : helper.Color == Colors.Gray ? (MirrorLive.SteamVrInstalled() ? "Waits for SteamVR" : "Not needed") : helper.Color == Colors.Firebrick ? "Missing" : "Needs a look");
        AddStatusRow("\uECA5", "Quad views",
            status.OwnQuadViewsOn ? "On: Direct3D 11, Direct3D 12 and Vulkan games get quad views. The Quad Views page sets it up."
            : !status.OwnQuadViewsInstalled ? status.OwnQuadViews.Detail
            : status.QuadViews.Health != LayerHealth.NotActive ? "Off here. The official Quad-Views-Foveated is on and does quad views; switching it on on the Quad Views page turns that one off."
            : "Off. The Quad Views page switches it on; the mirror and the ring work without it.",
            status.OwnQuadViewsOn ? HealthColor(status.OwnQuadViews.Health) : !status.OwnQuadViewsInstalled ? Colors.Firebrick : Colors.Gray,
            status.OwnQuadViewsOn ? (status.OwnQuadViews.Health == LayerHealth.Active ? "On" : "Needs a look") : !status.OwnQuadViewsInstalled ? "Missing" : "Off",
            tip: status.OwnQuadViews.Detail);
        if (marker)
        {
            AddStatusRow("\uE7B3", "Calibration",
                "Your headset shows a marker, and Ctrl+Alt+arrow keys nudge the ring in game. " +
                "Switch it off on the Gaze page when you are done.", Colors.DarkOrange, "On");
        }
        if (status.OrderCorrect == false)
        {
            AddStatusRow("\uE8CB", "Layer order",
                "The mirror layer sits above the quad views layer, so it sees the wrong picture. Press \"Fix order\" on the Layers page.", Colors.Firebrick, "Wrong");
        }
        var needLook = StatusRows.Children.OfType<FrameworkElement>().Count(tile => tile.Tag is true);
        StatusPartsSummary.Text = allWell ? "all in place" : needLook == 1 ? "1 needs a look" : $"{needLook} need a look";
        StatusPartsSummary.Foreground = (Brush)FindResource(allWell ? "Muted" : "Warn");
        UpdateStatusHero();

        BuildLayerRows(status.Layers);
    }

    // ---- the small layers tool: what is registered, in load order; on/off, move up/down, and an order check

    /// <summary>An order the user has arranged but not applied yet (per list), so several moves cost one permission prompt.</summary>
    private List<LayerEntry>? _pendingMachineOrder, _pendingUserOrder;

    private void BuildLayerRows(IReadOnlyList<LayerEntry> machineLayers)
    {
        LayerRows.Children.Clear();
        List<LayerEntry> userLayers;
        try { userLayers = LayerStatus.ReadLayers(perUser: true); } catch { userLayers = []; }

        // A pending order only survives while it still describes the same entries.
        static List<LayerEntry>? StillValid(List<LayerEntry>? pending, IReadOnlyList<LayerEntry> actual) =>
            pending != null && pending.Select(l => l.JsonPath).Order().SequenceEqual(actual.Select(l => l.JsonPath).Order())
                ? [.. pending.Select(p => actual.First(a => a.JsonPath == p.JsonPath))] : null;
        _pendingMachineOrder = StillValid(_pendingMachineOrder, machineLayers);
        _pendingUserOrder = StillValid(_pendingUserOrder, userLayers);
        var machine = _pendingMachineOrder ?? [.. machineLayers];
        var user = _pendingUserOrder ?? userLayers;
        var pending = _pendingMachineOrder != null || _pendingUserOrder != null;

        if (machine.Count == 0 && user.Count == 0)
        {
            LayerRows.Children.Add(new TextBlock { Text = "Windows lists no OpenXR API layers.", Style = (Style)FindResource("Hint"), Margin = new Thickness(0, 6, 0, 6) });
        }

        var position = 1;
        foreach (var group in new[] { machine, user })
        {
            for (var i = 0; i < group.Count; i++)
            {
                LayerRows.Children.Add(BuildLayerRow(group, i, position++, pending));
            }
        }

        // ---- order check, on the order as shown (so it clears up while arranging)
        var shown = machine.Concat(user).ToList();
        var problems = LayerOrder.Problems(shown);
        LayerProblems.Text = problems.Count == 0 ? "" : "Order problem" + (problems.Count > 1 ? "s" : "") + ":\n  - " + string.Join("\n  - ", problems);
        LayerProblems.Visibility = problems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var suggestion = problems.Count > 0 ? LayerOrder.Suggest(machine) : null;
        var fixable = suggestion != null && LayerOrder.Problems([.. suggestion, .. user]).Count == 0;
        LayerFix.Visibility = problems.Count > 0 && !pending ? Visibility.Visible : Visibility.Collapsed;
        LayerFix.IsEnabled = fixable;
        LayerFix.ToolTip = fixable ? "Arranges the PC-wide layers to satisfy the known rules, moving as few as possible"
            : "No automatic fix: a rule involves a layer registered for this user alone, or two rules contradict each other. Arrange them by hand.";
        LayerApply.Visibility = LayerCancel.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;

        // The summary on this page and, as a link to it, on the Status page.
        // The order card's word: right, a problem, or a new order waiting for Apply.
        var (pillText, pillFore, pillBack) = pending ? ("Not applied", "#F5B342", "#26F5B342") : problems.Count > 0 ? ("Problem", "#F5B342", "#26F5B342") : ("Right", "#7CC0FF", "#242E9BFF");
        var colours = new BrushConverter();
        LayerOrderPillText.Text = pillText;
        LayerOrderPillText.Foreground = (Brush)colours.ConvertFrom(pillFore)!;
        LayerOrderPill.Background = (Brush)colours.ConvertFrom(pillBack)!;
        LayerSummary.Text = shown.Count == 0 ? "none"
            : shown.Count + (shown.Count == 1 ? " layer" : " layers") + (pending ? ", new order not applied yet" : problems.Count > 0 ? ", order problem" : shown.Count > 1 ? ", order fine" : "");
        LayerSummaryLinkText.Text = "OpenXR API layers: " + LayerSummary.Text;
        LayerSummaryLinkText.Foreground = (Brush)FindResource(problems.Count > 0 || pending ? "Warn" : "Muted");

        if (pending) LayerNote.Text = "Order changed, not applied yet. Apply asks Windows for permission once.";
        else if (LayerNote.Text.StartsWith("Order changed", StringComparison.Ordinal) || LayerNote.Text.Length == 0)
        {
            LayerNote.Text = problems.Count == 0 && shown.Count > 1 ? "The order satisfies the rules this app knows." : "";
        }
    }

    private FrameworkElement BuildLayerRow(List<LayerEntry> group, int index, int position, bool pending)
    {
        var layer = group[index];
        // The official Quad-Views-Foveated is mbucchia's, not ours (1.x and 2.x shipped a patched copy of it; 3.0 has its own layer).
        var ringLayer = layer.LayerName is LayerStatus.StreamMirrorLayer or LayerStatus.GameLayersLayer;
        var ours = ringLayer || layer.LayerName == LayerStatus.OwnQuadViewsLayer;
        var box = new CheckBox
        {
            IsChecked = layer.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
            IsEnabled = !pending, ToolTip = pending ? "Apply or cancel the new order first" : "Switch this layer on or off",
        };
        ToolTipService.SetShowOnDisabled(box, true);
        System.Windows.Automation.AutomationProperties.SetName(box, $"{LayerFriendlyName(layer)} on or off");

        // A friendly name and who it belongs to; the layer's own name under it, the manifest's path in the tooltip.
        Border Pill(string words, string fore, string back) => new()
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = (Brush)new BrushConverter().ConvertFrom(back)!,
            Child = new TextBlock { Text = words, FontSize = 11.5, Foreground = (Brush)new BrushConverter().ConvertFrom(fore)! },
        };
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(new TextBlock { Text = LayerFriendlyName(layer), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(ours ? Pill("StreamMirror VR", "#C9D6FF", "#1AC9D6FF") : Pill("Other tool", "#9DA9C8", "#149DA9C8"));
        if (layer.PerUser) title.Children.Add(Pill("This user only", "#9DA9C8", "#149DA9C8"));
        if (!layer.Enabled) title.Children.Add(Pill("Off", "#F5B342", "#26F5B342"));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        text.Children.Add(title);
        text.Children.Add(new TextBlock
        {
            Text = layer.LayerName ?? "(manifest missing or unreadable)", FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5,
            Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        });

        Button Arrow(string glyph, string tip, int offset)
        {
            var target = index + offset;
            var button = new Button
            {
                Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11 },
                Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = target >= 0 && target < group.Count, ToolTip = tip,
            };
            System.Windows.Automation.AutomationProperties.SetName(button, $"{tip} ({layer.LayerName})");
            button.Click += (_, _) =>
            {
                var order = group.ToList();
                (order[index], order[target]) = (order[target], order[index]);
                if (layer.PerUser) _pendingUserOrder = order; else _pendingMachineOrder = order;
                RefreshStatus();
            };
            return button;
        }

        var arrows = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        arrows.Children.Add(Arrow("\uE70E", "Move up: closer to the game", -1));
        arrows.Children.Add(Arrow("\uE70D", "Move down: closer to the headset runtime", +1));

        var number = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = (Brush)new BrushConverter().ConvertFrom("#1A2550")!, VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = position.ToString(System.Globalization.CultureInfo.InvariantCulture), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Ice"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var line = new DockPanel();
        DockPanel.SetDock(number, Dock.Left);
        DockPanel.SetDock(box, Dock.Right);
        DockPanel.SetDock(arrows, Dock.Right);
        line.Children.Add(number);
        line.Children.Add(box);
        line.Children.Add(arrows);
        line.Children.Add(text);
        var row = new Border
        {
            Background = (Brush)new BrushConverter().ConvertFrom("#C8131B36")!, BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8), Child = line,
            Opacity = layer.Enabled ? 1 : 0.62, ToolTip = layer.JsonPath,
        };

        box.Click += async (_, _) =>
        {
            var enable = box.IsChecked == true;
            box.IsEnabled = false;
            try
            {
                var changed = await LayerStatus.SetEnabledAsync(layer, enable);
                AppLog.Write($"Layer {LayerOrder.Short(layer)} {(enable ? "on" : "off")}: {(changed ? "done" : "declined")}.");
                LayerNote.Text = !changed ? "Nothing changed: you declined the Windows permission prompt."
                    : $"{LayerOrder.Short(layer)} is now {(enable ? "on" : "off")}. Games pick that up at their next start." +
                      (ringLayer && !enable ? " The gaze ring needs both of its layers on." : "");
            }
            catch (Exception error)
            {
                LayerNote.Text = "Could not change the layer: " + error.Message;
                AppLog.Write("Could not change a layer", error);
            }
            RefreshStatus(); // Rebuilds the rows from what the registry really says now.
        };
        return row;
    }

    /// <summary>The About page's switches beside the rest while there is room; under it in a narrow window.</summary>
    private void OnAboutPageSize(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var beside = AboutBody.ActualWidth >= 780;
        AboutSideColumn.Width = beside ? new GridLength(340) : new GridLength(0);
        Grid.SetColumn(AboutSide, beside ? 1 : 0);
        Grid.SetRow(AboutSide, beside ? 0 : 1);
        AboutSide.Margin = beside ? new Thickness(18, 0, 0, 0) : new Thickness(0, 4, 0, 0);
    }

    /// <summary>A layer's name in words: ours by what they do, others from their name (XR_APILAYER_VENDOR_Name -> Name).</summary>
    private static string LayerFriendlyName(LayerEntry layer) => layer.LayerName switch
    {
        LayerStatus.GameLayersLayer => "Game's own panels",
        LayerStatus.OwnQuadViewsLayer => "Quad views",
        LayerStatus.StreamMirrorLayer => "Mirror layer",
        LayerStatus.QuadViewsLayer => "Quad-Views-Foveated (official)",
        null => "Unreadable layer",
        var name => name.Split('_') is { Length: >= 4 } parts && parts[0] == "XR" && parts[1] == "APILAYER"
            ? string.Join(" ", parts.Skip(3)) : name,
    };

    /// <summary>The order card beside the stack while there is room; under it in a narrow window.</summary>
    private void OnLayersPageSize(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var beside = LayersBody.ActualWidth >= 820;
        LayersSideColumn.Width = beside ? new GridLength(320) : new GridLength(0);
        Grid.SetColumn(LayersSide, beside ? 1 : 0);
        Grid.SetRow(LayersSide, beside ? 0 : 1);
        LayersSide.Margin = beside ? new Thickness(18, 0, 0, 0) : new Thickness(0, 14, 0, 0);
    }

    private async void OnLayerApplyOrder(object sender, RoutedEventArgs e)
    {
        LayerApply.IsEnabled = LayerCancel.IsEnabled = false;
        try
        {
            var done = true;
            if (_pendingUserOrder != null) done &= await LayerOrder.ApplyAsync(perUser: true, _pendingUserOrder);
            if (done && _pendingMachineOrder != null) done &= await LayerOrder.ApplyAsync(perUser: false, _pendingMachineOrder);
            if (done)
            {
                _pendingMachineOrder = _pendingUserOrder = null;
                LayerNote.Text = "New order applied. Games use it from their next start. The app saved the previous order as a .reg file next to its preferences.";
                AppLog.Write("Layer order applied.");
            }
            else
            {
                LayerNote.Text = "Nothing changed: you declined the Windows permission prompt. The new order is still waiting.";
            }
        }
        catch (Exception error)
        {
            _pendingMachineOrder = _pendingUserOrder = null;
            LayerNote.Text = "Could not change the order: " + error.Message;
            AppLog.Write("Could not change the layer order", error);
        }
        LayerApply.IsEnabled = LayerCancel.IsEnabled = true;
        var note = LayerNote.Text;
        RefreshStatus();
        LayerNote.Text = note;
    }

    private void OnLayerCancelOrder(object sender, RoutedEventArgs e)
    {
        _pendingMachineOrder = _pendingUserOrder = null;
        LayerNote.Text = "";
        RefreshStatus();
    }

    // The Status page's Fix order: the suggested order, applied at once (the Layers page's waits for Apply).
    private void OnStatusFixOrder(object sender, RoutedEventArgs e)
    {
        if (LayerOrder.Suggest(LayerStatus.ReadLayers()) is not { } suggestion) return;
        _pendingMachineOrder = suggestion;
        OnLayerApplyOrder(sender, e);
    }

    private void OnLayerFixOrder(object sender, RoutedEventArgs e)
    {
        if (LayerOrder.Suggest(LayerStatus.ReadLayers()) is { } suggestion) _pendingMachineOrder = suggestion;
        RefreshStatus();
    }

    private static Color HealthColor(LayerHealth health) => health switch
    {
        LayerHealth.Active => Colors.SeaGreen,
        LayerHealth.Duplicate => Colors.Firebrick,
        _ => Colors.Gray,
    };

    /// <summary>One line: health dot, name, what is known about it, and a button when there is something to do.</summary>
    private Panel _statusRowsInto = null!; // Where the part rows go: the card.

    /// <summary>One part as a tile (see StatusTile); a part that needs a look is marked for the count above the tiles.</summary>
    private void AddStatusRow(string icon, string title, string detail, Color color, string pill, (string Label, RoutedEventHandler Click)? button = null, string? tip = null)
    {
        var tile = StatusTile(icon, title, detail, color, pill, button, tip);
        tile.Tag = color != Colors.SeaGreen && color != Colors.Gray;
        (_statusRowsInto ?? StatusRows).Children.Add(tile);
    }

    // ------------------------------------------------------------------ about

    private void BuildAboutRows()
    {
        var rows = new (string What, string Where)[]
        {
            ("OpenXR games", "the mirror layer takes the picture and the gaze from the game itself"),
            ("SteamVR games", "the helper takes the picture and the gaze from SteamVR"),
            ("OBS", "the \"StreamMirror VR\" source shows whichever is live; the mirror window shows the same picture"),
        };
        foreach (var (what, where) in rows)
        {
            if (AboutRows.Children.Count > 0) AboutRows.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Line") });
            var row = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = (Brush)FindResource("Accent"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) });
            var name = new TextBlock { Text = what, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            var text = new TextBlock { Text = where, Style = (Style)FindResource("Hint"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(text, 2);
            row.Children.Add(text);
            AboutRows.Children.Add(row);
        }
        BuildChangelog();
    }

    /// <summary>The changelog shipped inside the app (CHANGELOG.md at the repository root): version headings and their points.</summary>
    private void BuildChangelog()
    {
        string text;
        try
        {
            using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("CHANGELOG.md");
            if (stream == null) return;
            using var reader = new StreamReader(stream);
            text = reader.ReadToEnd();
        }
        catch { return; }

        // The newest version's points are shown; each older version is a line that unfolds at a click.
        var first = true;
        Panel points = ChangelogRows;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (first)
                {
                    ChangelogRows.Children.Add(new TextBlock { Text = line[3..], FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 3) });
                    first = false;
                    continue;
                }
                var folded = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 4) };
                var arrow = new TextBlock { Text = "\uE76C", Style = (Style)FindResource("Icon"), FontSize = 9, Foreground = (Brush)FindResource("Muted"), Width = 14 };
                var label = new StackPanel { Orientation = Orientation.Horizontal };
                label.Children.Add(arrow);
                label.Children.Add(new TextBlock { Text = line[3..], FontWeight = FontWeights.SemiBold });
                var header = new Button { Style = (Style)FindResource("FlatButton"), Content = label, Margin = new Thickness(-2, 6, 0, -1) };
                System.Windows.Automation.AutomationProperties.SetName(header, "Version " + line[3..] + ": show or fold its changes");
                header.Click += (_, _) =>
                {
                    var open = folded.Visibility != Visibility.Visible;
                    folded.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                    arrow.Text = open ? "\uE70D" : "\uE76C";
                };
                ChangelogRows.Children.Add(header);
                ChangelogRows.Children.Add(folded);
                points = folded;
            }
            else if (line.Length > 4 && line.StartsWith("**", StringComparison.Ordinal) && line.EndsWith("**", StringComparison.Ordinal) && line.IndexOf("**", 2, StringComparison.Ordinal) == line.Length - 2)
            {
                // A group inside a version (**New**, **Changed**, **Fixed**).
                points.Children.Add(new TextBlock { Text = line[2..^2], FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 2) });
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = (Brush)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 7, 0, 0) });
                var point = new TextBlock { Style = (Style)FindResource("Hint"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
                // The changelog marks a name with ** on both sides: every second piece is such a name, shown in semi-bold.
                var pieces = line[2..].Split("**");
                for (var i = 0; i < pieces.Length; i++)
                {
                    if (pieces[i].Length == 0) continue;
                    point.Inlines.Add(new System.Windows.Documents.Run(pieces[i]) { FontWeight = i % 2 == 1 && pieces.Length % 2 == 1 ? FontWeights.SemiBold : FontWeights.Normal });
                }
                Grid.SetColumn(point, 1);
                row.Children.Add(point);
                points.Children.Add(row);
            }
        }
    }

    private void OnOpenRepo(object sender, RoutedEventArgs e)
    {
        if (UpdateChecker.IsConfigured) OpenInBrowser($"https://github.com/{UpdateChecker.Repository}");
    }

    private void OnOpenGuide(object sender, RoutedEventArgs e)
    {
        if (UpdateChecker.IsConfigured) OpenInBrowser($"https://github.com/{UpdateChecker.Repository}/blob/main/docs/GETTING-STARTED.md");
    }

    /// <summary>
    /// Opens a file in the program Windows has for its type - the user's own choice for .cfg or .log, set in Windows' "Open
    /// with". A type without one opens a File Explorer window at the file's folder with the file selected.
    /// </summary>
    internal static void OpenFileOrShow(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            AppLog.Write($"Opened {path} in the program Windows has for {System.IO.Path.GetExtension(path)} files.");
            return;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // No program for this type of file: the folder, with the file selected.
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            AppLog.Write($"No program for {System.IO.Path.GetExtension(path)} files: showed {path} in its folder.");
        }
        catch
        {
            // Nothing to show it with.
        }
    }

    private static void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); } catch { /* nothing to show it with */ }
    }

    /// <summary>The licence texts sit next to the app under Program Files; in a development build, in the repository.</summary>
    private void OnOpenLicences(object sender, RoutedEventArgs e)
    {
        var installed = System.IO.Path.Combine(AppContext.BaseDirectory, "Licences");
        OpenFolder(Directory.Exists(installed) ? installed : AppContext.BaseDirectory);
    }

    private void OnOpenLogs(object sender, RoutedEventArgs e) => OpenFolder(AppSettings.Folder);

    private void UpdateLive()
    {
        var (state, text) = GazeLive.Read();
        LiveText.Text = text;
        LiveDot.Fill = new SolidColorBrush(state switch
        {
            GazeLiveState.Tracking => Colors.SeaGreen,
            GazeLiveState.EyesNotTracked or GazeLiveState.Stale => Colors.DarkOrange,
            _ => Colors.Gray,
        });
        // The rail's dot: a game is being mirrored, whatever page is open.
        _liveDot = state == GazeLiveState.NoGame ? null : (Brush)FindResource("Live");
        if (_statusNav != null) _statusNav.Dot = _liveDot;
        MenuDot.Fill = _liveDot;
        UpdateStartSteps();
        if (ReferenceEquals(Tabs.SelectedItem, StatusTab)) UpdateStatusHero();
        if (ReferenceEquals(Tabs.SelectedItem, GazeTab)) RefreshGazeNow();
    }

    // ---- the first steps: what a new user does, each ticked off by what the app sees; gone once all three are done

    private bool _obsPluginMissing;
    private string _startStepsShown = "";

    private void OnStartHide(object sender, RoutedEventArgs e)
    {
        _appSettings.SetupDismissed = true;
        _appSettings.Save();
        UpdateStartSteps();
    }

    private void UpdateStartSteps()
    {
        var live = MirrorLive.Read();
        var producing = live is { Producing: true };
        var reading = producing && live!.Width > 0; // a reader has asked for the picture: the OBS source or the mirror window
        var seenBefore = (_appSettings.SetupSawGame, _appSettings.SetupSawReader);
        _appSettings.SetupSawGame |= producing;
        _appSettings.SetupSawReader |= reading;
        if (seenBefore != (_appSettings.SetupSawGame, _appSettings.SetupSawReader) && !App.Headless) _appSettings.Save();
        var framed = File.Exists(LastPicturePath);

        var done = _appSettings.SetupSawGame && _appSettings.SetupSawReader && framed;
        StartCard.Visibility = done || _appSettings.SetupDismissed ? Visibility.Collapsed : Visibility.Visible;
        if (StartCard.Visibility != Visibility.Visible) return;
        // Built anew only when something about the steps has changed (this runs once a second while the page shows).
        var shown = $"{_appSettings.SetupSawReader} {reading} {_obsPluginMissing} {_appSettings.SetupSawGame} {(producing ? live!.Program : "")} {framed}";
        if (shown == _startStepsShown) return;
        _startStepsShown = shown;
        StartSteps.Children.Clear();
        StartSteps.Children.Add(StartStep(1, "Add the source in OBS",
            _obsPluginMissing ? "The OBS plugin is missing. Run the installer again and choose Repair."
            : reading ? "A reader shows the picture now."
            : "Sources > + > StreamMirror VR, then press Ctrl+F once. Without OBS, open the mirror window on the Mirror page.",
            _appSettings.SetupSawReader));
        StartSteps.Children.Add(StartStep(2, "Start your VR game",
            producing ? $"Mirroring {live!.Program} now." : "The mirror starts with it. OpenXR and SteamVR games both work.", _appSettings.SetupSawGame));
        StartSteps.Children.Add(StartStep(3, "Frame the picture", "On the Mirror page, take a picture from the headset and set the crop box on it.", framed,
            ("Open Mirror", (_, _) => Tabs.SelectedItem = CropTab)));
        LayOutCards(StartSteps, StartCard.ActualWidth is 0 or >= 640);
    }

    /// <summary>One step: its number in a circle (a tick on green once done), what to do, and a button where there is somewhere to go.</summary>
    private FrameworkElement StartStep(int number, string title, string detail, bool done, (string Label, RoutedEventHandler Click)? button = null)
    {
        var good = (Brush)FindResource("Accent");
        var muted = (Brush)FindResource("Muted");
        var mark = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 10, 0),
            Background = done ? good : Brushes.Transparent, BorderBrush = done ? good : muted, BorderThickness = new Thickness(1.5),
            Child = done
                ? new TextBlock { Text = "\uE73E", Style = (Style)FindResource("Icon"), FontSize = 11, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("Rail"), HorizontalAlignment = HorizontalAlignment.Center }
                : new TextBlock { Text = number.ToString(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = muted, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 2), Foreground = done ? muted : (Brush)FindResource("Text") });
        text.Children.Add(new TextBlock { Text = detail, Style = (Style)FindResource("Hint"), FontSize = 12 });
        if (button is { } action && !done)
        {
            var control = new Button { Content = action.Label, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
            control.Click += action.Click;
            text.Children.Add(control);
        }
        var step = new DockPanel { Margin = new Thickness(0, 0, 12, 6) };
        DockPanel.SetDock(mark, Dock.Left);
        step.Children.Add(mark);
        step.Children.Add(text);
        return step;
    }

    private void OnRefresh(object sender, RoutedEventArgs e)
    {
        RefreshStatus();
        UpdateLive();
    }
    // ------------------------------------------------------------------ updates (notify only - never downloads)

    private void InitializeUpdateUi()
    {
        VersionText.Text = UpdateChecker.CurrentVersionText;
        _loading = true;
        CheckUpdatesBox.IsChecked = _appSettings.CheckForUpdates;
        IncludeBetasBox.IsChecked = _appSettings.IncludeBetas;
        _loading = false;

        if (!UpdateChecker.IsConfigured)
        {
            // Builds made before the project has a public home carry no repository name.
            CheckUpdatesBox.IsEnabled = IncludeBetasBox.IsEnabled = CheckNowButton.IsEnabled = ReleasesButton.IsEnabled = RepoButton.IsEnabled = false;
            UpdateStatus.Text = "This build has no update check: nobody gave it a release page to look at.";
            return;
        }
        UpdateStatus.Text = "Looks at " + UpdateChecker.ReleasesPage;
        if (_appSettings.CheckForUpdates) _ = CheckForUpdatesAsync(userAsked: false);
    }

    private async Task CheckForUpdatesAsync(bool userAsked)
    {
        if (!UpdateChecker.IsConfigured) return;
        CheckNowButton.IsEnabled = false;
        if (userAsked) UpdateStatus.Text = "Checking...";
        try
        {
            var update = await UpdateChecker.CheckAsync(UpdateChecker.Repository, _appSettings.IncludeBetas);
            AppLog.Write(update == null ? "Update check: nothing newer than this build." : $"Update check: {update.Version} ({update.Tag}){(update.IsBeta ? ", beta" : "")}{(update.CanInstall ? ", installer with checksum" : ", release page only")}.");
            if (update == null)
            {
                UpdateBanner.Visibility = Visibility.Collapsed;
                UpdateStatus.Text = $"You have the latest version ({UpdateChecker.CurrentVersionText}). Checked at {DateTime.Now:t}.";
            }
            else
            {
                UpdateStatus.Text = $"Version {update.Version.ToString(3)}{(update.IsBeta ? " (beta)" : "")} is available. Checked at {DateTime.Now:t}.";
                // A skipped version stays quiet on start-up, but "Check now" always shows what it found.
                if (userAsked || _appSettings.SkippedVersion != update.Version.ToString(3)) ShowUpdate(update);
            }
        }
        catch (Exception e)
        {
            // Offline, rate-limited, no releases yet... never worth a pop-up. Only say so if the user asked.
            if (userAsked) UpdateStatus.Text = "Could not check for updates: " + e.Message;
            AppLog.Write("Update check failed", e);
        }
        finally
        {
            CheckNowButton.IsEnabled = true;
        }
    }

    private void ShowUpdate(ReleaseInfo update)
    {
        _availableUpdate = update;
        UpdateTitle.Text = update.IsBeta
            ? $"A beta version is available: {update.Version.ToString(3)}"
            : $"A new version is available: {update.Version.ToString(3)}";
        UpdateDetail.Text = update.CanInstall
            ? $"You have {UpdateChecker.CurrentVersionText}. \"{update.Title}\" upgrades in place."
            : $"You have {UpdateChecker.CurrentVersionText}. \"{update.Title}\": download the .msi from the release page and run it. It upgrades in place.";
        UpdateInstallButton.Visibility = update.CanInstall ? Visibility.Visible : Visibility.Collapsed;
        UpdateBanner.Visibility = Visibility.Visible;
    }

    private bool _updating;

    /// <summary>
    /// Fetches the new installer and hands it to Windows Installer. Nothing of ours may be in use while it replaces
    /// files, so a running game or OBS stops it here with a plain message; the mirror window and the SteamVR helper
    /// are closed by the app itself, and the app closes last.
    /// </summary>
    private async void OnInstallUpdate(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is not { CanInstall: true } update || _updating) return;
        if (GazeLive.Read().State != GazeLiveState.NoGame)
        {
            UpdateDetail.Text = "A VR game is still running. Close it, then press Download and install again.";
            return;
        }
        if (Process.GetProcessesByName("obs64").Length > 0 || Process.GetProcessesByName("obs32").Length > 0)
        {
            UpdateDetail.Text = "OBS is still running (the installer replaces its StreamMirror VR plugin). Close OBS, then press Download and install again.";
            return;
        }

        _updating = true;
        UpdateInstallButton.IsEnabled = UpdateSkipButton.IsEnabled = UpdateLaterButton.IsEnabled = false;
        try
        {
            var name = update.Installer!.Name;
            AppLog.Write($"Update: downloading {name} from {update.Installer.Url} ({update.Installer.Size:N0} bytes).");
            var progress = new Progress<double>(p => UpdateDetail.Text = $"Downloading {name} into your Downloads folder... {p:P0}");
            UpdateDetail.Text = $"Downloading {name} into your Downloads folder...";
            var path = await UpdateChecker.DownloadInstallerAsync(update, progress);
            AppLog.Write($"Update: {path} downloaded and checked; starting Windows Installer and closing.");
            UpdateDetail.Text = "Checked against the release's SHA-256. Closing the mirror window and the SteamVR helper, then opening the installer...";
            if (MirrorWindowControl.IsRunning()) MirrorWindowControl.Close();
            MirrorLive.StopHelper();
            await Task.Delay(500);
            if (!UpdateChecker.StartInstaller(path))
            {
                UpdateDetail.Text = $"Windows Installer did not start. The checked installer is in your Downloads folder: {name}. Open it from there.";
                return;
            }
            Close();
        }
        catch (Exception error)
        {
            UpdateDetail.Text = "The download failed: " + error.Message + " The app installed nothing. View release still works.";
            AppLog.Write("Update download failed", error);
        }
        finally
        {
            _updating = false;
            UpdateInstallButton.IsEnabled = UpdateSkipButton.IsEnabled = UpdateLaterButton.IsEnabled = true;
        }
    }

    private static void OpenInBrowser(string url)
    {
        // Only ever this project's own pages on github.com.
        if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { /* no browser: nothing to do */ }
    }

    private void OnViewUpdate(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate != null) OpenInBrowser(_availableUpdate.Url);
    }

    private void OnSkipUpdate(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate != null)
        {
            _appSettings.SkippedVersion = _availableUpdate.Version.ToString(3);
            _appSettings.Save();
        }
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    private void OnDismissUpdate(object sender, RoutedEventArgs e) => UpdateBanner.Visibility = Visibility.Collapsed;

    private void OnUpdatePreferenceChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        _appSettings.CheckForUpdates = CheckUpdatesBox.IsChecked == true;
        _appSettings.IncludeBetas = IncludeBetasBox.IsChecked == true;
        _appSettings.Save();
    }

    private async void OnCheckNow(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(userAsked: true);

    private void OnOpenReleases(object sender, RoutedEventArgs e) => OpenInBrowser(UpdateChecker.ReleasesPage);
}