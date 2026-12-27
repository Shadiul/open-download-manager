using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace OpenDownloadManager.Services;

/// <summary>Registers odm-host.exe as the native messaging host for Chrome and Edge (current user).</summary>
public static class NativeHostRegistration
{
    public const string HostName = "org.opendownloadmanager.host";

    /// <summary>
    /// Extensions allowed to start the host: the unpacked development build (its ID is fixed by
    /// the <c>key</c> in manifest.json). Store IDs are added here once the listings exist.
    /// </summary>
    public static readonly string[] AllowedOrigins =
    [
        "chrome-extension://ohammiojomdnbnfhigkofgahnghdmolg/",
    ];

    private static readonly string[] BrowserKeys =
    [
        @"Software\Google\Chrome\NativeMessagingHosts\" + HostName,
        @"Software\Microsoft\Edge\NativeMessagingHosts\" + HostName,
    ];

    // Other Chromium browsers look in their own place (Opera reads Chrome's). Written, not required.
    private static readonly string[] OtherBrowserKeys =
    [
        @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\" + HostName,
        @"Software\Vivaldi\NativeMessagingHosts\" + HostName,
        @"Software\Chromium\NativeMessagingHosts\" + HostName,
    ];

    public static string ManifestPath => Path.Combine(AppPaths.DataDir, HostName + ".json");

    /// <summary>Writes the manifest and the registry keys. Safe to call on every start.</summary>
    public static void Register()
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        var manifest = new
        {
            name = HostName,
            description = AppPaths.AppName,
            path = AppPaths.HostExe,
            type = "stdio",
            allowed_origins = AllowedOrigins,
        };
        File.WriteAllText(ManifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        foreach (var key in BrowserKeys.Concat(OtherBrowserKeys))
        {
            using var k = Registry.CurrentUser.CreateSubKey(key);
            k.SetValue(null, ManifestPath);
        }
    }

    public static bool IsRegistered()
    {
        foreach (var key in BrowserKeys)
        {
            using var k = Registry.CurrentUser.OpenSubKey(key);
            if (k?.GetValue(null) as string != ManifestPath) return false;
        }
        return File.Exists(ManifestPath) && File.Exists(AppPaths.HostExe);
    }
}

/// <summary>Starts the app with Windows, in the tray.</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "OpenDownloadManager";

    public static void Apply(bool enabled)
    {
        // A test copy (ODM_PROFILE) shares the value name with the installed app: leave it alone.
        if (AppPaths.Profile is not null) return;
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue(ValueName, $"\"{AppPaths.AppExe}\" --background");
        else k.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}

/// <summary>
/// Offers the app for .torrent files and magnet links (current user). Windows then lists it among
/// the apps that can open them; which one does is the user's choice, so another torrent app keeps
/// its place.
/// </summary>
public static class TorrentRegistration
{
    private const string AppKey = @"Software\OpenDownloadManager";
    private const string RegisteredName = "OpenDownloadManager";
    private const string FileType = "OpenDownloadManager.Torrent", LinkType = "OpenDownloadManager.Magnet";

    /// <summary>Safe to call on every start.</summary>
    public static void Register()
    {
        // A test copy (ODM_PROFILE) shares the names with the installed app: leave them alone.
        if (AppPaths.Profile is not null) return;
        var command = $"\"{AppPaths.AppExe}\" \"%1\"";
        using (var now = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{LinkType}\shell\open\command"))
            if (now?.GetValue(null) as string == command) return;

        static void Set(string key, string? name, string value)
        {
            using var k = Registry.CurrentUser.CreateSubKey(key);
            k.SetValue(name, value);
        }
        foreach (var (type, title) in new[] { (FileType, "Torrent"), (LinkType, "URL:Magnet link") })
        {
            Set($@"Software\Classes\{type}", null, title);
            Set($@"Software\Classes\{type}\DefaultIcon", null, $"\"{AppPaths.AppExe}\",0");
            Set($@"Software\Classes\{type}\shell\open\command", null, command);
        }
        Set($@"Software\Classes\{LinkType}", "URL Protocol", "");
        Set(@"Software\Classes\.torrent\OpenWithProgids", FileType, "");
        Set($@"{AppKey}\Capabilities", "ApplicationName", AppPaths.AppName);
        Set($@"{AppKey}\Capabilities", "ApplicationDescription", "Downloads files, videos and torrents.");
        Set($@"{AppKey}\Capabilities\FileAssociations", ".torrent", FileType);
        Set($@"{AppKey}\Capabilities\URLAssociations", "magnet", LinkType);
        Set(@"Software\RegisteredApplications", RegisteredName, $@"{AppKey}\Capabilities");
        SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Windows Settings, on the page where this app can be chosen for them.</summary>
    public static void OpenWindowsSettings() => Shell.Open($"ms-settings:defaultapps?registeredAppUser={RegisteredName}");

    /// <summary>The magnet link or .torrent file a launch was given, or null.</summary>
    public static string? In(string commandLine)
    {
        if (commandLine.Length == 0) return null;
        var list = CommandLineToArgvW(commandLine, out var count);
        if (list == IntPtr.Zero) return null;
        try
        {
            return Enumerable.Range(0, count)
                .Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(list, i * IntPtr.Size)) ?? "")
                .FirstOrDefault(a => Models.Torrents.IsMagnet(a)
                    || Path.IsPathFullyQualified(a) && a.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase));
        }
        finally { LocalFree(list); }
    }

    [DllImport("shell32.dll")] private static extern void SHChangeNotify(int id, uint flags, IntPtr a, IntPtr b);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CommandLineToArgvW(string line, out int count);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);
}

