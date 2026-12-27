using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using OpenDownloadManager.Services;

namespace OpenDownloadManager.Models;

/// <summary>One row in the download list, updated from the core's job JSON.</summary>
public sealed partial class DownloadItem : ObservableObject
{
    public ulong Id { get; }

    [ObservableProperty] public partial string Kind { get; set; } = "http";
    [ObservableProperty] public partial string Url { get; set; } = "";
    [ObservableProperty] public partial string? PageUrl { get; set; }
    [ObservableProperty] public partial string? Title { get; set; }
    [ObservableProperty] public partial string FileName { get; set; } = "";
    [ObservableProperty] public partial string SaveDir { get; set; } = "";
    [ObservableProperty] public partial string? FilePath { get; set; }
    [ObservableProperty] public partial long? TotalSize { get; set; }
    [ObservableProperty] public partial long Downloaded { get; set; }
    [ObservableProperty] public partial long Speed { get; set; }
    [ObservableProperty] public partial string State { get; set; } = "queued";
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool LinkExpired { get; set; }
    [ObservableProperty] public partial bool Resumable { get; set; }
    [ObservableProperty] public partial int Connections { get; set; }
    [ObservableProperty] public partial long Position { get; set; }
    [ObservableProperty] public partial long CreatedAt { get; set; }
    [ObservableProperty] public partial long FinishedAt { get; set; }
    /// <summary>This download's own speed limit in bytes per second; 0 for none.</summary>
    [ObservableProperty] public partial long SpeedLimit { get; set; }
    [ObservableProperty] public partial bool AwaitingConfirmation { get; set; }

    // ----- torrents -----

    public string? InfoHash { get; private set; }
    /// <summary>How many of the torrent's files were chosen.</summary>
    public int FileCount { get; private set; }
    /// <summary>The download is a folder of files rather than one file.</summary>
    public bool IsFolder { get; private set; }
    public long Uploaded { get; private set; }
    public long UploadSpeed { get; private set; }
    /// <summary>The user wants this finished torrent shared.</summary>
    public bool Share { get; private set; }
    /// <summary>It is being shared right now; not on a metered connection, for instance.</summary>
    public bool Sharing { get; private set; }

    public bool IsTorrent => Kind == "torrent";
    /// <summary>A finished torrent, which can be shared or not.</summary>
    public bool CanShare => IsTorrent && IsCompleted;
    public string ShareText => Share ? "Stop sharing" : "Start sharing";
    /// <summary>Only for a download that has an address a browser can renew.</summary>
    public bool CanRefreshAddress => !IsTorrent;

    /// <summary>"Sharing", "Sharing paused" on a metered connection, what stopped it, or null.</summary>
    private string? SharingState => !CanShare ? null
        : Share ? !Sharing && Network.IsMetered ? "Sharing paused" : "Sharing"
        // The engine stops sharing a torrent whose files are gone, and says so in the error.
        : string.IsNullOrEmpty(Error) ? null : Shell.Exists(FilePath) ? "Not shared" : "File not found";

    /// <summary>Checked in the list, for actions on several downloads at once.</summary>
    [ObservableProperty] public partial bool IsChecked { get; set; }
    /// <summary>The file's thumbnail or its type's icon, loaded in the background.</summary>
    [ObservableProperty] public partial ImageSource? Icon { get; set; }

    public bool NoIcon => Icon is null;
    partial void OnIconChanged(ImageSource? value) => OnPropertyChanged(nameof(NoIcon));
    private string _iconFor = "";

    /// <summary>Loads the icon again when the file's name or finished path changes.</summary>
    private async void LoadIcon()
    {
        var key = $"{FileName}|{FilePath}|{IsCompleted}";
        if (key == _iconFor || string.IsNullOrEmpty(FileName)) return;
        _iconFor = key;
        var icon = await Services.FileIcons.ForAsync(FileName, IsCompleted ? FilePath : null, folder: IsFolder);
        if (_iconFor == key && icon is not null) Icon = icon;
    }

    public DownloadItem(ulong id) => Id = id;

    public static DownloadItem From(JsonObject job)
    {
        var item = new DownloadItem((ulong)(job["id"]?.GetValue<long>() ?? 0));
        item.Update(job);
        return item;
    }

