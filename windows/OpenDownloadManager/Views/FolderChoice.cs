using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using OpenDownloadManager.Models;
using OpenDownloadManager.Services;
using Windows.Storage.Pickers;

namespace OpenDownloadManager.Views;

/// <summary>
/// "Save in", for the windows that ask about a new download: folder chips, then the path (typed,
/// or filled by a chip) and Browse.
/// </summary>
public sealed partial class FolderChoice : StackPanel
{
    private const int MaxRecent = 5;

    private readonly Window _window;
    private readonly string _baseFolder;
    private readonly bool _categoryFolders;
    private readonly Func<string> _category;
    private readonly WrapRow _chips = new();
    private readonly TextBox _path;
    /// <summary>The path as it reads while it is not being edited: shortened in the middle when it is too long.</summary>
    private readonly TextBlock _shown = DialogText.Text(caption: true, secondary: true);
    private readonly TextBlock _problem = new()
    {
        FontFamily = DialogText.Font,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(6, 0, 4, 4),
        Visibility = Visibility.Collapsed,
        Style = ThemedStyles.Get("TextBlock", "CaptionTextBlockStyle", ("Foreground", "SystemFillColorCriticalBrush")),
    };
    private bool _editing;

    /// <summary>The folder was changed, by the user or by the window.</summary>
    public event Action? Changed;

