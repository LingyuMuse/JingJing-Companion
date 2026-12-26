using System.IO;
using System.Reflection;
using LauncherVI.Plugins;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

namespace Companion.CardChecks;

public class Stub : DispatchProxy
{
    public static string Plugin = "";
    public static string Notice = "";
    public static Brush Palette(string key) => new SolidColorBrush(key switch
    {
        ThemeBrushKeys.Text => Colors.White,
        ThemeBrushKeys.Muted => Colors.LightGray,
        ThemeBrushKeys.Accent => Windows.UI.Color.FromArgb(255,38,135,197),
        ThemeBrushKeys.Line => Colors.DimGray,
        _ => Windows.UI.Color.FromArgb(255,45,61,79)
    });

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case "get_Files": return Create<IFilePickerService, Stub>();
            case "get_Window": return Create<IHostWindowState, Stub>();
            case "get_IsMinimized": return false;
            case "get_Storage": return Create<IStorageService, Stub>();
            case "get_Directory": return Path.Combine(Plugin, "data");
            case "TryReadText": args![1] = ""; return false;
            case "ShowNotice": Notice = (string)args![1]!; return null;
            case "Brush": return Palette((string)args![0]!);
            case "PlaySound": return null;
            default: throw new NotSupportedException(method.Name);
        }
    }
}

public sealed partial class App : Application
{
    public App() => InitializeComponent();

