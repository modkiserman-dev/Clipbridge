using System.Collections.Concurrent;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ClipBridge;

/// <summary>
/// The thumbnails File Explorer shows (photos, PDF pages, video frames, program icons), taken from the Windows shell.
/// They are made one at a time on a background thread, so the file list stays responsive.
/// </summary>
static class ShellThumbnails
{
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeSize { public int Width, Height; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr handle);

    static readonly BlockingCollection<(string Path, int Size, Action<Image?> Done)> queue = new();
    static readonly object startLock = new();
    static Thread? worker;

    /// <summary>Makes a thumbnail in the background and calls <paramref name="done"/> on the background thread (null when there is none).</summary>
    public static void Request(string path, int size, Action<Image?> done)
    {
        lock (startLock)
        {
            if (worker == null)
            {
                // Some thumbnail makers only work on a single-threaded apartment thread, like Explorer's own.
                worker = new Thread(() => { foreach (var (p, s, d) in queue.GetConsumingEnumerable()) d(Get(p, s)); }) { IsBackground = true, Name = "Thumbnails" };
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
            }
        }
        queue.Add((path, size, done));
    }

    /// <summary>The shell's picture for a file, at most <paramref name="size"/> pixels on its longer side, or null.</summary>
    public static Image? Get(string path, int size)
    {
        if (!OperatingSystem.IsWindows()) return null;
        IShellItemImageFactory? factory = null;
        IntPtr bitmap = IntPtr.Zero;
        try
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out factory);
            // Flags 0: a thumbnail where the file type has one, otherwise its icon, scaled to fit.
            if (factory.GetImage(new NativeSize { Width = size, Height = size }, 0, out bitmap) != 0 || bitmap == IntPtr.Zero) return null;
            return ToImage(bitmap);
        }
        catch { return null; }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (factory != null) Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>
    /// Image.FromHbitmap drops transparency, which leaves black corners around icons. The same bytes are read again with
    /// their alpha channel; pictures whose alpha is 0 everywhere (many photo thumbnails) are kept as they are.
    /// </summary>
    static Image ToImage(IntPtr handle)
    {
        using var opaque = Image.FromHbitmap(handle);
        if (Image.GetPixelFormatSize(opaque.PixelFormat) != 32) return new Bitmap(opaque);
        var data = opaque.LockBits(new Rectangle(0, 0, opaque.Width, opaque.Height), ImageLockMode.ReadOnly, opaque.PixelFormat);
        try
        {
            bool alpha = false;
            for (int y = 0; y < data.Height && !alpha; y++)
                for (int x = 0; x < data.Width; x++)
                    if (Marshal.ReadByte(data.Scan0, y * data.Stride + x * 4 + 3) != 0) { alpha = true; break; }
            if (alpha)
            {
                using var view = new Bitmap(data.Width, data.Height, data.Stride, PixelFormat.Format32bppPArgb, data.Scan0);
                return new Bitmap(view);
            }
        }
        finally { opaque.UnlockBits(data); }
        return new Bitmap(opaque);
    }

    // Thumbnails already made, kept for the list's next refresh. Only touched on the UI thread.
    static readonly Dictionary<string, Image> cache = new();

    public static string Key(FileInfo file, int size) => $"{file.FullName}|{file.LastWriteTimeUtc.Ticks}|{file.Length}|{size}";

    public static Image? Cached(string key) => cache.TryGetValue(key, out var image) ? image : null;

    public static void Remember(string key, Image image)
    {
        // Rows may still be drawing older pictures, so they are left to the garbage collector rather than disposed here.
        if (cache.Count > 600) cache.Clear();
        cache[key] = image;
    }
}
