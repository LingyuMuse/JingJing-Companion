using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Companion;

internal static class Game
{
    internal static string Parse(string data)
    {
        string[] values = data.Split(' ');
        if (values.Length != 4 || !int.TryParse(values[0], out int h) || !int.TryParse(values[1], out int m)
            || !int.TryParse(values[2], out int hp) || !int.TryParse(values[3], out int max)
            || h is < 0 or > 23 || m is < 0 or > 59 || max is < 1 or > 100000 || hp < 0 || hp > max)
            return "";
        return $"游戏时间 {h:00}:{m:00} · 生命 {hp}/{max}";
    }

    internal static string Read(Bridge session)
    {
        if (session.Pid <= 0 || !Path.IsPathFullyQualified(session.Directory) || session.Directory.StartsWith(@"\\"))
            return "";
        try
        {
            using var process = Process.GetProcessById(session.Pid);
            foreach (string folder in new[] { "mods/scripts", "scripts", "mods/plugins/scripts" })
            {
                var file = new FileInfo(Path.Combine(session.Directory, folder, "JingJing", "state.txt"));
                if (!file.Exists || file.Length > 64 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)
                    || file.LastWriteTimeUtc < process.StartTime.ToUniversalTime()
                    || (DateTime.UtcNow - file.LastWriteTimeUtc).TotalSeconds is < -1 or > 10) continue;
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                Span<byte> bytes = new byte[65];
                int count = stream.ReadAtLeast(bytes, bytes.Length, false);
                if (count is > 0 and <= 64) return Parse(System.Text.Encoding.ASCII.GetString(bytes[..count]));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        return "";
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Origin { public int X, Y; }
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint window, ref Origin point);
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint dc, int x, int y, int w, int h, nint src, int sx, int sy, uint operation);

    internal static bool Foreground(int pid, out Int32Rect area)
    {
        area = default;
        if (pid <= 0) return false;
        var hwnd = GetForegroundWindow();
        GetWindowThreadProcessId(hwnd, out uint owner);
        Origin point = new();
        if (owner != pid || !GetClientRect(hwnd, out var r) || r.Right < 160 || r.Bottom < 100
            || !ClientToScreen(hwnd, ref point)) return false;
        area = new Int32Rect(point.X, point.Y, r.Right, r.Bottom);
        return true;
    }

    internal static BitmapSource Capture(int pid)
    {
        var hwnd = GetForegroundWindow();
        GetWindowThreadProcessId(hwnd, out uint owner);
        Origin point = new();
        if (pid <= 0 || owner != pid || !GetClientRect(hwnd, out var r) || !ClientToScreen(hwnd, ref point)
            || r.Right < 64 || r.Bottom < 64 || (long)r.Right * r.Bottom > 36000000)
            throw new Hint("请在启动器启动的游戏窗口前台截图，或改用贴图。");
        nint screen = GetDC(0), dc = CreateCompatibleDC(screen), bitmap = CreateCompatibleBitmap(screen, r.Right, r.Bottom);
        nint old = SelectObject(dc, bitmap);
        try
        {
            if (screen == 0 || dc == 0 || bitmap == 0 || old == 0 || hwnd != GetForegroundWindow()
                || !BitBlt(dc, 0, 0, r.Right, r.Bottom, screen, point.X, point.Y, 0x00CC0020)
                || hwnd != GetForegroundWindow()) throw new Hint("截图失败，请改用贴图。");
            SelectObject(dc, old);
            return Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        finally
        {
            SelectObject(dc, old);
            DeleteObject(bitmap);
            DeleteDC(dc);
            ReleaseDC(0, screen);
        }
    }

    internal static byte[] Encode(BitmapSource source)
    {
        if ((long)source.PixelWidth * source.PixelHeight > 36000000) throw new Hint("图片过大，请裁剪后重试。");
        double scale = Math.Min(1, 1024d / Math.Max(source.PixelWidth, source.PixelHeight));
        if (scale < 1) source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        var jpeg = new JpegBitmapEncoder { QualityLevel = 77 };
        jpeg.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0)));
        using var bytes = new MemoryStream();
        jpeg.Save(bytes);
        return bytes.ToArray();
    }
}
