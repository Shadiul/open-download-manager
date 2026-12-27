using System.ComponentModel;
using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenDownloadManager.Core;
using OpenDownloadManager.Models;
using OpenDownloadManager.Services;
using Windows.Foundation;

namespace OpenDownloadManager.Views;

/// <summary>
/// One download's window, modelled on the Windows file copy dialog: "54% complete" and a plain
/// progress bar. "More details" swaps the bar for the speed graph drawn across the progress, and
/// adds the name, time and size remaining and a card that opens to show the chunks. Closing the
/// window does not stop the download.
/// </summary>
public sealed partial class DownloadWindow : Window
{
    /// <summary>In view pixels; on screen it grows with the display's scale. Wider only when Windows' text
    /// size makes the chunks' table need it.</summary>
    private int WindowWidth => (int)Math.Max(520, 90 + _columns.Sum() + ColumnGap + 2 * MinGap);
    private double _scale;

    /// <summary>The spacing rhythm: between sections, and inside a section.</summary>
    private const double Section = 16, Inner = 6;

    private readonly CoreClient _core;
    private readonly DownloadItem _item;
    private readonly DispatcherQueueTimer _timer;

    private readonly TextBlock _route = Text(caption: true, secondary: true);
    private readonly TextBlock _headline = new() { FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _pause = IconButton(PauseGlyph, 9, "Pause");
    private readonly Button _cancel = IconButton("\uE711", 11, "Cancel download");
    /// <summary>The simple view's progress; "More details" shows the graph in its place.</summary>
    private readonly ProgressBar _bar = new()
    {
        Minimum = 0,
        Maximum = 1,
        // As thick as the copy dialog's, on a track of the same height instead of the usual hairline.
        MinHeight = BarHeight,
        CornerRadius = Corners(),
        Resources = { ["ProgressBarTrackHeight"] = BarHeight, ["ProgressBarTrackCornerRadius"] = Corners() },
        Style = ThemedStyles.Get("ProgressBar", null, ("Background", "ControlStrokeColorDefaultBrush")),
        Foreground = ProgressGreen,
    };
    private const double BarHeight = 16;
    private readonly StackPanel _graphSection;
    private readonly Canvas _graph = new();
    private readonly Border _graphFrame;

    // In place of the graph while the file is put together.
    private readonly Border _finishingPanel;
    private readonly TextBlock _finishingText = Text(secondary: true);
    /// <summary>The download in progress; the end view (DownloadWindow.End.cs) replaces it once done or failed.</summary>
    private readonly StackPanel _progressBody;
    private readonly TextBlock _speedLabel = Text(caption: true);
    private readonly Grid _facts = new() { ColumnSpacing = 12, RowSpacing = Inner };
    private readonly Dictionary<string, TextBlock> _values = [];
    private readonly Dictionary<string, TextBlock> _labels = [];
    private readonly Button _detailsToggle;
    private readonly FontIcon _detailsChevron = new() { Glyph = "", FontSize = 10 };
    private readonly TextBlock _detailsLabel = new() { Text = "More details" };
    /// <summary>The chunks' card: its title row opens and closes it.</summary>
    private readonly Border _chunksCard;
    private readonly Button _chunksToggle;
    private readonly FontIcon _chunksChevron = new() { FontSize = 10 };
    private readonly StackPanel _details = new() { Visibility = Visibility.Collapsed };
    private readonly Grid _map = new() { Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(12, 4, 16, 6) };
    private readonly StackPanel _parts = new() { Spacing = 6 };
    private readonly TextBlock _connSummary = Text(caption: true, secondary: true);
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Button _open = new() { Content = "Open" };
    private readonly Button _folder = new() { Content = "Show in folder" };
    private readonly Button _close = new() { Content = "Close" };

    /// <summary>Speed samples against progress (0 to 1), for the graph.</summary>
    private readonly List<(double At, double Speed)> _samples = [];

    // The graph animates at about 30 frames a second, easing toward the engine's latest numbers
    // (which arrive four times a second) and growing one pixel at a time.
    private bool _animating;
    private TimeSpan _lastFrame;
    private double _shownProgress, _shownSpeed, _targetProgress, _targetSpeed, _top;
    private int _frame;
    private Rectangle? _doneArea;
    private PathFigure? _areaFigure;
    private LineSegment? _areaClose;
    private Line? _speedLine;
    /// <summary>The grid over the part already downloaded, shown as far as that part goes.</summary>
    private RectangleGeometry? _doneGridClip;
    private readonly TranslateTransform _speedLabelAt = new();
    private JsonArray? _segments;
    /// <summary>Each chunk's position at the last look and its smoothed speed, by where the chunk starts.</summary>
    private Dictionary<long, (long Cursor, double Speed)> _chunkSpeeds = [];
    private long _chunkSpeedsAt;
    private long _total;
    private bool _polling;
    private bool _expanded, _chunksOpen;

    public ulong Id => _item.Id;

    public DownloadWindow(CoreClient core, DownloadItem item)
    {
        _core = core;
        _item = item;
        SystemBackdrop = Appearance.Backdrop();

        // ----- header: route, then "54% complete" with pause and cancel -----
        var headline = new Grid { ColumnSpacing = 47 - IconButtonSize, MinHeight = 34 };
        headline.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headline.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headline.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headline.Children.Add(_headline);
        Grid.SetColumn(_pause, 1);
        Grid.SetColumn(_cancel, 2);
        _cancel.Margin = new Thickness(0, 0, -5, 0); // the cross, not its button, lines up with the graph's edge
        headline.Children.Add(_pause);
        headline.Children.Add(_cancel);

        // ----- the speed graph -----
        _speedLabel.HorizontalAlignment = HorizontalAlignment.Right;
        _speedLabel.VerticalAlignment = VerticalAlignment.Top;
        _speedLabel.Margin = new Thickness(0, 0, 5, 0);
        _speedLabel.RenderTransform = _speedLabelAt;
        // Two hairlines, the outer one stronger.
        _graphFrame = new Border
        {
            Height = GraphHeight,
            BorderThickness = new Thickness(1),
            CornerRadius = Corners(),
            Child = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = Corners(1),
                Child = new Grid { CornerRadius = Corners(2), Children = { _graph, _speedLabel } },
            },
        };
        _graphFrame.SizeChanged += (_, _) => BuildGraph();

        _finishingPanel = new Border
        {
            Height = GraphHeight,
            BorderThickness = new Thickness(1),
            CornerRadius = Corners(),
            Style = CardStyle,
            Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new ProgressRing { IsActive = true, Width = 22, Height = 22 }, _finishingText },
            },
        };

        // ----- facts, label column then value column -----
        _facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        _facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var label in new[] { "Name:", "Time remaining:", "Size remaining:" }) AddFact(label);
        // A torrent comes from many people at once, and in no chunks to show.
        if (item.IsTorrent) foreach (var label in new[] { "People:", "Uploaded:" }) AddFact(label);

        // ----- more details: one bar for the whole file, and a table of its chunks that scrolls past eight -----
        _detailsToggle = QuietButton();
        _detailsToggle.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _detailsChevron, _detailsLabel } };
        _detailsToggle.BorderThickness = new Thickness(0);
        _detailsToggle.Padding = new Thickness(6, 4, 8, 4);
        _detailsToggle.Click += (_, _) => SetExpanded(!_expanded);

        var title = new Grid { ColumnSpacing = 12 };
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _connSummary.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_connSummary, 1);
        Grid.SetColumn(_chunksChevron, 2);
        title.Children.Add(Text(text: "Chunks"));
        title.Children.Add(_connSummary);
        title.Children.Add(_chunksChevron);
        _chunksToggle = QuietButton();
        _chunksToggle.Content = title;
        _chunksToggle.HorizontalAlignment = _chunksToggle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _chunksToggle.BorderThickness = new Thickness(0);
        _chunksToggle.Padding = new Thickness(12, 8, 16, 8);
        _chunksToggle.Click += (_, _) => SetChunksOpen(!_chunksOpen);
        ToolTipService.SetToolTip(_map, "The whole file: each chunk is one connection's part, filled as it arrives");
        _details.Children.Add(_map);
        _details.Children.Add(TableHeader());
        _details.Children.Add(new ScrollViewer { Height = 188, Content = _parts, Padding = new Thickness(12, 8, 16, 8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _chunksCard = new Border
        {
            CornerRadius = Corners(),
            BorderThickness = new Thickness(1),
            Style = CardStyle,
            Child = new StackPanel { Children = { _chunksToggle, _details } },
        };

        // ----- footer: details toggle on the left, buttons on the right -----
        _open.Style = Res<Style>("AccentButtonStyle");
        _open.Click += (_, _) => { if (_item.FilePath is { } p) Shell.Open(p); Close(); };
        _folder.Click += (_, _) => Shell.ShowInFolder(_item.FilePath, _item.SaveDir);
        _close.Click += (_, _) => Close();
        _pause.Click += async (_, _) => await TogglePause();
        _cancel.Click += async (_, _) => await CancelDownload();
        var footer = new Grid { Padding = new Thickness(20, Section, 20, Section) };
        footer.Children.Add(_detailsToggle);
        footer.Children.Add(_buttons);

        // Sections a fixed distance apart, with tighter spacing inside each; the window's height then
        // follows the content (FitHeight), so nothing is left empty at the bottom.
        var body = new StackPanel { Padding = new Thickness(20, 12, 20, Section), Spacing = Section };
        body.Children.Add(new StackPanel { Spacing = 2, Children = { _route, headline } });
        body.Children.Add(_bar);
        _graphSection = new StackPanel { Spacing = Inner, Children = { new Grid { Children = { _graphFrame, _finishingPanel } } } };
        body.Children.Add(_graphSection);
        body.Children.Add(_facts);
        body.Children.Add(_chunksCard);
        // The footer under a line across the whole window, as in the copy dialog.
        var divided = new Border { Child = footer, BorderThickness = new Thickness(0, 1, 0, 0), Style = DividerStyle };
        _progressBody = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Children = { body, divided } };
        var root = new Grid { VerticalAlignment = VerticalAlignment.Top, Children = { _progressBody, BuildEnd() } };
        foreach (var t in new[] { _headline, _detailsLabel, _endTitle, _endSub, _endHint, _fileName, _folderValue, _sourceValue, _afterText }) t.FontFamily = CopyFont;
        foreach (var b in new[] { _open, _folder, _close, _afterButton, _endPrimary, _endSecondary, _endClose }) b.FontFamily = CopyFont;
        root.KeyDown += OnKey;
        Content = root;
        root.Loaded += (_, _) =>
        {
            // Moved to a display with another scale, or the display's scale changed.
            root.XamlRoot.Changed += (_, _) =>
            {
                if (!SetScale(root.XamlRoot.RasterizationScale)) return;
                FitHeight();
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FitHeight);
            };
            SetScale(root.XamlRoot.RasterizationScale);
            FitHeight();
        };

        AppWindow.SetIcon(AppPaths.IconPath);
        SetScale(WindowScale.Of(this));
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsResizable = false;
            p.IsMaximizable = false;
        }
        CenterOnScreen();
        ViewSettings.Current.Track(this);
        Appearance.Track(this);

        _item.PropertyChanged += OnItemChanged;
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(700);
        _timer.Tick += async (_, _) => await Poll();

        ThemeColors.Changed += OnThemeChanged;
        AfterDownload.ExtractChanged += OnExtractChanged;
        Closed += (_, _) =>
        {
            ThemeColors.Changed -= OnThemeChanged;
            AfterDownload.ExtractChanged -= OnExtractChanged;
            _timer.Stop();
            StopAnimation();
            _item.PropertyChanged -= OnItemChanged;
        };
        Refresh();
    }

    /// <summary>The graph starts with what was recorded while it was not on screen.</summary>
    private void LoadHistory()
    {
        var history = SpeedHistory.Get(_item.Id);
        if (history.Count == 0 || _item.TotalSize is not > 0) return;
        _samples.Clear();
        _samples.AddRange(history);
        _top = 0;
        _shownProgress = Math.Min(_samples[^1].At, _item.Downloaded / (double)_item.TotalSize.Value);
        _shownSpeed = _targetSpeed;
    }

    private void OnThemeChanged()
    {
        BuildGraph();
        DrawMap();
        PaintBadge();
    }

    private static T Res<T>(string key) where T : class => (T)Application.Current.Resources[key];

    private static Style TextStyle(bool caption, bool secondary) => ThemedStyles.Text(caption, secondary);
    private static Style CardStyle => ThemedStyles.Card(secondary: true);
    private static Style TrackStyle => ThemedStyles.Get("Grid", null, ("Background", "ControlStrokeColorDefaultBrush"));
    private static Style MapStyle => ThemedStyles.Get("Border", null, ("Background", "ControlStrokeColorDefaultBrush"));

    // The copy dialog's own graph, measured on Windows 11: 80 pixels tall, a 10 by 5 grid, and its greens.
    // The dialog has no dark version to match, so the dark shades keep the same steps on a dark ground.
    private const double GraphHeight = 80;
    private static Windows.UI.Color Shade(int light, int dark)
    {
        var c = ThemeColors.IsDark ? dark : light;
        return Windows.UI.Color.FromArgb(255, (byte)(c >> 16), (byte)(c >> 8), (byte)c);
    }
    private static Brush ProgressGreen => ThemeColors.Brush(() => Shade(0x06B025, 0x06B025), "copy-green");
    /// <summary>The chunks' bar: the same green, quieter than the graph above it. The table below has the numbers.</summary>
    private static Brush ChunkGreen => ThemeColors.Brush(() => Shade(0x6CC47F, 0x5E9E63), "chunk-green");

    /// <summary>The corners WinUI gives its buttons, so the graph and the bars match them; less inside a frame.</summary>
    private static CornerRadius Corners(double inside = 0) =>
        new(Math.Max(0, ((CornerRadius)Application.Current.Resources["ControlCornerRadius"]).TopLeft - inside));

    private static Style DividerStyle => ThemedStyles.Get("Border", null, ("BorderBrush", "DividerStrokeColorDefaultBrush"));

    /// <summary>The copy dialog's font; the rest of the app uses Segoe UI Variable. Set on each text, as their styles name a font.</summary>
    private static readonly FontFamily CopyFont = new("Segoe UI");

    private static TextBlock Text(bool caption = false, bool secondary = false, string text = "") => new()
    {
        Text = text,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        FontFamily = CopyFont,
        Style = TextStyle(caption, secondary),
    };

    private const double IconButtonSize = 28;
    private const string PauseGlyph = "\uF8AE", ResumeGlyph = "\uF5B0";

    /// <summary>A small button around one of Windows' own icons.</summary>
    private static Button IconButton(string glyph, double size, string tip)
    {
        var b = QuietButton();
        b.Content = new FontIcon { Glyph = glyph, FontSize = size, IsTextScaleFactorEnabled = false };
        b.Width = b.Height = IconButtonSize;
        b.Padding = new Thickness(0);
        ToolTipService.SetToolTip(b, tip);
        AutomationProperties(b, tip);
        return b;
    }

    /// <summary>WinUI's button without a fill until the pointer is on it. In high contrast it is the standard one.</summary>
    private static Button QuietButton()
    {
        // Fluent's subtle fills by value: a resource looked up here would follow Windows' theme, not the window's.
        static string Quiet(string hover, string pressed, string off) => string.Concat(new[]
        {
            ("Background", "Transparent"), ("BackgroundPointerOver", hover), ("BackgroundPressed", pressed), ("BackgroundDisabled", "Transparent"),
            ("BorderBrush", "Transparent"), ("BorderBrushPointerOver", "Transparent"), ("BorderBrushPressed", "Transparent"), ("BorderBrushDisabled", "Transparent"),
            ("ForegroundDisabled", off),
        }.Select(b => $"<SolidColorBrush x:Key=\"Button{b.Item1}\" Color=\"{b.Item2}\"/>"));
        return (Button)XamlReader.Load($"""
            <Button xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Button.Resources><ResourceDictionary><ResourceDictionary.ThemeDictionaries>
                <ResourceDictionary x:Key="Light">{Quiet("#09000000", "#06000000", "#5C000000")}</ResourceDictionary>
                <ResourceDictionary x:Key="Dark">{Quiet("#0FFFFFFF", "#0AFFFFFF", "#5DFFFFFF")}</ResourceDictionary>
                <ResourceDictionary x:Key="HighContrast"/>
              </ResourceDictionary.ThemeDictionaries></ResourceDictionary></Button.Resources>
            </Button>
            """);
    }

    private static void AutomationProperties(Button b, string name) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);

    private void AddFact(string label)
    {
        var row = _facts.RowDefinitions.Count;
        _facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var l = Text(secondary: true, text: label);
        var v = Text();
        Grid.SetRow(l, row);
        Grid.SetRow(v, row);
        Grid.SetColumn(v, 1);
        _facts.Children.Add(l);
        _facts.Children.Add(v);
        _values[label] = v;
        _labels[label] = l;
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Update() raises many properties at once; refresh on the last one it raises.
        if (e.PropertyName == nameof(DownloadItem.StateGlyph)) Refresh();
    }

    private void Refresh()
    {
        var i = _item;
        var done = i.IsCompleted;
        var folder = string.IsNullOrEmpty(i.SaveDir) ? "" : System.IO.Path.GetFileName(i.SaveDir.TrimEnd('\\', '/'));
        var host = Uri.TryCreate(i.Url, UriKind.Absolute, out var u) ? u.Host : "";
        _route.Text = i.IsTorrent ? $"Downloading a torrent to {folder}" : done ? $"Downloaded from {host} to {folder}" : $"Downloading from {host} to {folder}";
        ToolTipService.SetToolTip(_route, $"{i.Url}\n{i.FilePath ?? i.SaveDir}");

        var percent = i.TotalSize is > 0 || done ? $"{i.Progress:0}% complete" : $"{Format.Bytes(i.Downloaded)} downloaded";
        _headline.Text = done ? "Download complete"
            : i.IsFailed ? (i.LinkExpired ? "Link expired" : "Download failed")
            : i.State == "paused" ? $"Paused – {percent}"
            : i.State is "queued" ? "Waiting in the queue"
            : i.State == "connecting" ? "Connecting…"
            : i.IsFinishing ? "Finishing…"
            : percent;
        Title = done ? $"Done – {i.DisplayName}"
            : i.IsFinishing ? $"Finishing – {i.DisplayName}"
            : i.IsFailed ? $"Failed – {i.DisplayName}"
            : $"{(i.TotalSize is > 0 ? $"{i.Progress:0}% complete" : "Downloading")} – {i.DisplayName}";

        _values["Name:"].Text = i.DisplayName;
        ToolTipService.SetToolTip(_values["Name:"], i.DisplayName);
        _values["Time remaining:"].Text = done ? (i.SaveDir ?? "") : i.IsFailed ? "—" : i.TimeLeftText is { Length: > 0 } t ? $"About {t}" : "Calculating…";
        _values["Size remaining:"].Text = done ? host
            : i.TotalSize is > 0
            ? $"{Format.Bytes(Math.Max(0, i.TotalSize.Value - i.Downloaded))} ({Format.Bytes(i.TotalSize.Value)})"
            : i.Downloaded > 0 ? $"Unknown ({Format.Bytes(i.Downloaded)} so far)" : "Unknown";
        if (i.IsTorrent)
        {
            _values["People:"].Text = i.State != "downloading" ? "\u2014" : i.Connections == 0 ? "Looking for people who have it\u2026" : $"Connected to {i.PeersText}";
            _values["Uploaded:"].Text = Format.Bytes(i.Uploaded) + (i.UploadSpeed > 0 ? $" ({Format.Speed(i.UploadSpeed)})" : "");
        }
        _labels["Size remaining:"].Text = done ? "From:" : "Size remaining:";
        ToolTipService.SetToolTip(_values["Size remaining:"], done ? i.Url : null);
        // A failed download shows what went wrong where the time would be; a finished one, its folder.
        var failed = i.IsFailed && i.Error is not null;
        _labels["Time remaining:"].Text = failed ? "Problem:" : done ? "Saved to:" : "Time remaining:";
        if (failed) _values["Time remaining:"].Foreground = i.StatusBrush;
        else _values["Time remaining:"].ClearValue(TextBlock.ForegroundProperty);
        if (failed) _values["Time remaining:"].Text = i.Error!;
        ToolTipService.SetToolTip(_values["Time remaining:"], failed ? i.Error : done ? i.FilePath : null);
        // Done, the route line would only repeat the rows below.
        _route.Visibility = done ? Visibility.Collapsed : Visibility.Visible;

        _pause.Visibility = done || i.IsFinishing ? Visibility.Collapsed : Visibility.Visible;

        // The graph gives way to what is happening now: putting the file together, then done.
        _finishingText.Text = i.Kind == "video" ? "Putting the video together…" : "Saving the file…";
        _finishingPanel.Visibility = i.IsFinishing ? Visibility.Visible : Visibility.Collapsed;
        _graphFrame.Visibility = done || i.IsFinishing ? Visibility.Collapsed : Visibility.Visible;
        _cancel.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
        ((FontIcon)_pause.Content).Glyph = i.CanResume ? ResumeGlyph : PauseGlyph;
        ToolTipService.SetToolTip(_pause, i.CanResume ? "Resume" : "Pause");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_pause, i.CanResume ? "Resume" : "Pause");

        _buttons.Children.Clear();
        if (done)
        {
            _buttons.Children.Add(_open);
            _buttons.Children.Add(_folder);
        }
        _buttons.Children.Add(_close);
        _close.Content = done ? "Close" : "Hide";
        ToolTipService.SetToolTip(_close, done ? null : "Close this window; the download carries on");
        _detailsToggle.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
        if (done && _expanded) SetExpanded(false);

        // The simple bar: running along while there is no number to show.
        _bar.IsIndeterminate = i.IsFinishing || i.State == "connecting" || (i.State == "downloading" && i.TotalSize is not > 0);
        _bar.ShowPaused = i.State == "paused";
        _bar.Value = i.TotalSize is > 0 ? i.Downloaded / (double)i.TotalSize.Value : 0;
        ShowSections();

        // The graph eases toward these on its own timer.
        if (done) _targetProgress = 1;
        else if (i.TotalSize is > 0) _targetProgress = i.Downloaded / (double)i.TotalSize.Value;
        _targetSpeed = i.State == "downloading" ? i.Speed : 0;
        if (_targetProgress + 0.01 < _shownProgress)
        {
            // The download started over: so does the graph.
            _samples.Clear();
            _shownProgress = 0;
            BuildGraph();
        }
        if (i.State == "downloading" || Math.Abs(_targetProgress - _shownProgress) > 0.0005) StartAnimation();
        if (done)
        {
            _timer?.Stop();
            MarkPartsDone();
        }

        // Finished or failed: the end view takes the window's place; back to progress on a retry.
        var ended = done || i.IsFailed;
        var wasEnded = _endBody.Visibility == Visibility.Visible;
        if (ended) ShowEnd(animate: !wasEnded);
        _endBody.Visibility = ended ? Visibility.Visible : Visibility.Collapsed;
        _progressBody.Visibility = ended ? Visibility.Collapsed : Visibility.Visible;
        if (ended != wasEnded) FitHeight();
    }

    // ----- the speed graph -----

    /// <summary>The room inside the graph's two hairlines.</summary>
    private (double W, double H) PlotSize => (_graphFrame.ActualWidth - 4, _graphFrame.ActualHeight - 4);

    /// <summary>
    /// Creates the graph's shapes, back to front: the grid, the part already downloaded with its own
    /// grid, the speed as a solid area, and a line at the current speed. Animate() then changes them
    /// in place.
    /// </summary>
    private void BuildGraph()
    {
        _graph.Children.Clear();
        var (w, h) = PlotSize;
        if (w <= 0 || h <= 0) return;
        static SolidColorBrush Solid(int light, int dark) => new(Shade(light, dark));
        _graphFrame.BorderBrush = Solid(0xBCBCBC, 0x5C5C5C);
        var inner = (Border)_graphFrame.Child;
        inner.BorderBrush = Solid(0xE6E6E6, 0x333333);
        inner.Background = Solid(0xFFFFFF, 0x1F1F1F);

        Canvas GridLines(Brush brush)
        {
            var lines = new Canvas();
            // On half pixels, so each line is exactly one pixel.
            for (var k = 1; k < 10; k++)
            {
                var x = Math.Floor(w * k / 10) + 0.5;
                lines.Children.Add(new Line { X1 = x, X2 = x, Y1 = 0, Y2 = h, Stroke = brush, StrokeThickness = 1 });
            }
            for (var k = 1; k < 5; k++)
            {
                var y = Math.Floor(h * k / 5) + 0.5;
                lines.Children.Add(new Line { X1 = 0, X2 = w, Y1 = y, Y2 = y, Stroke = brush, StrokeThickness = 1 });
            }
            return lines;
        }

        _graph.Children.Add(GridLines(Solid(0xE6E6E6, 0x2E2E2E)));
        _doneArea = new Rectangle { Height = h, Width = w * _shownProgress, Fill = Solid(0xA7E591, 0x1D4A25) };
        _graph.Children.Add(_doneArea);
        var doneGrid = GridLines(Solid(0x8EDD7B, 0x2A6335));
        doneGrid.Clip = _doneGridClip = new RectangleGeometry();
        _graph.Children.Add(doneGrid);
        _areaFigure = new PathFigure { IsClosed = true };
        _graph.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = new PathGeometry { Figures = { _areaFigure } },
            Fill = ProgressGreen,
        });
        _speedLine = new Line { X1 = 0, X2 = w, Stroke = Solid(0x000000, 0xFFFFFF), StrokeThickness = 1, Opacity = 0 };
        _graph.Children.Add(_speedLine);
        Replot();
        Animate(0);
    }

    // The graph draws on the display's frame clock (60 frames a second on most screens).
    private void StartAnimation()
    {
        if (_animating || !_expanded) return;
        _animating = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopAnimation()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, object e)
    {
        var now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.Zero;
        var dt = _lastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - _lastFrame).TotalSeconds, 0, 0.1);
        if (dt <= 0) return; // the same frame reported twice
        _lastFrame = now;
        Animate(dt);
    }

    /// <summary>Plots every sample again, after the size or the speed scale changed.</summary>
    private void Replot()
    {
        if (_areaFigure is null) return;
        var (w, h) = PlotSize;
        _areaFigure.Segments.Clear();
        _areaClose = null;
        if (_samples.Count == 0) return;
        _top = Math.Max(_top, _samples.Max(x => x.Speed) * Headroom);
        // From the left edge, at the first speed known.
        _areaFigure.StartPoint = new Point(0, h);
        _areaFigure.Segments.Add(new LineSegment { Point = PointOf((0, _samples[0].Speed), w, h) });
        foreach (var sample in _samples)
        {
            var pt = PointOf(sample, w, h);
            _areaFigure.Segments.Add(new LineSegment { Point = pt });
        }
        _areaClose = new LineSegment { Point = new Point(_samples[^1].At * w, h) };
        _areaFigure.Segments.Add(_areaClose);
    }

    /// <summary>The scale's top against the highest speed: a steady download runs half way up, as in the copy dialog.</summary>
    private const double Headroom = 2;

    private Point PointOf((double At, double Speed) sample, double w, double h) =>
        new(sample.At * w, h - (_top > 0 ? sample.Speed / _top * h : 0));

    /// <summary>One frame: ease toward the latest numbers and grow the line by whole pixels.</summary>
    private void Animate(double dt)
    {
        var (w, h) = PlotSize;
        if (w <= 0 || h <= 0 || _doneArea is null || _areaFigure is null || _speedLine is null || _doneGridClip is null) return;
        _frame++;

        // Without a known size, the graph creeps forward while bytes arrive.
        if (_item.TotalSize is not > 0 && _targetSpeed > 0) _targetProgress = Math.Min(0.98, _targetProgress + 0.018 * dt);
        // Exponential easing by elapsed time: the same feel at any frame rate.
        var ease = dt <= 0 ? 1 : 1 - Math.Exp(-dt / 0.14);
        _shownProgress += (_targetProgress - _shownProgress) * ease;
        _shownSpeed += (_targetSpeed - _shownSpeed) * ease;
        if (Math.Abs(_targetProgress - _shownProgress) < 0.0002) _shownProgress = _targetProgress;

        if (_targetSpeed > 0 && (_samples.Count == 0 || (_shownProgress - _samples[^1].At) * w >= 1))
        {
            var sample = (_shownProgress, _shownSpeed);
            _samples.Add(sample);
            if (_shownSpeed * 1.1 > _top || _samples.Count == 1)
            {
                // A new peak: widen the scale with headroom and replot.
                _top = _shownSpeed * Headroom;
                Replot();
            }
            else
            {
                var pt = PointOf(sample, w, h);
                if (_areaFigure.Segments.Count == 0) _areaFigure.StartPoint = new Point(pt.X, h);
                if (_areaClose is not null) _areaFigure.Segments.Remove(_areaClose);
                _areaFigure.Segments.Add(new LineSegment { Point = pt });
                _areaClose = new LineSegment { Point = new Point(pt.X, h) };
                _areaFigure.Segments.Add(_areaClose);
            }
        }

        _doneArea.Width = Math.Max(0, w * _shownProgress);
        _doneGridClip.Rect = new Rect(0, 0, _doneArea.Width, h);
        if (_shownSpeed > 1 && _top > 0)
        {
            var y = h - Math.Min(1, _shownSpeed / _top) * h;
            _speedLine.Y1 = _speedLine.Y2 = Math.Floor(y) + 0.5;
            _speedLine.Opacity = 1;
            // The speed stands on its line, inside the graph.
            _speedLabelAt.Y = Math.Max(0, Math.Floor(y) - _speedLabel.ActualHeight - 1);
        }
        else
        {
            _speedLine.Opacity = 0;
        }

        // The number changes a few times a second, so it stays readable.
        if (_frame % 12 == 0 || _targetSpeed == 0)
            _speedLabel.Text = _targetSpeed > 0 ? $"Speed: {Format.Speed((long)_shownSpeed)}" : " ";

        var settled = _targetSpeed == 0 && Math.Abs(_targetProgress - _shownProgress) < 0.0002 && _shownSpeed < 1;
        if (settled) StopAnimation();
    }

    // ----- more details -----

    /// <summary>Gives the window its width at this scale; FitHeight then sets the height. False if it had it already.</summary>
    private bool SetScale(double scale)
    {
        if (scale <= 0 || Math.Abs(scale - _scale) < 0.001) return false;
        _scale = scale;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(WindowScale.Pixels(WindowWidth, scale), WindowScale.Pixels(400, scale)));
        return true;
    }

    /// <summary>Makes the window exactly as tall as its content.</summary>
    private void FitHeight()
    {
        if (Content is not FrameworkElement root || root.XamlRoot is null) return;
        var scale = root.XamlRoot.RasterizationScale;
        var width = AppWindow.ClientSize.Width / scale;
        root.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
        var height = (int)Math.Ceiling(root.DesiredSize.Height * scale);
        if (height > 0 && height != AppWindow.ClientSize.Height)
            AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(AppWindow.ClientSize.Width, height));
    }

    /// <summary>The bar alone; or the graph and facts, and the chunks once opened (a video or a torrent comes in no chunks to show).</summary>
    private void ShowSections()
    {
        var chunks = _item.Kind == "http";
        _bar.Visibility = _expanded ? Visibility.Collapsed : Visibility.Visible;
        _graphSection.Visibility = _facts.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        _chunksCard.Visibility = _expanded && chunks ? Visibility.Visible : Visibility.Collapsed;
        _details.Visibility = _chunksOpen ? Visibility.Visible : Visibility.Collapsed;
        _detailsChevron.Glyph = Chevron(_expanded);
        _detailsLabel.Text = _expanded ? "Fewer details" : "More details";
        AutomationProperties(_detailsToggle, _detailsLabel.Text);
        _chunksChevron.Glyph = Chevron(_chunksOpen);
        AutomationProperties(_chunksToggle, _chunksOpen ? "Hide chunks" : "Show chunks");
    }

    private static string Chevron(bool open) => open ? "\uE70E" : "\uE70D";

    private void SetExpanded(bool expanded)
    {
        _expanded = expanded;
        // Always one step at a time: the graph first, the chunks only when asked for.
        SetChunksOpen(false);
        if (expanded)
        {
            LoadHistory();
            BuildGraph();
            StartAnimation();
            // Also while the card is closed: its title says how many chunks are active.
            _chunkSpeeds.Clear();
            _ = Poll();
            _timer.Start();
        }
        else
        {
            StopAnimation();
            _timer.Stop();
        }
    }

    private void SetChunksOpen(bool open)
    {
        _chunksOpen = open;
        ShowSections();
        FitHeight();
    }

    private async Task Poll()
    {
        if (_polling || !_expanded || _item.IsTorrent) return;
        _polling = true;
        try
        {
            var reply = await _core.CallAsync(new { type = "details", id = _item.Id });
            if (reply["ok"]?.GetValue<bool>() != true) return;
            _segments = reply["segments"] as JsonArray;
            _total = reply["total"] is JsonValue t && t.TryGetValue<long>(out var n) ? n : 0;
            MeasureChunks();
            DrawMap();
            DrawParts();
        }
        finally
        {
            _polling = false;
        }
    }

    /// <summary>
    /// The whole file as one bar, rounded only at its ends: each connection's part at true scale,
    /// filled as far as it has arrived.
    /// </summary>
    private void DrawMap()
    {
        _map.Children.Clear();
        _map.ColumnDefinitions.Clear();
        if (_segments is null || _total <= 0) return;
        var col = 0;
        foreach (var s in _segments.OfType<JsonObject>().OrderBy(s => s["start"]!.GetValue<long>()))
        {
            long start = s["start"]!.GetValue<long>(), cursor = s["cursor"]!.GetValue<long>(), end = s["end"]!.GetValue<long>();
            if (end <= start) continue;
            _map.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(end - start, GridUnitType.Star) });
            var chunk = Bar(cursor - start, end - cursor, radius: 0);
            Grid.SetColumn(chunk, col++);
            _map.Children.Add(chunk);
        }
    }

    /// <summary>A rounded track, filled in a quiet green for <paramref name="done"/> of done + left.</summary>
    private static Grid Bar(long done, long left, double radius)
    {
        var bar = new Grid { CornerRadius = new CornerRadius(radius), Style = TrackStyle };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, done), GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, left), GridUnitType.Star) });
        bar.Children.Add(new Border { Background = ChunkGreen, CornerRadius = new CornerRadius(radius) });
        return bar;
    }

    /// <summary>Each chunk's speed from how far it got since the last look, evened out a little.</summary>
    private void MeasureChunks()
    {
        var now = Environment.TickCount64;
        var seconds = (now - _chunkSpeedsAt) / 1000.0;
        _chunkSpeedsAt = now;
        var next = new Dictionary<long, (long, double)>();
        foreach (var s in _segments?.OfType<JsonObject>() ?? [])
        {
            long start = s["start"]!.GetValue<long>(), cursor = s["cursor"]!.GetValue<long>();
            var speed = -1.0;   // not known until the second look
            if (_chunkSpeeds.TryGetValue(start, out var last) && seconds > 0)
            {
                speed = Math.Max(0, cursor - last.Cursor) / seconds;
                if (last.Speed >= 0) speed = (speed + last.Speed) / 2;
            }
            next[start] = (cursor, speed);
        }
        _chunkSpeeds = next;
    }

    /// <summary>One table row per chunk: its number, how much of it has arrived, the percentage, and its speed.</summary>
    private void DrawParts()
    {
        var segs = _segments?.OfType<JsonObject>().OrderBy(s => s["start"]!.GetValue<long>()).ToList() ?? [];
        while (_parts.Children.Count > segs.Count) _parts.Children.RemoveAt(_parts.Children.Count - 1);
        if (segs.Count == 0)
        {
            _connSummary.Text = "";
            if (_parts.Children.Count == 0) _parts.Children.Add(Text(caption: true, secondary: true, text: "Shown while the download runs."));
            return;
        }
        var finished = 0;
        for (var k = 0; k < segs.Count; k++)
        {
            long start = segs[k]["start"]!.GetValue<long>(), cursor = segs[k]["cursor"]!.GetValue<long>(), end = segs[k]["end"]!.GetValue<long>();
            var size = Math.Max(1, end - start);
            var done = cursor >= end;
            if (done) finished++;
            if (k >= _parts.Children.Count || _parts.Children[k] is not Grid { Tag: "part" })
            {
                if (k < _parts.Children.Count) _parts.Children.RemoveAt(k);
                _parts.Children.Insert(k, PartRow());
            }
            var row = (Grid)_parts.Children[k];
            var percent = done ? 100 : (int)Math.Min(99, (cursor - start) * 100.0 / size);
            ((TextBlock)row.Children[0]).Text = $"{k + 1}";
            ((TextBlock)row.Children[1]).Text = $"{Format.Bytes(cursor - start)} / {Format.Bytes(size)}";
            ((TextBlock)row.Children[2]).Text = $"{percent}%";
            ((TextBlock)row.Children[3]).Text = done ? "Done"
                : _item.State == "downloading" && _chunkSpeeds.TryGetValue(start, out var at) && at.Speed >= 0 ? $"{Format.Bytes((long)at.Speed)}/s"
                : "–";
        }
        var running = segs.Count - finished;
        _connSummary.Text = running > 0 ? $"{running} active · {finished} done" : $"All {segs.Count} done";
    }

    /// <summary>At the end every connection's range is complete; the engine no longer reports them.</summary>
    private void MarkPartsDone()
    {
        if (_segments is null) return;
        foreach (var s in _segments.OfType<JsonObject>()) s["cursor"] = s["end"]!.GetValue<long>();
        DrawMap();
        DrawParts();
    }

    private const double ColumnGap = 16, MinGap = 12;

    /// <summary>How wide each column of the chunks' table must be for its longest text, at Windows' text size.</summary>
    private readonly double[] _columns = [.. new[]
    {
        new[] { "Chunk", "32" }, ["Downloaded", "1,023.9 MB / 1,023.9 MB"], ["Percent", "100%"], ["Speed", "1,023.9 MB/s"],
    }.Select(texts => texts.Max(WidthOf))];

    private static double WidthOf(string text)
    {
        var probe = Text(caption: true, text: text);
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(probe, FontNumeralAlignment.Tabular);
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Ceiling(probe.DesiredSize.Width);
    }

    /// <summary>
    /// The chunk table's columns, the same in its header and every row: the number only as wide as it
    /// needs, the room left over shared evenly between the others, the speed at the table's edge.
    /// </summary>
    private Grid TableRow(params TextBlock[] cells)
    {
        var row = new Grid();
        GridLength[] widths = [new(_columns[0] + ColumnGap), new(_columns[1]), new(1, GridUnitType.Star), new(_columns[2]), new(1, GridUnitType.Star), new(_columns[3])];
        foreach (var width in widths) row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        int[] at = [0, 1, 3, 5];
        for (var k = 0; k < cells.Length; k++)
        {
            // Digits of one width, so nothing shifts as the numbers change.
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(cells[k], FontNumeralAlignment.Tabular);
            Grid.SetColumn(cells[k], at[k]);
            row.Children.Add(cells[k]);
        }
        cells[^1].HorizontalAlignment = HorizontalAlignment.Right;
        return row;
    }

    private Border TableHeader()
    {
        var header = TableRow([.. new[] { "Chunk", "Downloaded", "Percent", "Speed" }.Select(t => Text(caption: true, secondary: true, text: t))]);
        return new Border { Child = header, Padding = new Thickness(12, 7, 16, 7), BorderThickness = new Thickness(0, 0, 0, 1), Style = DividerStyle };
    }

    private Grid PartRow()
    {
        var row = TableRow(Text(caption: true, secondary: true), Text(caption: true), Text(caption: true), Text(caption: true));
        row.Tag = "part";
        return row;
    }

    // ----- actions -----

    private async Task TogglePause()
    {
        var resume = _item.CanResume;
        await _core.CallAsync(new { type = resume ? "resume" : "pause", id = _item.Id });
    }

    private async Task CancelDownload()
    {
        var dialog = new ContentDialog
        {
            Title = "Cancel this download?",
            Content = "It is removed from the list, and the part already downloaded is deleted.",
            PrimaryButtonText = "Cancel download",
            CloseButtonText = "Keep downloading",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = ((FrameworkElement)Content).ActualTheme,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await _core.CallAsync(new { type = "remove", id = _item.Id, deleteFile = false });
        Close();
    }

    private static int _openCount;

    /// <summary>Centred on screen; several at once step down and right so each stays visible.</summary>
    private void CenterOnScreen()
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var size = AppWindow.Size;
        var step = 32 * (_openCount++ % 6);
        Closed += (_, _) => _openCount = Math.Max(0, _openCount - 1);
        AppWindow.Move(new Windows.Graphics.PointInt32(area.X + (area.Width - size.Width) / 2 + step, area.Y + (area.Height - size.Height) / 2 + step));
    }

    /// <summary>
    /// Brings the window to the front with focus. A double-click in the list finishes after this
    /// runs and would pull the main window back on top, so it is done again once input settles.
    /// </summary>
    public void ShowOnTop()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        Activate();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        // Once the double-click's mouse input has finished, so the list cannot take focus back.
        // A window that is still being created needs a second, later nudge.
        foreach (var delay in new[] { 150, 450 })
        {
            var later = DispatcherQueue.CreateTimer();
            later.Interval = TimeSpan.FromMilliseconds(delay);
            later.IsRepeating = false;
            later.Tick += (_, _) =>
            {
                AppWindow.MoveInZOrderAtTop();
                SetForegroundWindow(hwnd);
                Activate();
            };
            later.Start();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
