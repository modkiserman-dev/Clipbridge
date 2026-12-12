using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace ClipBridge;

public static class WindowsClipboard
{
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    public static uint Sequence => GetClipboardSequenceNumber();

    /// <summary>Puts text or an image on the clipboard (as PNG and bitmap so every app can paste it). Retries while another app holds it.</summary>
    public static async Task Write(string mime, byte[] data)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (mime == "text/plain") Clipboard.SetDataObject(Encoding.UTF8.GetString(data), true, 3, 80);
                else
                {
                    using var input = new MemoryStream(data);
                    using var bitmap = new Bitmap(input);
                    byte[] png = data;
                    if (mime != "image/png")
                    {
                        using var converted = new MemoryStream();
                        bitmap.Save(converted, ImageFormat.Png);
                        png = converted.ToArray();
                    }
                    var obj = new DataObject();
                    obj.SetData(DataFormats.Bitmap, true, bitmap);
                    obj.SetData("PNG", false, new MemoryStream(png));
                    Clipboard.SetDataObject(obj, true, 3, 80);
                }
                return;
            }
            catch (ExternalException) when (attempt < 5) { await Task.Delay(150); }
        }
    }

    /// <summary>
    /// True when the app that copied asked clipboard tools to leave the content alone, as password managers do: Windows'
    /// own clipboard history and cloud clipboard honor the same marks.
    /// </summary>
    public static bool IsSensitive()
    {
        try
        {
            var obj = Clipboard.GetDataObject();
            if (obj == null) return false;
            if (obj.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || obj.GetDataPresent("Clipboard Viewer Ignore")) return true;
            // These two hold a 4-byte number; 0 means "do not keep" / "do not upload".
            foreach (string format in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
                if (obj.GetDataPresent(format) && obj.GetData(format) is MemoryStream s && s.Length >= 4 && BitConverter.ToInt32(s.ToArray(), 0) == 0) return true;
        }
        catch { }
        return false;
    }

    /// <summary>Reads the current clipboard as PNG or text. Returns null when it holds something else.</summary>
    public static (string Mime, byte[] Data)? Read()
    {
        var obj = Clipboard.GetDataObject();
        if (obj == null) return null;
        if (obj.GetDataPresent("PNG") && obj.GetData("PNG") is MemoryStream pngStream)
        {
            byte[] png = pngStream.ToArray();
            if (png.Length > 8 && png[0] == 137 && png[1] == 80) return ("image/png", png);
        }
        if (Clipboard.ContainsImage())
        {
            using var image = Clipboard.GetImage();
            if (image != null)
            {
                if ((long)image.Width * image.Height > Protocol.MaxPixels) throw new InvalidDataException("이미지 해상도가 너무 큽니다.");
                using var ms = new MemoryStream();
                image.Save(ms, ImageFormat.Png);
                return ("image/png", ms.ToArray());
            }
        }
        if (Clipboard.ContainsText())
        {
            string text = Clipboard.GetText();
            if (!string.IsNullOrEmpty(text)) return ("text/plain", Encoding.UTF8.GetBytes(text));
        }
        return null;
    }
}