/// <summary>Whether the internet connection is metered; torrents are not shared on one.</summary>
public static class Network
{
    public static bool IsMetered { get; private set; } = Look();

    /// <summary>Raised on a background thread.</summary>
    public static event Action? MeteredChanged;

    public static void Watch() => Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += _ =>
    {
        var now = Look();
        if (now == IsMetered) return;
        IsMetered = now;
        MeteredChanged?.Invoke();
    };

    private static bool Look()
    {
        try
        {
            var cost = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost();
            return cost is not null && (cost.Roaming || cost.OverDataLimit
                || cost.NetworkCostType is Windows.Networking.Connectivity.NetworkCostType.Fixed or Windows.Networking.Connectivity.NetworkCostType.Variable);
        }
        catch { return false; }
    }
}

/// <summary>Keeps the computer awake while downloads run, and carries out sleep or shutdown.</summary>
public static class Power
{
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWakeEvent);

    /// <summary>Call from the UI thread, which lives as long as the app.</summary>
    public static void KeepAwake(bool on) =>
        SetThreadExecutionState(on ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);

    public static void Sleep() => SetSuspendState(false, false, false);

    public static void Hibernate() => SetSuspendState(true, false, false);

    public static void Shutdown() => RunShutdown("/s /t 0");

    public static void Restart() => RunShutdown("/r /t 0");

    public static void SignOut() => RunShutdown("/l");

    public static void Lock() => LockWorkStation();

    private static void RunShutdown(string args) =>
        Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false });

    [DllImport("user32.dll")]
    private static extern bool LockWorkStation();
}

/// <summary>
/// Tags finished files with Mark of the Web through IAttachmentExecute, which also runs the
/// installed antivirus scan, so Windows warns before opening a downloaded program just as it
/// does for browser downloads.
/// </summary>
public static class MarkOfTheWeb
{
    private static readonly Guid ClientGuid = new("5b0a6a4f-0cf1-4c39-9f4b-3a8e3e1b2f60");

    public static void Apply(string path, string sourceUrl, string? referrer)
    {
        try
        {
            var ae = (IAttachmentExecute)new AttachmentServices();
            try
            {
                var guid = ClientGuid;
                ae.SetClientGuid(ref guid);
                ae.SetLocalPath(path);
                ae.SetSource(sourceUrl);
                if (!string.IsNullOrEmpty(referrer)) ae.SetReferrer(referrer);
                ae.Save();
            }
            finally
            {
                Marshal.ReleaseComObject(ae);
            }
        }
        catch
        {
            WriteZoneIdentifier(path, sourceUrl, referrer);
        }
    }

    /// <summary>
    /// Marks a finished torrent: its file, or each file in its folder. There is no website to name
    /// as the source, so only the mark itself is written.
    /// </summary>
    public static void ApplyToTorrent(string path)
    {
        try
        {
            if (!Directory.Exists(path)) WriteZoneIdentifier(path, "about:internet", null);
            else foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                WriteZoneIdentifier(file, "about:internet", null);
        }
        catch (Exception e) { Log.Error("mark of the web", e); }
    }

    private static void WriteZoneIdentifier(string path, string sourceUrl, string? referrer)
    {
        try
        {
            var text = "[ZoneTransfer]\r\nZoneId=3\r\n"
                + (string.IsNullOrEmpty(referrer) ? "" : $"ReferrerUrl={referrer}\r\n")
                + $"HostUrl={sourceUrl}\r\n";
            File.WriteAllText(path + ":Zone.Identifier", text);
        }
        catch
        {
            // File systems without alternate data streams (FAT, network shares) cannot be marked.
        }
    }

    [ComImport, Guid("4125dd96-e03a-4103-8f70-e0597d803b9c")]
    private class AttachmentServices;

    [ComImport, Guid("73db1241-1e85-4581-8e4f-a81e1d0f8c57"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAttachmentExecute
    {
        void SetClientTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetClientGuid(ref Guid guid);
        void SetLocalPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void SetSource([MarshalAs(UnmanagedType.LPWStr)] string source);
        void SetReferrer([MarshalAs(UnmanagedType.LPWStr)] string referrer);
        [PreserveSig] int CheckPolicy();
        [PreserveSig] int Prompt(IntPtr hwnd, int prompt, out int action);
        void Save();
        [PreserveSig] int Execute(IntPtr hwnd, [MarshalAs(UnmanagedType.LPWStr)] string verb, out IntPtr process);
        [PreserveSig] int SaveWithUI(IntPtr hwnd);
        [PreserveSig] int ClearClientState();
    }
}

public static class Shell
{
    /// <summary>
    /// Opens a file or a link with its app. Null when that worked, else what went wrong; empty when
    /// the user answered No to Windows' own question, which needs no message.
    /// </summary>
    public static string? Open(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return null;
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { return ""; } // ERROR_CANCELLED
        catch (Exception e) { return e.Message; }
    }

    /// <summary>Whether a finished download, a file or a torrent's folder, is still there.</summary>
    public static bool Exists([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? path) =>
        !string.IsNullOrEmpty(path) && (File.Exists(path) || Directory.Exists(path));

    /// <summary>Opens Explorer with the file selected, or the folder if the file is gone. False when both are gone.</summary>
    public static bool ShowInFolder(string? file, string folder)
    {
        if (Exists(file))
            Process.Start("explorer.exe", $"/select,\"{file}\"");
        else if (Directory.Exists(folder))
            Process.Start("explorer.exe", $"\"{folder}\"");
        else return false;
        return true;
    }
}