    public void Update(JsonObject j)
    {
        Kind = Str(j, "kind") ?? "http";
        Url = Str(j, "url") ?? "";
        PageUrl = Str(j, "pageUrl");
        Title = Str(j, "title");
        FileName = Str(j, "fileName") ?? "";
        SaveDir = Str(j, "saveDir") ?? "";
        FilePath = Str(j, "filePath");
        TotalSize = Long(j, "totalSize");
        Downloaded = Long(j, "downloaded") ?? 0;
        Speed = Long(j, "speed") ?? 0;
        State = Str(j, "state") ?? "queued";
        Error = Str(j, "error");
        LinkExpired = j["linkExpired"]?.GetValue<bool>() ?? false;
        Resumable = j["resumable"]?.GetValue<bool>() ?? false;
        Connections = (int)(Long(j, "connections") ?? 0);
        Position = Long(j, "position") ?? 0;
        CreatedAt = Long(j, "createdAt") ?? 0;
        FinishedAt = Long(j, "finishedAt") ?? 0;
        SpeedLimit = Long(j, "speedLimit") ?? 0;
        AwaitingConfirmation = j["awaitingConfirmation"]?.GetValue<bool>() ?? false;
        InfoHash = Str(j, "infoHash");
        FileCount = (int)(Long(j, "fileCount") ?? 0);
        IsFolder = j["isFolder"]?.GetValue<bool>() ?? false;
        Uploaded = Long(j, "uploaded") ?? 0;
        UploadSpeed = Long(j, "uploadSpeed") ?? 0;
        Share = j["share"]?.GetValue<bool>() ?? false;
        Sharing = j["sharing"]?.GetValue<bool>() ?? false;
        Refresh();
        LoadIcon();
    }

