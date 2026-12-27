using System.Text.Json.Nodes;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenDownloadManager.Core;
using OpenDownloadManager.Models;
using OpenDownloadManager.Services;
using Windows.System;

namespace OpenDownloadManager.Views;

/// <summary>
/// The window that asks about a torrent: what is in it, which files to fetch, and where they go.
/// Before the first torrent ever it says what sharing means, and contacts nobody until that is
/// answered. A magnet link holds no file list, so the window first gets it from other people.
/// </summary>
public sealed class NewTorrentWindow : ToolWindow
{
    private const double RowHeight = 32, ListHeight = 7 * RowHeight;

    private sealed class FileRow
    {
        public int Index;
        public string Path = "";
        public long Size;
        public bool On = true;
    }

    private readonly CoreClient _core;
    private readonly string _source;
    private readonly ulong? _offer;
    private List<FileRow> _files = [];
    private string? _infoHash;
    private string _name;
    private bool _folder;

    private readonly TextBlock _title = DialogText.Text();
    private readonly TextBlock _meta = DialogText.Text(caption: true, secondary: true);
    private readonly Image _icon = new() { Width = 48, Height = 48, Stretch = Stretch.Uniform };
    private readonly Grid _head;
    private readonly StackPanel _notice;
    private readonly StackPanel _loading;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 16, 0, 0) };
    private readonly CheckBox _all = new() { FontFamily = DialogText.Font, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _chosen = new() { FontFamily = DialogText.Font, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Style = ThemedStyles.Text(caption: true, secondary: true) };
    private readonly ItemsRepeater _rows;
    private readonly FolderChoice _where;
    private readonly InfoBar _error = new() { Severity = InfoBarSeverity.Error, IsClosable = false, IsOpen = false, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _main = new() { FontFamily = DialogText.Font, MinWidth = 88, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
    private readonly Button _later = new() { Content = "Later", FontFamily = DialogText.Font, MinWidth = 72 };
    private bool _syncing, _closed, _adding;

    private enum Step { Notice, Loading, Failed, Files }
    private Step _step;

    /// <param name="source">A magnet link, an address, or a .torrent file on this computer.</param>
    /// <param name="offer">The number of the browser's download, when it came from there.</param>
    public NewTorrentWindow(CoreClient core, string source, ulong? offer, string? name) : base("New torrent", 600)
    {
        _core = core;
        _source = source;
        _offer = offer;
        _name = !string.IsNullOrWhiteSpace(name) ? System.IO.Path.GetFileNameWithoutExtension(name) : Torrents.NameIn(source);
        if (_name.Length == 0) _name = "Torrent";
        var reply = core.Call(new { type = "getSettings" });
        var settings = reply["settings"] as JsonObject;
        var baseFolder = settings?["downloadDir"]?.GetValue<string>() is { Length: > 0 } dir ? dir : reply["defaultDownloadDir"]?.GetValue<string>() ?? AppPaths.DownloadsDir;

        // ----- the torrent: icon, name, how much is in it -----
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 5, Children = { _title, _meta } };
        _title.FontSize = DialogText.TitleSize;
        _head = AskParts.Head(_icon, names);

        // ----- before the first torrent -----
        static TextBlock Line(string text, bool secondary = true) => new() { Text = text, FontFamily = DialogText.Font, TextWrapping = TextWrapping.Wrap, Style = ThemedStyles.Text(secondary: secondary) };
        _notice = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 18, 0, 0),
            Children =
            {
                Line("Before your first torrent", secondary: false),
                Line("Torrents share pieces of the file with other people, who can see your IP address."),
                Line("Sharing goes on after the download finishes. You can turn that off in Settings \u203A Torrents."),
                Line("Only download what you're allowed to share."),
            },
        };

        // ----- while the file list is on its way -----
        _loading = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Margin = new Thickness(0, 18, 0, 0),
            Children =
            {
                new ProgressRing { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center },
                new StackPanel
                {
                    Children =
                    {
                        Line("Getting the file list\u2026", secondary: false),
                        new TextBlock
                        {
                            Text = "It comes from other people who have this torrent, so it can take a minute or two.",
                            FontFamily = DialogText.Font,
                            Visibility = Torrents.IsMagnet(source) ? Visibility.Visible : Visibility.Collapsed,
                            Style = ThemedStyles.Text(caption: true, secondary: true),
                        },
                    },
                },
            },
        };

        // ----- the files, when there are several -----
        _all.Click += (_, _) =>
        {
            var on = _files.Any(f => !f.On);
            foreach (var f in _files) f.On = on;
            ShowRows();
            ShowChosen();
        };
        AutomationProperties.SetName(_all, "All files");
        _rows = new ItemsRepeater { ItemTemplate = new RowFactory(this), Layout = new StackLayout() };
        AutomationProperties.SetName(_rows, "Files in this torrent");
        _list.Children.Add(new Grid { Margin = new Thickness(13, 0, 12, 4), Children = { _all, _chosen } });
        _list.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Style = ThemedStyles.Card(secondary: true),
            Child = new ScrollViewer { MaxHeight = ListHeight, Padding = new Thickness(12, 2, 12, 2), Content = _rows },
        });

        _where = new FolderChoice(this, baseFolder, settings?["categoryFolders"]?.GetValue<bool>() ?? true, () => Category) { Margin = new Thickness(0, 20, 0, 0) };
        _where.Changed += HideError;

        // ----- the answers -----
        ToolTipService.SetToolTip(_later, "Keep it in the list, paused");
        var cancel = new Button { Content = "Cancel", FontFamily = DialogText.Font, MinWidth = 72 };
        _main.Click += async (_, _) => await Main();
        _later.Click += async (_, _) => await Add(start: false);
        cancel.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _main, _later, cancel } };

        var body = new StackPanel { Padding = new Thickness(24, 12, 24, 0), Children = { _head, _notice, _loading, _list, _where, _error } };
        var root = new StackPanel { Children = { body, AskParts.Footer(buttons) } };
        // Enter gives the main answer, Esc is Cancel.
        root.KeyDown += async (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && e.OriginalSource is not Button) { e.Handled = true; await Main(); }
            else if (e.Key == VirtualKey.Escape) { e.Handled = true; Close(); }
        };
        Content = root;
        Ready();
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsMinimizable = false;
            p.IsAlwaysOnTop = true;
        }
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;
        Closed += (_, _) => _closed = true;

        ShowHead();
        if (App.Current?.Settings.TorrentNoticeSeen == true) _ = GetFiles();
        else Show(Step.Notice);
        root.Loaded += (_, _) => { if (_main.Visibility == Visibility.Visible) _main.Focus(FocusState.Programmatic); };
    }

    private long ChosenSize => _files.Where(f => f.On).Sum(f => f.Size);

    /// <summary>The largest chosen file decides the category, as in the engine.</summary>
    private string Category => Categories.Of(!_folder ? _name : _files.Where(f => f.On).MaxBy(f => f.Size)?.Path ?? "");

    private void Show(Step step)
    {
        _step = step;
        static Visibility If(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        _notice.Visibility = If(step == Step.Notice);
        _loading.Visibility = If(step == Step.Loading);
        ((ProgressRing)_loading.Children[0]).IsActive = step == Step.Loading;
        _list.Visibility = If(step == Step.Files && _folder);
        _where.Visibility = _later.Visibility = If(step == Step.Files);
        _main.Visibility = If(step != Step.Loading);
        _main.Content = step switch { Step.Notice => "Continue", Step.Failed => "Try again", _ => "Download" };
        Fit();
    }

    private void Fit()
    {
        FitHeight();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { if (!_closed) FitHeight(); });
    }

    private async Task Main()
    {
        switch (_step)
        {
            case Step.Notice:
                if (App.Current?.Settings is { } settings)
                {
                    settings.TorrentNoticeSeen = true;
                    try { settings.Save(); } catch (Exception e) { Log.Error("torrent notice", e); }
                }
                await GetFiles();
                break;
            case Step.Failed:
                await GetFiles();
                break;
            case Step.Files:
                await Add(start: true);
                break;
        }
    }

    private async Task GetFiles()
    {
        HideError();
        Show(Step.Loading);
        var reply = await _core.CallAsync(new { type = "torrentInfo", source = _source, offer = _offer });
        if (_closed) return;
        if (reply["ok"]?.GetValue<bool>() != true || reply["torrent"] is not JsonObject torrent)
        {
            Show(Step.Failed);
            ShowError(reply["error"]?.GetValue<string>() ?? "The torrent could not be read.");
            return;
        }
        _infoHash = torrent["infoHash"]!.GetValue<string>();
        // In the list already: show that one instead of asking again.
        if (App.Current?.ShowExistingTorrent(_infoHash) == true) { Close(); return; }
        _name = torrent["name"]?.GetValue<string>() ?? _name;
        _folder = torrent["folder"]?.GetValue<bool>() ?? false;
        _files = [.. (torrent["files"] as JsonArray ?? []).OfType<JsonObject>().Select(f => new FileRow
        {
            Index = f["index"]!.GetValue<int>(),
            Path = f["path"]!.GetValue<string>(),
            Size = f["size"]!.GetValue<long>(),
        })];
        ShowHead();
        ShowRows();
        ShowChosen(follow: true);
        Show(Step.Files);
        _main.Focus(FocusState.Programmatic);
    }

    private async void ShowHead()
    {
        _title.Text = _name;
        ToolTipService.SetToolTip(_title, _name);
        var known = _files.Count > 0;
        _meta.Text = !known ? "Torrent"
            : string.Join(" · ", new[] { "Torrent", _folder ? Count(_files.Count) : Category, Format.Bytes(_files.Sum(f => f.Size)) });
        var icon = _folder ? await FileIcons.FolderIcon() : await FileIcons.TypeIconAsync(known ? System.IO.Path.GetExtension(_name) : ".torrent", 48);
        // A later call may have answered first; its icon stays.
        if (known != _files.Count > 0) return;
        _icon.Source = icon;
        AskParts.AlignIcon(_head, icon);
    }

    private static string Count(int files) => files == 1 ? "1 file" : $"{files} files";

    private void ShowRows() => _rows.ItemsSource = _files.ToList();

    /// <summary>The totals above the list; the category folder follows the choice unless the user picked another.</summary>
    private void ShowChosen(bool follow = false)
    {
        var on = _files.Count(f => f.On);
        _all.IsChecked = on == 0 ? false : on == _files.Count ? true : null;
        _all.Content = on == _files.Count ? $"All {Count(on)}" : $"{on} of {Count(_files.Count)}";
        _chosen.Text = Format.Bytes(ChosenSize);
        _main.IsEnabled = _later.IsEnabled = on > 0;
        if (on == 0) return;
        if (follow || _where.IsDefaultFor(_lastCategory)) _where.Folder = _where.DefaultFor(Category);
        _lastCategory = Category;
    }

    private string _lastCategory = "Other";

    private async Task Add(bool start)
    {
        if (_adding || _step != Step.Files || !_main.IsEnabled) return;
        if (_where.Problem is { } problem) { _where.ShowProblem(problem); Fit(); return; }
        _adding = true;
        var reply = await _core.CallAsync(new
        {
            type = "add",
            url = _source,
            infoHash = _infoHash,
            skippedFiles = _files.Where(f => !f.On).Select(f => f.Index).ToArray(),
            saveDir = _where.Folder,
            start,
        });
        _adding = false;
        if (_closed) return;
        if (reply["ok"]?.GetValue<bool>() != true)
        {
            ShowError(reply["error"]?.GetValue<string>() ?? "Could not add the torrent.");
            return;
        }
        _where.Remember();
        Close();   // its progress window opens when it starts, as for any download
    }

    private void ShowError(string message)
    {
        _error.Message = message;
        _error.IsOpen = true;
        _error.Visibility = Visibility.Visible;   // hidden when closed, or its margin stays
        Fit();
    }

    private void HideError()
    {
        if (_where.ShowProblem(null)) Fit();
        if (!_error.IsOpen) return;
        _error.IsOpen = false;
        _error.Visibility = Visibility.Collapsed;
        Fit();
    }

    /// <summary>Makes the rows in view, and uses them again for others as the list scrolls.</summary>
    private sealed partial class RowFactory(NewTorrentWindow owner) : IElementFactory
    {
        private readonly Stack<UIElement> _spare = new();

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            var row = _spare.Count > 0 ? (Grid)_spare.Pop() : Make();
            var file = (FileRow)args.Data;
            var (check, size) = ((CheckBox)row.Children[0], (TextBlock)row.Children[1]);
            owner._syncing = true;
            row.Tag = file;
            check.IsChecked = file.On;
            ((TextBlock)check.Content).Text = file.Path;
            AutomationProperties.SetName(check, $"{file.Path}, {Format.Bytes(file.Size)}");
            ToolTipService.SetToolTip(check, file.Path);
            size.Text = Format.Bytes(file.Size);
            owner._syncing = false;
            return row;
        }

        public void RecycleElement(ElementFactoryRecycleArgs args) => _spare.Push(args.Element);

        private Grid Make()
        {
            var check = new CheckBox
            {
                MinWidth = 0,
                Padding = new Thickness(8, 0, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = DialogText.Text(),
            };
            var size = DialogText.Text(caption: true, secondary: true);
            size.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(size, 1);
            var row = new Grid
            {
                Height = RowHeight,
                ColumnSpacing = 12,
                ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
                Children = { check, size },
            };
            void Changed(bool on)
            {
                if (owner._syncing || row.Tag is not FileRow file) return;
                file.On = on;
                owner.ShowChosen();
            }
            check.Checked += (_, _) => Changed(true);
            check.Unchecked += (_, _) => Changed(false);
            return row;
        }
    }
}
