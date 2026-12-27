using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenDownloadManager.Services;

namespace OpenDownloadManager.Views;

/// <summary>
/// A small fixed-width window whose height follows its content: Mica, the app's icon and theme,
/// centred a little above the middle of the screen. Its title bar is drawn here so it can show the
/// one-colour glyph that follows light and dark; the taskbar and Alt+Tab keep the colour app icon.
/// </summary>
public abstract class ToolWindow : Window
{
    private readonly Image _glyph = new() { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>The window's width in view pixels; on screen it grows with the display's scale.</summary>
    private readonly int _width;
    private double _scale;

    /// <param name="width">In view pixels: 600 is 600 real pixels at 100%, 900 at 150%.</param>
    protected ToolWindow(string title, int width)
    {
        _width = width;
        Title = title;
        SystemBackdrop = Appearance.Backdrop();
        AppWindow.SetIcon(AppPaths.IconPath);
        SetScale(WindowScale.Of(this));
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsResizable = false;
            p.IsMaximizable = false;
        }
    }

    /// <summary>Call once the content is set.</summary>
    protected void Ready()
    {
        // The title bar: glyph and title over the window's own content; Windows keeps the caption buttons.
        if (Content is UIElement body)
        {
            // Windows 11's layout: glyph 16 px in from the left, the title 16 px after it, both centred
            // in the caption buttons' height (set once the scale is known).
            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 16,
                Height = 32,
                Padding = new Thickness(16, 0, 0, 0),
                Children =
                {
                    _glyph,
                    new TextBlock { Text = Title, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center },
                },
            };
            bar.Loaded += (_, _) =>
            {
                var h = AppWindow.TitleBar.Height;
                if (h > 0 && bar.XamlRoot is { } xr) bar.Height = h / xr.RasterizationScale;
            };
            var frame = new Grid { RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() } };
            Content = null;
            Grid.SetRow((FrameworkElement)body, 1);
            frame.Children.Add(bar);
            frame.Children.Add(body);
            Content = frame;
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(bar);
            ShowGlyph();
            _glyph.Loaded += (_, _) => { ShowGlyph(); _glyph.XamlRoot.Changed += (_, _) => ShowGlyph(); };
            ThemeColors.Changed += ShowGlyph;
            Closed += (_, _) => ThemeColors.Changed -= ShowGlyph;
        }
        ViewSettings.Current.Track(this);
        Appearance.Track(this);
        // Fit once laid out: the first pass sizes the window, the second (after layout) knows how much
        // of it the title bar covers.
        if (Content is FrameworkElement root) root.Loaded += (_, _) =>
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
            CenterOnScreen();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { FitHeight(); CenterOnScreen(); });
        };
        CenterOnScreen();
    }

    /// <summary>The white glyph on a dark window, the dark one on a light window.</summary>
    /// <summary>The chosen app icon, full colour without its tile, sharp at the window's scale.</summary>
    private void ShowGlyph() => IconFrames.Show(_glyph, 16);

    /// <summary>Gives the window its width at this scale; FitHeight then sets the height. False if it had it already.</summary>
    private bool SetScale(double scale)
    {
        if (scale <= 0 || Math.Abs(scale - _scale) < 0.001) return false;
        _scale = scale;
        _asked = _extra = 0;   // the hidden caption's height changes with the scale: FitHeight learns it again
        AppWindow.Resize(new Windows.Graphics.SizeInt32(WindowScale.Pixels(_width, scale), WindowScale.Pixels(400, scale)));
        return true;
    }

    protected void FitHeight()
    {
        if (Content is not FrameworkElement root || root.XamlRoot is null) return;
        var scale = root.XamlRoot.RasterizationScale;
        var width = AppWindow.ClientSize.Width / scale;
        root.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
        var height = (int)Math.Ceiling(root.DesiredSize.Height * scale);
        // With the content drawn under the title bar, Windows still adds the hidden caption to the
        // height ResizeClient is given. Learn that from the last resize and ask for that much less,
        // so the content ends at the window's bottom edge.
        if (_asked > 0 && AppWindow.ClientSize.Height != _asked) _extra = AppWindow.ClientSize.Height - _asked;
        if (height > 0 && height != AppWindow.ClientSize.Height)
        {
            _asked = height - _extra;
            AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(AppWindow.ClientSize.Width, _asked));
        }
    }

    private int _asked, _extra;

    private void CenterOnScreen()
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var size = AppWindow.Size;
        AppWindow.Move(new Windows.Graphics.PointInt32(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 3));
    }

    public void ShowOnTop()
    {
        Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