    /// <param name="baseFolder">The main download folder; categories are folders inside it.</param>
    /// <param name="category">The category of the download as it is named now.</param>
    public FolderChoice(Window window, string baseFolder, bool categoryFolders, Func<string> category)
    {
        _window = window;
        _baseFolder = baseFolder;
        _categoryFolders = categoryFolders;
        _category = category;

        _path = new TextBox
        {
            FontSize = 12,
            FontFamily = DialogText.Font,
            Padding = new Thickness(5, 6, 5, 4),
            MinHeight = 28,
            VerticalAlignment = VerticalAlignment.Center,
            IsSpellCheckEnabled = false,
            Text = DefaultFor(category()),
        };
        // The box's own text shows only while it is edited; until then the shortened one lies over it.
        _path.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _path.Resources["TextControlForegroundPointerOver"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _shown.IsHitTestVisible = false;
        _shown.Margin = new Thickness(6, 0, 6, 0);
        _shown.VerticalAlignment = VerticalAlignment.Center;
        _shown.TextTrimming = TextTrimming.None;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(_shown, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        _path.GotFocus += (_, _) => { _editing = true; ShowPath(); };
        _path.LostFocus += (_, _) => { _editing = false; ShowPath(); };
        _path.SizeChanged += (_, _) => ShowPath();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_path, "Folder");
        foreach (var key in new[] { "TextControlBackground", "TextControlBorderBrush", "TextControlBorderBrushPointerOver" })
            _path.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _path.TextChanged += (_, _) => { ShowChips(); ShowPath(); Changed?.Invoke(); };
        var browse = new Button { Content = "Browse…", FontFamily = DialogText.Font, VerticalAlignment = VerticalAlignment.Center };
        browse.Click += async (_, _) => await PickFolder();
        var pathRow = new Grid { ColumnSpacing = 8 };
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.Children.Add(_path);
        pathRow.Children.Add(_shown);
        Grid.SetColumn(browse, 1);
        pathRow.Children.Add(browse);
        var saveIn = DialogText.Text(caption: true, secondary: true, text: "Save in");
        saveIn.Margin = new Thickness(0, 0, 0, 6);
        Children.Add(saveIn);
        Children.Add(_chips);
        // The recessed fill, as on the progress window's chunks: a quiet place for the path.
        Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 10, 0, 0),
            Style = ThemedStyles.Card(secondary: true),
            Child = new StackPanel { Children = { pathRow, _problem } },
        });
        ShowChips();
        ThemeColors.Changed += ShowChips;
        window.Closed += (_, _) => ThemeColors.Changed -= ShowChips;
    }

    public string Folder
    {
        get => _path.Text.Trim();
        set
        {
            _path.Text = value;
            // Not left to TextChanged: a change made before the window is on screen may not raise it, and the
            // category button would keep the category from before the file's name was known.
            ShowChips();
            ShowPath();
        }
    }

    private void ShowPath()
    {
        _shown.Visibility = _editing ? Visibility.Collapsed : Visibility.Visible;
        var width = _path.ActualWidth - 12;
        _shown.Text = width > 0 ? DialogText.Shorten(Folder, width, _shown) : Folder;
        ToolTipService.SetToolTip(_path, Folder);
    }

    /// <summary>Says under the path what is wrong with it; null takes it away. True if that changed anything.</summary>
    public bool ShowProblem(string? text)
    {
        if ((text ?? "") == _problem.Text) return false;
        _problem.Text = text ?? "";
        _problem.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        return true;
    }

    /// <summary>What is wrong with the folder, or null.</summary>
    public string? Problem =>
        Path.IsPathFullyQualified(Folder) ? null : "Choose a full folder path, like C:\\Users\\you\\Downloads.";

    /// <summary>Where a file of this category goes unless the user picks a folder.</summary>
    public string DefaultFor(string category) => _categoryFolders ? Path.Combine(_baseFolder, category) : _baseFolder;

    public bool IsDefaultFor(string category) => SamePath(Folder, DefaultFor(category));

    private static bool SamePath(string a, string b) =>
        string.Equals(a.Trim().TrimEnd('\\'), b.Trim().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static string Leaf(string path)
    {
        var trimmed = path.Trim().TrimEnd('\\');
        var leaf = Path.GetFileName(trimmed);
        return leaf.Length > 0 ? leaf : path.Trim();
    }

    /// <summary>The chips: the category folder, the main folder, the desktop, and recent folders in a menu.</summary>
    private void ShowChips()
    {
        var current = _path.Text;
        var fixedOnes = new List<(string Path, string Label, string Glyph)>();
        if (_categoryFolders)
        {
            var category = _category();
            fixedOnes.Add((Path.Combine(_baseFolder, category), category, Categories.Glyph(category)));
        }
        fixedOnes.Add((_baseFolder, Leaf(_baseFolder), "\uE896"));
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (desktop.Length > 0 && !fixedOnes.Any(f => SamePath(f.Path, desktop))) fixedOnes.Add((desktop, "Desktop", "\uE7F4"));

        _chips.Children.Clear();
        foreach (var (path, label, glyph) in fixedOnes)
        {
            var chip = Chip(glyph, label, SamePath(current, path), menu: false);
            ToolTipService.SetToolTip(chip, path);
            chip.Click += (_, _) => _path.Text = path;
            _chips.Children.Add(chip);
        }
        // Another folder (typed, browsed or recent) shows as the last chip, which opens the recent list.
        var other = current.Trim().Length > 0 && !fixedOnes.Any(f => SamePath(current, f.Path));
        var recentChip = Chip("\uE81C", other ? Leaf(current) : "Recent", other, menu: true);
        var flyout = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        var recent = (App.Current?.Settings.RecentFolders ?? []).Where(r => !fixedOnes.Any(f => SamePath(r, f.Path))).ToList();
        foreach (var folder in recent)
        {
            var entry = new MenuFlyoutItem { Text = Leaf(folder), Icon = new FontIcon { Glyph = "\uE8B7" } };
            ToolTipService.SetToolTip(entry, folder);
            entry.Click += (_, _) => _path.Text = folder;
            flyout.Items.Add(entry);
        }
        if (recent.Count == 0) flyout.Items.Add(new MenuFlyoutItem { Text = "No recent folders yet", IsEnabled = false });
        flyout.Items.Add(new MenuFlyoutSeparator());
        var browseItem = new MenuFlyoutItem { Text = "Browse…", Icon = new FontIcon { Glyph = "\uED25" } };
        browseItem.Click += async (_, _) => await PickFolder();
        flyout.Items.Add(browseItem);
        recentChip.Flyout = flyout;
        if (other) ToolTipService.SetToolTip(recentChip, current);
        _chips.Children.Add(recentChip);
    }

    private static Button Chip(string glyph, string label, bool on, bool menu)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new TextBlock { Text = label, FontSize = 14, FontFamily = DialogText.Font, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        if (on)
            content.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = ThemeColors.Brush(() => ThemeColors.AccentText, "accentText") });
        if (menu)
            content.Children.Add(new FontIcon { Glyph = "\uE70D", FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 1, 0, 0) });
        var chip = new Button
        {
            Content = content,
            MinHeight = 32,
            Padding = new Thickness(10, 0, 10, 1),
        };
        // The content is icons and text, which screen readers don't read as the button's name.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, !menu ? label : on ? $"{label}, recent folders" : "Recent folders");
        if (on)
        {
            chip.BorderBrush = ThemeColors.Brush(() => ThemeColors.Accent, "accent");
            chip.Background = ThemeColors.Brush(() => ThemeColors.Accent, "accent", 28);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(chip, "Selected");
        }
        return chip;
    }

    private async Task PickFolder()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(_window));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null) _path.Text = folder.Path;
    }

    /// <summary>A folder other than the usual ones goes to the top of the recent list.</summary>
    public void Remember()
    {
        var folder = Folder;
        if (App.Current?.Settings is not { } settings) return;
        if (SamePath(folder, _baseFolder) || SamePath(folder, DefaultFor(_category()))) return;
        settings.RecentFolders.RemoveAll(f => SamePath(f, folder));
        settings.RecentFolders.Insert(0, folder);
        if (settings.RecentFolders.Count > MaxRecent) settings.RecentFolders.RemoveRange(MaxRecent, settings.RecentFolders.Count - MaxRecent);
        try { settings.Save(); } catch (Exception e) { Log.Error("recent folders", e); }
    }
}