    /// <summary>Tells the list that everything worked out from the fields above may have changed.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(IsTorrent));
        OnPropertyChanged(nameof(CanShare));
        OnPropertyChanged(nameof(ShareText));
        OnPropertyChanged(nameof(CanRefreshAddress));

        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(IsIndeterminate));
        OnPropertyChanged(nameof(ShowProgress));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(Glyph));
        OnPropertyChanged(nameof(Category));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(PauseResumeText));
        OnPropertyChanged(nameof(PauseResumeGlyph));
        OnPropertyChanged(nameof(IsCompleted));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(TimeLeftText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(AddedText));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanRedownload));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(BarVisible));
        OnPropertyChanged(nameof(StateVisible));
        OnPropertyChanged(nameof(BarText));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(StateGlyph));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(FillScale));
        OnPropertyChanged(nameof(FillOpacity));
        OnPropertyChanged(nameof(FillBrush));
        OnPropertyChanged(nameof(IsShimmering));
    }

    // ----- the one progress-and-status column -----

    /// <summary>A bar while the download runs or is paused partway; a word otherwise.</summary>
    public bool BarVisible => State is "connecting" or "downloading" or "waitingToRetry" or "finishing"
        || (State == "paused" && !AwaitingConfirmation && Downloaded > 0);

    public bool StateVisible => !BarVisible;

    /// <summary>The progress column's text: "36%", "Paused 36%", "Done" and so on.</summary>
    public string ProgressText => BarVisible
        ? State switch { "connecting" => "Connecting", "finishing" => "Finishing…", _ => BarText }
        : StateText;

    // ----- the row as a progress bar -----

    /// <summary>How far across the row the fill reaches (only X is used).</summary>
    public System.Numerics.Vector3 FillScale => new(
        (float)(IsCompleted || State == "finishing" ? 1 : BarVisible ? (TotalSize is > 0 ? Progress / 100 : 1) : IsFailed && Downloaded > 0 && TotalSize is > 0 ? Progress / 100 : 0), 1, 1);

    /// <summary>Faint without a known size; fades out once done.</summary>
    public double FillOpacity => IsCompleted ? 0 : BarVisible ? (TotalSize is > 0 ? 1 : 0.55) : IsFailed ? 1 : 0;

    public bool IsShimmering => State == "downloading";

    /// <summary>The accent colour while running, amber when paused, red when failed; all faint.</summary>
    public Brush? FillBrush => State switch
    {
        "paused" => ThemeColors.Brush(() => ThemeColors.Caution, "caution", 44),
        "failed" => ThemeColors.Brush(() => ThemeColors.Critical, "critical", 40),
        _ => ThemeColors.Brush(() => ThemeColors.Accent, "accent", 52),
    };

    /// <summary>The theme changed: fetch the colours again.</summary>
    public void RefreshColors()
    {
        OnPropertyChanged(nameof(FillBrush));
        OnPropertyChanged(nameof(StatusBrush));
    }

    public string BarText => State switch
    {
        "connecting" => "",
        "waitingToRetry" => "Retrying",
        "paused" => TotalSize is > 0 ? $"Paused {Progress:0}%" : "Paused",
        _ => TotalSize is > 0 ? $"{Progress:0}%" : Format.Bytes(Downloaded),
    };

    public string StateText => State switch
    {
        "completed" => SharingState ?? "Done",
        "failed" => LinkExpired ? "Link expired" : "Failed",
        "queued" => "Queued",
        "paused" when AwaitingConfirmation => "Waiting for you",
        "paused" => "Paused",
        _ => StatusText,
    };

    public string StateGlyph => State switch
    {
        "completed" when Share => "\uE898",
        "completed" when SharingState is not null => "\uE7BA",
        "completed" => "\uE73E",
        "failed" => "\uEA39",
        "queued" => "\uE823",
        "paused" when AwaitingConfirmation => "\uE897",
        "paused" => "\uE769",
        _ => "",
    };

    public bool IsPaused => State is "paused" or "queued";

    public string ProgressPercent => TotalSize is > 0 || IsCompleted ? $"{Progress:0}%" : "";

    /// <summary>Red for failed, green for done, the accent while downloading, grey otherwise.</summary>
    public Brush? StatusBrush => State switch
    {
        "failed" when Downloaded > 0 && Views.RowFill.PlainStateText => ThemeColors.Brush(() => ThemeColors.Text, "text"),
        "failed" => ThemeColors.Brush(() => ThemeColors.Critical, "critical"),
        "completed" when !Share && SharingState is not null => ThemeColors.Brush(() => ThemeColors.Caution, "caution"),
        "completed" => ThemeColors.Brush(() => ThemeColors.Success, "success"),
        "downloading" or "connecting" or "finishing" => ThemeColors.Brush(() => ThemeColors.AccentText, "accentText"),
        _ => ThemeColors.Brush(() => ThemeColors.SecondaryText, "secondary"),
    };

    // ----- one-line column texts -----

    /// <summary>"12.3 MB / 100 MB" while running, the size once done.</summary>
    public string SizeText => TotalSize is > 0
        ? IsCompleted || Downloaded <= 0 ? Format.Bytes(TotalSize.Value) : $"{Format.Bytes(Downloaded)} / {Format.Bytes(TotalSize.Value)}"
        : Downloaded > 0 ? Format.Bytes(Downloaded) : "";

    public string SpeedText => State == "downloading" && Speed > 0 ? Format.Speed(Speed)
        : Sharing && UploadSpeed > 0 ? UploadText : "";

    /// <summary>"↑ 300 KB/s".</summary>
    public string UploadText => $"\u2191 {Format.Speed(UploadSpeed)}";

    /// <summary>"8 connections", or for a torrent "8 people".</summary>
    private string ConnectionsText => !IsTorrent ? $"{Connections} connections" : PeersText;

    public string PeersText => Connections == 1 ? "1 person" : $"{Connections} people";

    public string TimeLeftText => State == "downloading" && Speed > 0 && TotalSize is > 0
        ? Format.Duration((TotalSize.Value - Downloaded) / (double)Speed) : "";

    public string StatusText => State switch
    {
        "queued" => "Queued",
        "connecting" => "Connecting",
        "downloading" => Connections > 1 ? ConnectionsText : "Downloading",
        "waitingToRetry" => "Retrying",
        "finishing" => "Finishing",
        "paused" when AwaitingConfirmation => "Waiting for you",
        "paused" => "Paused",
        "completed" => SharingState ?? "Done",
        "failed" => LinkExpired ? "Link expired" : "Failed",
        _ => State,
    };

    public string AddedText
    {
        get
        {
            if (CreatedAt <= 0) return "";
            var t = DateTimeOffset.FromUnixTimeMilliseconds(CreatedAt).LocalDateTime;
            return t.Date == DateTime.Today ? t.ToString("t") : t.ToString("d MMM, t");
        }
    }

    private static string? Str(JsonObject j, string key) => j[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static long? Long(JsonObject j, string key) => j[key] is JsonValue v && v.TryGetValue<long>(out var n) ? n : null;

    public bool IsActive => State is "connecting" or "downloading" or "waitingToRetry" or "finishing";

    /// <summary>Every byte is in; the file is being put together.</summary>
    public bool IsFinishing => State == "finishing";
    public bool IsCompleted => State == "completed";
    public bool IsFailed => State == "failed";
    // Nothing to pause once every byte is in.
    public bool CanPause => (IsActive && !IsFinishing) || State == "queued";

    /// <summary>One Pause/Resume action: Pause while it runs or waits its turn, Resume otherwise.</summary>
    public string PauseResumeText => CanPause ? "Pause" : "Resume";
    public string PauseResumeGlyph => CanPause ? "\uE769" : "\uE768";
    public bool CanResume => State is "paused" or "failed";

    /// <summary>Finished or failed: it can be fetched again from the start.</summary>
    public bool CanRedownload => State is "completed" or "failed" && !Share;

    /// <summary>A video shows its title until the file name is known.</summary>
    public string DisplayName =>
        Kind == "video" && !IsCompleted && !string.IsNullOrEmpty(Title) ? Title! :
        !string.IsNullOrEmpty(FileName) ? FileName : Url;

    public double Progress => TotalSize is > 0 ? Math.Min(100.0, Downloaded * 100.0 / TotalSize.Value) : IsCompleted ? 100 : 0;
    public bool IsIndeterminate => IsActive && TotalSize is null or 0;
    public bool ShowProgress => !IsCompleted;
    public string PercentText => TotalSize is > 0 && !IsCompleted ? $"{Progress:0}%" : "";

    // A folder's category is its largest file's, which is also the name of the folder it was put in.
    public string Category => Kind == "video" ? "Video"
        : !IsFolder ? Categories.Of(FileName)
        : Categories.All.FirstOrDefault(c => c.Equals(Path.GetFileName(SaveDir.TrimEnd('\\')), StringComparison.OrdinalIgnoreCase)) ?? "Other";
    public string Glyph => IsFolder ? "\uE8B7" : Categories.Glyph(Category);

    /// <summary>"12.3 MB of 100 MB · 2.1 MB/s · 1 min left", or the state.</summary>
    public string Detail
    {
        get
        {
            var size = TotalSize is > 0
                ? IsCompleted ? Format.Bytes(TotalSize.Value) : $"{Format.Bytes(Downloaded)} of {Format.Bytes(TotalSize.Value)}"
                : Downloaded > 0 ? Format.Bytes(Downloaded) : "";
            string status = State switch
            {
                "queued" => "Queued",
                "connecting" => "Connecting…",
                "downloading" => Speed > 0
                    ? $"{Format.Speed(Speed)}{Eta()}{(Connections > 1 ? $" · {ConnectionsText}" : "")}"
                    : "Downloading",
                "waitingToRetry" => "Connection lost, retrying…",
                "finishing" => Kind == "video" ? "Putting the video together…" : "Saving the file…",
                "paused" when AwaitingConfirmation => "Waiting for you to confirm",
                "paused" => Resumable || Downloaded == 0 ? "Paused" : "Paused (will restart: server cannot resume)",
                "completed" when !Share && SharingState is not null => Error!,
                "completed" when Share => $"{SharingState}{(UploadSpeed > 0 ? $" · {UploadText}" : "")} · {Format.Bytes(Uploaded)} uploaded",
                "completed" => "Done",
                "failed" => LinkExpired ? "Link expired — use Refresh address" : $"Failed: {Error}",
                _ => State,
            };
            return string.IsNullOrEmpty(size) ? status : $"{size} · {status}";
        }
    }

    private string Eta()
    {
        if (TotalSize is not > 0 || Speed <= 0) return "";
        var seconds = (TotalSize.Value - Downloaded) / (double)Speed;
        return $" · {Format.Duration(seconds)} left";
    }
}

