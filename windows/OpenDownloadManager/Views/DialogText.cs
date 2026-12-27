using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenDownloadManager.Services;
using Windows.Foundation;

namespace OpenDownloadManager.Views;

/// <summary>
/// The text of the windows about one download (new, in progress, done), as in Windows' own copy
/// dialog: Segoe UI, a 16 px title, 14 px text and 12 px small print, all in regular weight.
/// </summary>
public static class DialogText
{
    public const double TitleSize = 16;
    /// <summary>"Download complete" and "Download failed": the main thing in their window.</summary>
    public const double OutcomeSize = 20;
    public static readonly FontFamily Font = new("Segoe UI");

    public static TextBlock Text(bool caption = false, bool secondary = false, string text = "") => new()
    {
        Text = text,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        FontFamily = Font,
        Style = ThemedStyles.Text(caption, secondary),
    };

    /// <summary>A path that fits the width: its middle folders give way first, so the drive and the last folder stay.</summary>
    public static string Shorten(string path, double width, TextBlock like)
    {
        var probe = new TextBlock { Style = like.Style, FontSize = like.FontSize, FontFamily = like.FontFamily };
        bool Fits(string s)
        {
            probe.Text = s;
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return probe.DesiredSize.Width <= width;
        }
        if (Fits(path)) return path;
        var parts = path.TrimEnd('\\').Split('\\');
        var last = parts[^1];
        for (var keep = parts.Length - 2; keep >= 1; keep--)
        {
            var s = string.Join('\\', parts[..keep]) + "\\…\\" + last;
            if (Fits(s)) return s;
        }
        // Even the last folder is too long: its own middle gives way.
        var lead = parts.Length > 2 ? parts[0] + "\\…\\" : parts.Length == 2 ? parts[0] + "\\" : "";
        for (var n = last.Length / 2; n > 1; n--)
        {
            var s = $"{lead}{last[..n]}…{last[^n..]}";
            if (Fits(s)) return s;
        }
        return lead + "…";
    }
}

/// <summary>The parts the windows that ask about a new download or torrent share, so they look the same.</summary>
public static class AskParts
{
    private const double IconSize = 48;

    /// <summary>
    /// The top: the icon and what is said about it, straight on the window. Icons have empty space
    /// around them; <see cref="AlignIcon"/> takes it off, so the picture itself lines up with what is below.
    /// </summary>
    public static Grid Head(UIElement icon, FrameworkElement names)
    {
        Grid.SetColumn(names, 1);
        return new Grid
        {
            ColumnSpacing = 14,
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(IconSize) }, new ColumnDefinition() },
            Children = { icon, names },
        };
    }

    public static void AlignIcon(Grid head, ImageSource? icon) =>
        head.Margin = new Thickness(-(icon is null ? 10 : IconSize * FileIcons.LeftEdge(icon)), 0, 0, 0);

    /// <summary>The bottom row under a line across the window, as in the progress window.</summary>
    public static Border Footer(FrameworkElement row) => new()
    {
        Child = row,
        Padding = new Thickness(24, 16, 24, 16),
        Margin = new Thickness(0, 20, 0, 0),
        BorderThickness = new Thickness(0, 1, 0, 0),
        Style = ThemedStyles.Get("Border", null, ("BorderBrush", "DividerStrokeColorDefaultBrush")),
    };
}

/// <summary>Buttons side by side that go on to a next line when there is no room, as with large text.</summary>
public sealed partial class WrapRow : Panel
{
    private const double Gap = 6;

    protected override Size MeasureOverride(Size room) => Lay(room.Width, place: false);
    protected override Size ArrangeOverride(Size size) { Lay(size.Width, place: true); return size; }

    private Size Lay(double width, bool place)
    {
        double x = 0, y = 0, line = 0, widest = 0;
        foreach (var child in Children)
        {
            if (!place) child.Measure(new Size(width, double.PositiveInfinity));
            var s = child.DesiredSize;
            if (x > 0 && x + s.Width > width + 0.5) { x = 0; y += line + Gap; line = 0; }
            if (place) child.Arrange(new Rect(x, y, Math.Min(s.Width, width), s.Height));
            x += s.Width; widest = Math.Max(widest, x); x += Gap; line = Math.Max(line, s.Height);
        }
        return new Size(widest, y + line);
    }
}
