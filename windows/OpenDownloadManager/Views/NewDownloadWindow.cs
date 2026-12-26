using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenDownloadManager.Core;
using OpenDownloadManager.Models;
using OpenDownloadManager.Services;
using Windows.Storage.Pickers;
using Windows.System;

namespace OpenDownloadManager.Views;

/// <summary>
/// The window that pops up when the browser hands over a download: the file as a card with its
/// name to edit (the extension stays), then where it goes, as folder chips and the path. It asks
/// only "this file, this name, this folder?": the download already runs behind it, but the window
/// never says so. Download confirms (a file that already finished moves to the choice), Later keeps
/// it in the list paused, Cancel removes it.
/// </summary>
public sealed class NewDownloadWindow : ToolWindow
{
    private const int MaxRecent = 5;
    private static readonly FontFamily Display = new("Segoe UI Variable Display");

    private readonly CoreClient _core;
    private readonly DownloadItem _item;
    private readonly bool _video;
    private readonly string _baseFolder;
    private readonly bool _categoryFolders;

    private readonly TextBox _name;
    private readonly Border _extChip;
    private readonly TextBlock _extText;
    private readonly TextBlock _meta;
    private readonly Image _icon = new() { Width = 48, Height = 48, Stretch = Stretch.Uniform };
    private readonly FontIcon _glyph = new() { FontSize = 32 };
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly TextBox _path;
    private readonly InfoBar _error = new() { Severity = InfoBarSeverity.Error, IsClosable = false, IsOpen = false, Margin = new Thickness(0, 12, 0, 0) };
    private readonly CheckBox _dontAsk;

    /// <summary>The extension shown as a locked chip; empty for videos and names without one.</summary>
    private string _ext = "";
    /// <summary>The name as the download had it when last shown; a different name is the user's.</summary>
    private string _shownName;
    private string _iconExt = "\0";
    private bool _decided;