public static class Categories
{
    public static readonly string[] All = ["Video", "Music", "Documents", "Programs", "Archives", "Other"];

    public static string Of(string fileName)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        return ext switch
        {
            "mp4" or "mkv" or "webm" or "avi" or "mov" or "wmv" or "flv" or "m4v" or "ts" or "mpg" or "mpeg" or "3gp" => "Video",
            "mp3" or "m4a" or "aac" or "flac" or "wav" or "ogg" or "opus" or "wma" => "Music",
            "pdf" or "doc" or "docx" or "xls" or "xlsx" or "ppt" or "pptx" or "txt" or "rtf" or "odt" or "ods" or "odp" or "epub" or "csv" or "md" => "Documents",
            "exe" or "msi" or "msix" or "appx" or "apk" or "dmg" or "pkg" or "deb" or "rpm" or "appimage" => "Programs",
            "zip" or "rar" or "7z" or "tar" or "gz" or "bz2" or "xz" or "zst" or "iso" or "tgz" => "Archives",
            _ => "Other",
        };
    }

    /// <summary>Segoe Fluent Icons glyphs.</summary>
    public static string Glyph(string category) => category switch
    {
        "Video" => "",
        "Music" => "",
        "Documents" => "",
        "Programs" => "",
        "Archives" => "",
        _ => "",
    };
}