    static IEnumerable<T> Find<T>(DependencyObject root) where T : FrameworkElement
    {
        if (root is T match) yield return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); ++i)
            foreach (var child in Find<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    static async Task Snapshot(UIElement element, string file)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        var bytes = await bitmap.GetPixelsAsync();
        using var fs = File.Create(file);
        using var stream = fs.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        if (bytes.Length == 0) throw new Exception($"empty screenshot of {file}");
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96,
            System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(bytes));
        await encoder.FlushAsync();
    }

    static void Click(Button b) =>
        ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)).Invoke();

    // Sample the blank area to the right of the labels, away from rounded corners.
    static async Task CheckHoverExit(StackPanel list, string output)
    {
        Button Item(string id) => Find<Button>(list).Single(b =>
            AutomationProperties.GetAutomationId(b) == "Companion." + id);
        var options = Item("options");
        var keys = Item("keys");
        static void State(Button b, string state)
        {
            if (!VisualStateManager.GoToState(b, state, true)) throw new Exception("Missing " + state);
        }
        async Task<(uint Options, uint Keys)> Sample()
        {
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(list);
            var bytes = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(
                await bitmap.GetPixelsAsync());
            uint ColorAt(Button row)
            {
                var point = row.TransformToVisual(list).TransformPoint(new(row.ActualWidth - 16, row.ActualHeight / 2));
                int x = (int)(point.X * bitmap.PixelWidth / list.ActualWidth);
                int y = (int)(point.Y * bitmap.PixelHeight / list.ActualHeight);
                return BitConverter.ToUInt32(bytes, 4 * (y * bitmap.PixelWidth + x));
            }
            return (ColorAt(options), ColorAt(keys));
        }
        var idle = await Sample();
        State(options, "PointerOver");
        await Task.Delay(130);
        var hover = await Sample();
        if (idle.Options == hover.Options || idle.Keys != hover.Keys) throw new Exception("Invalid hover baseline");
        var presenter = Find<ContentPresenter>(options).First();
        var log = new List<string> { $"Idle {idle.Options:X8}, hover {hover.Options:X8}, transition {presenter.BackgroundTransition?.Duration}" };
        State(options, "Normal");
        State(keys, "PointerOver");
        bool stable = true;
        for (int i = 0; i < 9; ++i)
        {
            var frame = await Sample();
            log.Add($"Options {frame.Options:X8}, keys {frame.Keys:X8}");
            stable &= frame.Options == idle.Options && frame.Keys == hover.Options;
            if (i == 0) await Snapshot(list, Path.Combine(output, "options-to-keys.png"));
            await Task.Delay(12);
        }
        State(keys, "Normal");
        File.WriteAllLines(Path.Combine(output, "hover-exit.txt"), log);
        if (!stable || (await Sample()) != idle || presenter.BackgroundTransition != null)
            throw new Exception("Background transition persisted on menu exit");
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var argv = Environment.GetCommandLineArgs();
        if (argv.Length < 3) { Exit(); return; }
        Stub.Plugin = argv[1];
        var output = Directory.CreateDirectory(argv[2]).FullName;
        var status = Path.Combine(output, "status.txt");
        var dll = Path.Combine(Stub.Plugin, "Companion.Plugin.dll");
        var loader = new LauncherVI.PluginLoadContext(dll, _ => true);
        var widget = (ILauncherPlugin)Activator.CreateInstance(loader.LoadManaged(dll).GetType("Companion.Widget", true)!)!;
        try
        {
            File.WriteAllText(status, "Starting");
            var window = new Window { Title = "鲸鲸陪玩 · 小组件测试" };
            var layer = new Canvas { RequestedTheme = ElementTheme.Dark, Background = new SolidColorBrush(Colors.Black) };
            widget.Initialize(DispatchProxy.Create<IPluginHost, Stub>());
            var descriptor = ((IWidgetProvider)widget).GetWidgets().Single();
            var node = descriptor.Render!(null!)!;
            var renderer = new UiNodeRenderer(Stub.Palette, new UiNodeRenderOptions
                { Command = (id,arg) => ((ICommandProviderV10)widget).TryExecuteCommand(id,arg) });
            var card = new Border { Child = renderer.Render(node), Padding = new Thickness(14,11,14,12),
                Width = 290, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255,42,48,60)),
                CornerRadius = new CornerRadius(10) };
            Canvas.SetLeft(card, 24);
            Canvas.SetTop(card, 240);
            layer.Children.Add(card);
            var overlay = ((IOverlaySurfaceProvider)widget).CreateOverlay(DispatchProxy.Create<IOverlayContext, Stub>())!;
            layer.Children.Add(overlay);
            layer.SizeChanged += (_, _) => { overlay.Width = layer.ActualWidth; overlay.Height = layer.ActualHeight; };
            window.Content = layer;
            window.AppWindow.Resize(new(1440,980));
            window.Activate();
            await Task.Delay(400);
            var more = Find<Button>(card).Single(b => AutomationProperties.GetAutomationId(b) == "Companion.More");
            if (more.CornerRadius.TopLeft > 9 || more.ActualHeight < 24 || more.ActualWidth < 28)
                throw new Exception("More button should be a rounded rectangle");
            await Snapshot(card, Path.Combine(output, "card.png"));
            async Task<FlyoutPresenter> Popup(string needle)
            {
                for (int i = 0; i < 60; ++i)
                {
                    await Task.Delay(80);
                    var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(layer.XamlRoot);
                    var popup = popups.SelectMany(p => Find<FlyoutPresenter>(p.Child))
                        .FirstOrDefault(p => Find<TextBlock>(p).Any(t => t.Text == needle));
                    if (popup != null) return popup;
                    if (Stub.Notice != "") throw new Exception(Stub.Notice);
                }
                throw new Exception("Missing popup: " + needle);
            }
            void CheckPosition(FlyoutPresenter popup)
            {
                var bounds = popup.TransformToVisual(layer).TransformBounds(new(0, 0, popup.ActualWidth, popup.ActualHeight));
                var anchor = more.TransformToVisual(layer).TransformBounds(new(0,0,more.ActualWidth,more.ActualHeight));
                File.AppendAllText(status, $"\n({bounds.X:F0},{bounds.Y:F0}) {bounds.Width:F0}x{bounds.Height:F0}, button ({anchor.X:F0},{anchor.Y:F0})");
                if (bounds.Left < -2 || bounds.Top < -2 || bounds.Right > layer.ActualWidth + 2 || bounds.Bottom > layer.ActualHeight + 2 ||
                    bounds.Left > anchor.Right + 30 || bounds.Right < anchor.Left - 30 ||
                    bounds.Top > anchor.Bottom + 30 || bounds.Bottom < anchor.Top - 30)
                    throw new Exception("Popup not beside the widget or clipped");
            }
            foreach (string id in new[] { "configure", "reply", "voice", "keys", "options" })
            {
                Click(more);
                var menu = await Popup("模型与 API");
                CheckPosition(menu);
                if (id == "configure")
                {
                    ((StackPanel)menu.Content).Background = card.Background;
                    await Snapshot((UIElement)menu.Content, Path.Combine(output, "menu.png"));
                    await CheckHoverExit((StackPanel)menu.Content, output);
                    File.AppendAllText(status, "\nPASS options -> keys -> neutral");
                    foreach (var row in Find<Button>(menu).Where(b => AutomationProperties.GetAutomationId(b).StartsWith("Companion.")))
                    {
                        var before = row.ActualHeight;
                        VisualStateManager.GoToState(row, "PointerOver", true);
                        await Task.Delay(80);
                        if (AutomationProperties.GetAutomationId(row) == "Companion.reply")
                            await Snapshot((UIElement)menu.Content, Path.Combine(output, "hover.png"));
                        if (!row.IsLoaded || row.Opacity != 1 || row.ActualHeight != before || !menu.IsLoaded)
                            throw new Exception("Unstable hover");
                        VisualStateManager.GoToState(row, "Normal", true);
                    }
                    File.AppendAllText(status, "\nPASS hover states");
                }
                var button = Find<Button>(menu).Single(b => AutomationProperties.GetAutomationId(b) == "Companion." + id);
                Click(button);
                FlyoutPresenter? form = null;
                for (int i = 0; i < 50 && form == null; i++)
                {
                    await Task.Delay(100);
                    form = VisualTreeHelper.GetOpenPopupsForXamlRoot(layer.XamlRoot)
                        .SelectMany(p => Find<FlyoutPresenter>(p.Child))
                        .FirstOrDefault(p => Find<Button>(p).Any(b => b.Content as string == "取消"));
                    if (Stub.Notice != "") throw new Exception(Stub.Notice);
                }
                if (form == null) throw new Exception("No settings for " + id);
                await Task.Delay(280);
                CheckPosition(form);
                if (!form.IsHitTestVisible || form.ActualWidth < 220 || form.ActualHeight < 120)
                    throw new Exception("Form is not usable");
                ((StackPanel)form.Content).Background = card.Background;
                await Snapshot((UIElement)form.Content, Path.Combine(output, id + ".png"));
                if (id == "configure")
                {
                    var inputs = Find<TextBox>(form).ToList();
                    inputs.Single(b => (string)b.Header == "API 地址").Text = "https://example.invalid/v1";
                    inputs.Single(b => (string)b.Header == "模型 ID").Text = "test";
                }
                if (id == "keys")
                {
                    Button Get(string suffix) => Find<Button>(form).Single(b =>
                        AutomationProperties.GetAutomationId(b) == "Companion." + suffix);
                    string Value(int i) => (string)Get("Key" + i).Content;
                    if (argv.Contains("--manual-keys"))
                    {
                        // Keep the host alive even if switching windows dismissed the flyout.
                        var done = new TaskCompletionSource();
                        window.Closed += (_, _) => done.TrySetResult();
                        await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromMinutes(2)));
                        File.AppendAllText(status, "\nManual capture finished");
                        widget.Shutdown();
                        Exit();
                        return;
                    }
                    async Task Bind(int i, int key)
                    {
                        Click(Get("Key" + i));
                        await Task.Delay(90);
                        if (Value(i) != "请按下新键…") throw new Exception("Not listening");
                        form.Content.GetType().GetMethod("CaptureKey", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(form.Content, [key]);
                    }
                    if (Find<ComboBox>(form).Any() || Value(0) != "鼠标侧键 1" || Value(1) != "鼠标侧键 2" || Value(2) != "F9")
                        throw new Exception("Wrong key defaults");
                    await Bind(0, 0x56);
                    await Bind(1, 117);
                    await Bind(2, 27);
                    if (Value(0) != "V" || Value(1) != "F6" || Value(2) != "F9") throw new Exception("Bind or escape failed");
                    await Bind(2, 0x56);
                    Click(Find<Button>(form).Single(b => b.Content as string == "应用"));
                    await Task.Delay(150);
                    if (!Find<TextBlock>(form).Any(t => t.Text.Contains("不同的按键"))) throw new Exception("Missing validation");
                    Click(Get("Reset2"));
                    await Task.Delay(100);
                    if (Value(0) != "V" || Value(1) != "F6" || Value(2) != "F9") throw new Exception("Individual reset failed");
                    await Snapshot((UIElement)form.Content, Path.Combine(output, "rebind.png"));
                }
                Click(Find<Button>(form).Single(b => b.Content as string == "应用"));
                await Task.Delay(430);
                if (form.IsLoaded) throw new Exception("Did not close " + id);
                File.AppendAllText(status, "\nPASS " + id);
            }
            Click(more);
            var settingsMenu = await Popup("模型与 API");
            Click(Find<Button>(settingsMenu).Single(b => AutomationProperties.GetAutomationId(b) == "Companion.keys"));
            var reopened = await Popup("按住说话");
            if (!Find<Button>(reopened).Any(b => b.Content as string == "V") ||
                !Find<Button>(reopened).Any(b => b.Content as string == "F6")) throw new Exception("Bindings lost");
            Click(Find<Button>(reopened).Single(b => b.Content as string == "取消"));
            await Task.Delay(150);
            File.AppendAllText(status, "\nPASS key capture, Esc, conflicts, individual reset, reopen");
            Canvas.SetLeft(card, layer.ActualWidth - card.Width - 20);
            Canvas.SetTop(card, layer.ActualHeight - card.ActualHeight - 12);
            layer.UpdateLayout();
            Click(more);
            var bottomMenu = await Popup("模型与 API");
            CheckPosition(bottomMenu);
            Click(Find<Button>(bottomMenu).Single(b => AutomationProperties.GetAutomationId(b) == "Companion.voice"));
            await Task.Delay(300);
            var bottomVoice = await Popup("游戏语音");
            CheckPosition(bottomVoice);
            Click(Find<Button>(bottomVoice).Single(b => b.Content as string == "取消"));
            await Task.Delay(180);
            File.AppendAllText(status, "\nPASS bottom right");
            var ask = Find<Button>(card).Single(b => Find<TextBlock>(b).Any(t => t.Text == "向鲸鲸提问") || b.Content as string == "向鲸鲸提问");
            Click(ask);
            var chat = await Popup("鲸鲸陪玩");
            CheckPosition(chat);
            if (!Find<TextBox>(chat).Any(b => b.PlaceholderText.Contains("输入问题"))) throw new Exception("Missing chat input");
            ((StackPanel)chat.Content).Background = card.Background;
            await Snapshot((UIElement)chat.Content, Path.Combine(output, "chat.png"));
            File.AppendAllText(status, "\nPASS inline chat\nOK");
        }
        catch (Exception ex) { File.AppendAllText(status, "\n"+ex); Environment.ExitCode = 1; }
        widget.Shutdown();
        loader.Unload();
        Exit();
    }
}
