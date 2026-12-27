using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace OpenDownloadManager.Services;

/// <summary>
/// The icons Explorer shows: a thumbnail for finished files (a frame for videos, the picture for
/// images) and the file type's own icon for everything else, cached per extension.
/// </summary>
public static class FileIcons
{
    private static readonly Dictionary<string, Task<ImageSource?>> TypeIcons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A thumbnail of the finished file, or its type's icon.</summary>
    public static async Task<ImageSource?> ForAsync(string fileName, string? finishedPath, uint size = 48, bool folder = false)
    {
        if (folder) return await FolderIcon();
        if (!string.IsNullOrEmpty(finishedPath) && File.Exists(finishedPath))
        {
            // Programs carry their own icon; the thumbnail service often gives only the generic one.
            if (Path.GetExtension(finishedPath).Equals(".exe", StringComparison.OrdinalIgnoreCase)
                && await FromPngAsync(ShellIconPng(Path.GetFullPath(finishedPath), ofFile: true)) is { } own)
                return own;
            var thumb = await ThumbnailAsync(finishedPath, ThumbnailMode.SingleItem, size);
            if (thumb is not null) return thumb;
        }
        return await TypeIconAsync(Path.GetExtension(fileName), size);
    }

    /// <summary>Explorer's folder icon.</summary>
    public static Task<ImageSource?> FolderIcon()
    {
        lock (TypeIcons)
        {
            if (!TypeIcons.TryGetValue("folder", out var task)) TypeIcons["folder"] = task = FromPngAsync(ShellIconPng("folder", ofFile: false, folder: true));
            return task;
        }
    }

    public static Task<ImageSource?> TypeIconAsync(string extension, uint size = 48)
    {
        var ext = string.IsNullOrEmpty(extension) ? ".bin" : extension;
        lock (TypeIcons)
        {
            if (!TypeIcons.TryGetValue(ext, out var task))
            {
                task = LoadTypeIconAsync(ext, size);
                TypeIcons[ext] = task;
            }
            return task;
        }
    }

    /// <summary>
    /// The type's icon straight from the shell (SHGetFileInfo), which needs no real file and works
    /// for every extension, unlike thumbnails of an empty sample file.
    /// </summary>
    private static Task<ImageSource?> LoadTypeIconAsync(string ext, uint size) => FromPngAsync(ShellIconPng(ext, ofFile: false));

    private static async Task<ImageSource?> FromPngAsync(byte[]? png)
    {
        if (png is null) return null;
        try
        {
            var image = new BitmapImage();
            using var stream = new MemoryStream(png).AsRandomAccessStream();
            await image.SetSourceAsync(stream);
            Edges.AddOrUpdate(image, EdgeOf(png));
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageSource, object> Edges = [];

    /// <summary>How much of an icon's width is empty on its left, 0 to 1.</summary>
    public static double LeftEdge(ImageSource icon) => Edges.TryGetValue(icon, out var edge) ? (double)edge : 0;

    private static object EdgeOf(byte[] png)
    {
        using var bitmap = new System.Drawing.Bitmap(new MemoryStream(png));
        for (var x = 0; x < bitmap.Width; x++)
            for (var y = 0; y < bitmap.Height; y++)
                if (bitmap.GetPixel(x, y).A > 96) return (double)x / bitmap.Width;
        return 0.0;
    }

    /// <summary>The type's name as Explorer shows it ("Application", "PDF Document"), or null.</summary>
    public static string? TypeName(string fileName)
    {
        const uint SHGFI_TYPENAME = 0x400, SHGFI_USEFILEATTRIBUTES = 0x10, FILE_ATTRIBUTE_NORMAL = 0x80;
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext)) return null;
        var info = new SHFILEINFO();
        var ok = SHGetFileInfo("file" + ext, FILE_ATTRIBUTE_NORMAL, ref info, (uint)System.Runtime.InteropServices.Marshal.SizeOf<SHFILEINFO>(), SHGFI_TYPENAME | SHGFI_USEFILEATTRIBUTES);
        return ok == IntPtr.Zero || string.IsNullOrWhiteSpace(info.szTypeName) ? null : info.szTypeName;
    }

    /// <summary>A type's icon (<paramref name="ofFile"/> false: pass an extension) or a file's own.</summary>
    private static byte[]? ShellIconPng(string extOrPath, bool ofFile, bool folder = false)
    {
        const uint SHGFI_ICON = 0x100, SHGFI_LARGEICON = 0x0, SHGFI_USEFILEATTRIBUTES = 0x10;
        const uint FILE_ATTRIBUTE_NORMAL = 0x80, FILE_ATTRIBUTE_DIRECTORY = 0x10;
        var info = new SHFILEINFO();
        var ok = SHGetFileInfo(ofFile ? extOrPath : "file" + extOrPath, folder ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL, ref info, (uint)System.Runtime.InteropServices.Marshal.SizeOf<SHFILEINFO>(),
            SHGFI_ICON | SHGFI_LARGEICON | (ofFile ? 0 : SHGFI_USEFILEATTRIBUTES));
        if (ok == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
        try
        {
            using var icon = System.Drawing.Icon.FromHandle(info.hIcon);
            using var bitmap = icon.ToBitmap();
            using var ms = new MemoryStream();
            bitmap.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    private static async Task<ImageSource?> ThumbnailAsync(string path, ThumbnailMode mode, uint size)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumb = await file.GetThumbnailAsync(mode, size, ThumbnailOptions.UseCurrentScale);
            if (thumb is null || thumb.Size == 0) return null;
            var image = new BitmapImage();
            await image.SetSourceAsync(thumb);
            return image;
        }
        catch
        {
            return null;
        }
    }
}
