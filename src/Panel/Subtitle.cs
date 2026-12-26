using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Companion;

internal sealed class Subtitle : Window
{
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern nint GetStyle(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern nint SetStyle(nint window, int index, nint value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    readonly TextBlock words;
    readonly Queue<string> pages = new();
    long deadline;
    nint handle;
    Int32Rect previous;

    internal Subtitle()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        ShowActivated = ShowInTaskbar = Focusable = IsHitTestVisible = false;
        Background = Brushes.Transparent;
        Topmost = true;
        Width = 720;
        Height = 100;
        var shade = new LinearGradientBrush
        {
            StartPoint = new Point(0, .5), EndPoint = new Point(1, .5),
            GradientStops =
            {
                new(Colors.Transparent, 0), new(Color.FromArgb(135, 3, 9, 16), .22),
                new(Color.FromArgb(135, 3, 9, 16), .78), new(Colors.Transparent, 1)
            }
        };
        words = new TextBlock
        {
            Foreground = Brushes.White, FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontWeight = FontWeights.SemiBold, FontSize = 22, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, Width = 654, LineHeight = 33,
            Effect = new DropShadowEffect { ShadowDepth = 2, BlurRadius = 4, Opacity = 1 }
        };
        Content = new Viewbox
        {
            Stretch = Stretch.Uniform,
            Child = new Border { Width = 785, Height = 84, Background = shade, Child = words,
                Padding = new Thickness(0, 7, 0, 7) }
        };
        words.VerticalAlignment = VerticalAlignment.Center;
        SourceInitialized += (_, _) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT
            SetStyle(handle, -20, GetStyle(handle, -20) | (nint)0x080000A0);
        };
    }

    internal static IEnumerable<string> Pages(string text)
    {
        var chars = StringInfo.GetTextElementEnumerator(string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        var page = new StringBuilder();
        int units = 0;
        while (chars.MoveNext())
        {
            var c = chars.GetTextElement();
            units += c[0] < 128 ? 1 : 2;
            page.Append(c);
            if (units >= 84 || units >= 45 && "。！？!?；".Contains(c))
            {
                yield return page.ToString();
                page.Clear();
                units = 0;
            }
        }
        if (page.Length > 0) yield return page.ToString();
    }

    internal void Display(Int32Rect area, string text, int ms = 0)
    {
        pages.Clear();
        foreach (var page in Pages(Chat.Clip(text, 300))) pages.Enqueue(page);
        Next(ms);
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }
        Position(area);
        Opacity = 1;
    }

    void Next(int ms = 0)
    {
        if (!pages.TryDequeue(out var page)) { Dismiss(); return; }
        words.Inlines.Clear();
        words.Inlines.Add(new Run("鲸鲸  ") { Foreground = new SolidColorBrush(Color.FromRgb(107, 237, 219)) });
        words.Inlines.Add(new Run(page));
        deadline = Environment.TickCount64 + (ms > 0 ? ms : Math.Clamp(1300 + page.Length * 140, 3000, 8500));
    }

    void Position(Int32Rect area)
    {
        if (previous == area) return;
        previous = area;
        int width = Math.Min((int)(area.Width * .88), (int)(area.Height * .84));
        int height = Math.Max(1, width * 84 / 785);
        SetWindowPos(handle, -1, area.X + (area.Width - width) / 2,
            area.Y + (int)(area.Height * .84) - height / 2, width, height, 0x0010);
    }

    internal void Tick(Int32Rect area)
    {
        if (!IsVisible) return;
        Position(area);
        long remaining = deadline - Environment.TickCount64;
        if (remaining <= 0) Next();
        else if (pages.Count == 0 && remaining < 220) Opacity = remaining / 220d;
    }

    internal void Dismiss()
    {
        pages.Clear();
        if (IsVisible) Hide();
        previous = default;
    }
}