public static class Format
{
    public static string Bytes(long n)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = n;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{n} B" : $"{v:0.#} {units[i]}";
    }

    public static string Speed(long bytesPerSecond) => Bytes(bytesPerSecond) + "/s";

    public static string Duration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "";
        if (seconds < 60) return $"{Math.Ceiling(seconds):0} s";
        if (seconds < 3600) return $"{Math.Ceiling(seconds / 60):0} min";
        var h = Math.Floor(seconds / 3600);
        return $"{h:0} h {Math.Ceiling((seconds - h * 3600) / 60):0} min";
    }
}

/// <summary>Torrents, as links or files.</summary>
public static class Torrents
{
    public static bool IsMagnet(string text) => text.TrimStart().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase);

    /// <summary>A magnet link, or an address that ends in .torrent.</summary>
    public static bool IsLink(string text) => IsMagnet(text)
        || Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            && uri.AbsolutePath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase);

    /// <summary>The name a magnet link gives, or the file's in an address or path; empty when there is none.</summary>
    public static string NameIn(string source)
    {
        if (!IsMagnet(source))
        {
            var path = Uri.TryCreate(source, UriKind.Absolute, out var uri) ? Uri.UnescapeDataString(uri.AbsolutePath) : source;
            return Path.GetFileNameWithoutExtension(path);
        }
        var name = source[(source.IndexOf('?') + 1)..].Split('&').FirstOrDefault(p => p.StartsWith("dn=", StringComparison.OrdinalIgnoreCase));
        return name is null ? "" : Uri.UnescapeDataString(name[3..].Replace('+', ' '));
    }
}

/// <summary>Sites whose pages are videos for yt-dlp rather than files.</summary>
public static class VideoSites
{
    private static readonly string[] Hosts =
    [
        "youtube.com", "youtu.be", "youtube-nocookie.com", "vimeo.com", "dailymotion.com", "facebook.com",
        "fb.watch", "instagram.com", "x.com", "twitter.com", "reddit.com", "tiktok.com", "twitch.tv",
    ];

    public static bool IsVideoPage(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            return false;
        var host = uri.Host.ToLowerInvariant();
        if (!Hosts.Any(h => host == h || host.EndsWith("." + h))) return false;
        // A link to a channel or the home page is not one video.
        return uri.AbsolutePath.Length > 1;
    }

    public static bool IsStream(string url) =>
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
        && (uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase));

    /// <summary>A URL to a file with an extension the clipboard watch offers to download.</summary>
    public static bool LooksLikeFile(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            return false;
        var name = Path.GetFileName(uri.AbsolutePath);
        return Path.HasExtension(name) && Categories.Of(name) != "Other";
    }
}