    public NewDownloadWindow(CoreClient core, DownloadItem item) : base("New download", 600)
    {
        _core = core;
        _item = item;
        _video = item.Kind == "video";
        _categoryFolders = ((core.Call(new { type = "getSettings" })["settings"] as JsonObject)?["categoryFolders"]?.GetValue<bool>() ?? true);
        _shownName = _video ? item.Title ?? item.FileName : item.FileName;
        // The choice starts from the main folder. The download's folder gains its category once it
        // settles (or after a restart, when the window shows again), so that part comes off.
        var folder = item.SaveDir.TrimEnd('\\');
        _baseFolder = _categoryFolders && Path.GetFileName(folder) is { Length: > 0 } leaf
            && string.Equals(leaf, CategoryOf(_shownName), StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(folder) is { Length: > 0 } parent ? parent : item.SaveDir;

        // ----- the file: icon, name (extension locked beside it), category · size · site -----
        _name = new TextBox
        {
            FontFamily = Display,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(6, 2, 6, 3),
            Margin = new Thickness(-7, 0, 0, 0),
            MinWidth = 40,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsSpellCheckEnabled = false,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_name, "File name");
        // Quiet until hovered or focused: it reads as the card's title.
        foreach (var key in new[] { "TextControlBackground", "TextControlBorderBrush", "TextControlBorderBrushPointerOver" })
            _name.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _extText = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Style = ThemedStyles.Text(caption: true, secondary: true) };
        _extChip = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 7, 2),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Style = ThemedStyles.Get("Border", null, ("Background", "ControlFillColorSecondaryBrush")),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new FontIcon { Glyph = "\uE72E", FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Style = ThemedStyles.Get("FontIcon", null, ("Foreground", "TextFillColorSecondaryBrush")) },
                    _extText,
                },
            },
        };
        ToolTipService.SetToolTip(_extChip, "The file type stays the same");
        var nameRow = new Grid();
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nameRow.Children.Add(_name);
        Grid.SetColumn(_extChip, 1);
        nameRow.Children.Add(_extChip);
        _meta = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, Style = ThemedStyles.Text(caption: true, secondary: true) };
        ToolTipService.SetToolTip(_meta, item.Url);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { nameRow, _meta } };
        // The name box grows with the name, up to what leaves room for the chip.
        void FitName() => _name.MaxWidth = Math.Max(80, names.ActualWidth + 7 - (_extChip.Visibility == Visibility.Visible ? _extChip.ActualWidth + 6 : 0));
        names.SizeChanged += (_, _) => FitName();
        _extChip.SizeChanged += (_, _) => FitName();
        _glyph.Style = ThemedStyles.Get("FontIcon", null, ("Foreground", "TextFillColorSecondaryBrush"));
        var fileGrid = new Grid { ColumnSpacing = 16 };
        fileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        fileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fileGrid.Children.Add(new Grid { Width = 48, Height = 48, Children = { _glyph, _icon } });
        Grid.SetColumn(names, 1);
        fileGrid.Children.Add(names);
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14),
            Style = ThemedStyles.Card(),
            Child = fileGrid,
        };

        // ----- where it goes: folder chips, then the path (typed, or filled by a chip) and Browse -----
        _path = new TextBox
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(-7, 0, 0, 0),
            MinHeight = 28,
            VerticalAlignment = VerticalAlignment.Center,
            IsSpellCheckEnabled = false,
            Text = DefaultFolder(_shownName),
            Style = ThemedStyles.Get("TextBox", "DefaultTextBoxStyle", ("Foreground", "TextFillColorSecondaryBrush")),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_path, "Folder");
        foreach (var key in new[] { "TextControlBackground", "TextControlBorderBrush", "TextControlBorderBrushPointerOver" })
            _path.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _path.TextChanged += (_, _) => { ShowChips(); HideError(); };
        _name.TextChanged += (_, _) => HideError();
        var browse = new Button { Content = "Browse…", MinHeight = 28, Padding = new Thickness(11, 3, 11, 4), VerticalAlignment = VerticalAlignment.Center };
        browse.Click += async (_, _) => await PickFolder();
        var pathRow = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.Children.Add(_path);
        Grid.SetColumn(browse, 1);
        pathRow.Children.Add(browse);
        var where = new StackPanel
        {
            Margin = new Thickness(0, 18, 0, 0),
            Children =
            {
                new TextBlock { Text = "Save in", Margin = new Thickness(0, 0, 0, 6), Style = ThemedStyles.Text(caption: true, secondary: true) },
                _chips,
                pathRow,
            },
        };

        // ----- footer: the option on the left (small), the answers on the right -----
        _dontAsk = new CheckBox { Content = "Always start browser downloads without asking", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(_dontAsk, "You can turn asking back on in Settings");
        var ask = new Viewbox { Height = 26, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Child = _dontAsk };
        var start = new Button { Content = "Download", MinWidth = 88, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var later = new Button { Content = "Later", MinWidth = 72 };
        ToolTipService.SetToolTip(later, "Keep it in the list, paused");
        var cancel = new Button { Content = "Cancel", MinWidth = 72 };
        start.Click += async (_, _) => await Decide(startNow: true);
        later.Click += async (_, _) => await Decide(startNow: false);
        cancel.Click += async (_, _) => await CancelDownload();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { start, later, cancel } };
        var footer = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 20, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(ask);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);

        var root = new StackPanel
        {
            Padding = new Thickness(24, 8, 24, 20),
            Children = { card, where, _error, footer },
        };
        // Enter answers Download (from anywhere but the open chip menu), Esc is Cancel.
        root.KeyDown += async (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && e.OriginalSource is not Button) { e.Handled = true; await Decide(startNow: true); }
            else if (e.Key == VirtualKey.Escape) { e.Handled = true; await CancelDownload(); }
        };
        Content = root;
        Ready();

        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsMinimizable = false;
            p.IsAlwaysOnTop = true;
        }
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;

        ShowName(_shownName);
        ShowLive();
        ShowChips();
        _item.PropertyChanged += OnItemChanged;
        ThemeColors.Changed += ShowChips;
        Closed += (_, _) =>
        {
            _item.PropertyChanged -= OnItemChanged;
            ThemeColors.Changed -= ShowChips;
        };
        // Download has the focus at first, so Enter or Space answers; the name reads as a title until clicked.
        start.Loaded += (_, _) => start.Focus(FocusState.Programmatic);
        // Closing the window with its X is the same as Cancel.
        AppWindow.Closing += async (_, e) =>
        {
            if (_decided) return;
            e.Cancel = true;
            await CancelDownload();
        };
    }

    private void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        DispatcherQueue.TryEnqueue(ShowLive);

    /// <summary>Puts a name in the box: the part before a usual extension, which goes in the chip.</summary>
    private void ShowName(string name)
    {
        var ext = _video ? "" : Path.GetExtension(name);
        if (ext.Length is < 2 or > 9 || !ext[1..].All(char.IsLetterOrDigit)) ext = "";
        _ext = ext;
        _name.Text = ext.Length > 0 ? name[..^ext.Length] : name;
        _extText.Text = ext.TrimStart('.').ToUpperInvariant();
        _extChip.Visibility = ext.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The name to save under: the box's text and the locked extension.</summary>
    private string FullName => _name.Text.Trim() + _ext;

    /// <summary>The facts the server gives (size, the real file name); never the transfer itself.</summary>
    private void ShowLive()
    {
        // The server's name, once known, replaces the guess, unless the user has typed their own.
        if (!_video && _item.FileName.Length > 0 && _item.FileName != _shownName && FullName == _shownName)
        {
            var followFolder = SamePath(_path.Text, DefaultFolder(_shownName));
            _shownName = _item.FileName;
            ShowName(_shownName);
            if (followFolder) _path.Text = DefaultFolder(_shownName);
        }
        var category = CategoryOf(_shownName);
        var size = _item.TotalSize is > 0 ? Format.Bytes(_item.TotalSize.Value) : "Size unknown";
        var host = Uri.TryCreate(_item.Url, UriKind.Absolute, out var source) ? source.Host : _item.Url;
        _meta.Text = string.Join(" · ", new[] { category, size, host }.Where(t => t.Length > 0));
        ShowIcon(category);
    }

    private async void ShowIcon(string category)
    {
        var ext = _video ? ".mp4" : _ext;
        if (ext == _iconExt) return;
        _iconExt = ext;
        _glyph.Glyph = Categories.Glyph(category);
        _icon.Source = null;
        if (ext.Length == 0) return;
        var image = await FileIcons.TypeIconAsync(ext, 48);
        if (_iconExt == ext) _icon.Source = image;
        _glyph.Visibility = _icon.Source is null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Where the file goes unless the user picks a folder: the base folder, plus its category.</summary>
    private string DefaultFolder(string name) =>
        _categoryFolders ? Path.Combine(_baseFolder, CategoryOf(name)) : _baseFolder;

    /// <summary>The file's category; a video page's is the folder the engine gave it (Video, or Music for audio only).</summary>
    private string CategoryOf(string name) =>
        !_video ? Categories.Of(name)
        : Path.GetFileName(_item.SaveDir.TrimEnd('\\')) is "Music" ? "Music" : "Video";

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
            var category = CategoryOf(FullName);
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
        content.Children.Add(new TextBlock { Text = label, FontSize = 13, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        if (on)
            content.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = ThemeColors.Brush(() => ThemeColors.AccentText, "accentText") });
        if (menu)
            content.Children.Add(new FontIcon { Glyph = "\uE70D", FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 1, 0, 0) });
        var chip = new Button
        {
            Content = content,
            Height = 30,
            Padding = new Thickness(10, 0, 10, 1),
            CornerRadius = new CornerRadius(15),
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
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null) _path.Text = folder.Path;
    }

    private async Task Decide(bool startNow)
    {
        if (_decided) return;
        var name = FullName;
        var folder = _path.Text.Trim();
        if (_name.Text.Trim().Length == 0) { ShowError("Enter a file name."); return; }
        if (!Path.IsPathFullyQualified(folder)) { ShowError("Choose a full folder path, like C:\\Users\\you\\Downloads."); return; }
        var nameChanged = name != _shownName;
        // Only a folder the user changed is fixed; otherwise the category follows the server's file name.
        var folderChanged = !SamePath(folder, DefaultFolder(name));
        if (nameChanged || folderChanged)
        {
            var edited = await _core.CallAsync(new
            {
                type = "edit",
                id = _item.Id,
                fileName = nameChanged ? name : null,
                saveDir = folderChanged ? folder : null,
            });
            if (!Ok(edited)) return;
        }
        if (!Ok(await _core.CallAsync(new { type = "confirm", id = _item.Id, start = startNow }))) return;
        if (_dontAsk.IsChecked == true) await TurnOffAsking();
        Remember(folder);
        Finish();
        if (!startNow) return;
        // Finished while the question was open: show it as done. Otherwise its progress, if wanted.
        if (_item.State == "completed") App.Current?.ShowProgressWindow(_item);
        else if (App.Current?.Settings.ShowProgressWindow == true) App.Current.ShowProgressWindow(_item);
    }

    /// <summary>A folder other than the usual ones goes to the top of the recent list.</summary>
    private void Remember(string folder)
    {
        if (App.Current?.Settings is not { } settings) return;
        if (SamePath(folder, _baseFolder) || SamePath(folder, DefaultFolder(FullName))) return;
        settings.RecentFolders.RemoveAll(f => SamePath(f, folder));
        settings.RecentFolders.Insert(0, folder);
        if (settings.RecentFolders.Count > MaxRecent) settings.RecentFolders.RemoveRange(MaxRecent, settings.RecentFolders.Count - MaxRecent);
        try { settings.Save(); } catch (Exception e) { Log.Error("recent folders", e); }
    }

    /// <summary>
    /// Cancel means the download is not wanted: it leaves the list, with whatever it fetched, even if it
    /// finished while the question was open.
    /// </summary>
    private async Task CancelDownload()
    {
        if (_decided) return;
        await _core.CallAsync(new { type = "remove", id = _item.Id, deleteFile = _item.State == "completed" });
        Finish();
    }

    private async Task TurnOffAsking()
    {
        var reply = await _core.CallAsync(new { type = "getSettings" });
        if (reply["settings"] is JsonObject settings)
        {
            settings["confirmBrowserDownloads"] = false;
            await _core.CallAsync(new { type = "setSettings", settings });
        }
    }

    private bool Ok(JsonObject reply)
    {
        if (reply["ok"]?.GetValue<bool>() == true) return true;
        var error = reply["error"]?.GetValue<string>() ?? "Something went wrong.";
        // Removed from the list meanwhile: there is nothing left to answer.
        if (error == "No such download") { Finish(); return false; }
        ShowError(error);
        return false;
    }

    private void ShowError(string message)
    {
        _error.Message = message;
        _error.IsOpen = true;
        FitHeight();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FitHeight);
    }

    private void HideError()
    {
        if (!_error.IsOpen) return;
        _error.IsOpen = false;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FitHeight);
    }

    private void Finish()
    {
        _decided = true;
        Close();
    }
}
