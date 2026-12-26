using LauncherVI.Plugins;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Companion;

public sealed partial class Widget : IOverlaySurfaceProvider, ILauncherPlugin, IWidgetProvider, ICommandProviderV10, ILaunchObserver
{
    const string SettingsFile = "provider.dat";
    IPluginHost? host;
    Process? panel;
    int pid;
    string workingDirectory = "";
    readonly object gate = new();

    public void Initialize(IPluginHost host) => this.host = host;

    public IEnumerable<WidgetDescriptor> GetWidgets()
    {
        yield return new WidgetDescriptor
        {
            Id = "guide", Title = "鲸鲸陪玩", Glyph = "\uE8F2", BuiltInSurfaceOnly = true,
            PreferredWidth = 290, PreferredHeight = 108, HideHeader = true,
            Render = _ => Card()
        };
    }

    internal const string MoreId = "Companion.More";
    internal static readonly (string Id, string Title, string Icon)[] Pages =
    [
        ("configure", "模型与 API", "\uE968"),
        ("reply", "陪玩模式", "\uE8BD"),
        ("voice", "游戏语音", "\uE720"),
        ("keys", "快捷键", "\uE765"),
        ("options", "请求参数", "\uE9E9")
    ];

    static UiNode Card() => new()
    {
        Spacing = 9,
        Children =
        [
            new() { Kind = "row", Spacing = 8, Children =
            [
                new() { Kind = "icon", Glyph = "\uE8F2", Tone = "accent", FontSize = 16 },
                new() { Kind = "text", Text = "鲸鲸陪玩", Weight = "semibold", FontSize = 15 },
                new() { Kind = UiNodeKindName.MenuButton, AutomationId = MoreId, Tooltip = "陪玩设置", Command = "menu",
                    Children = [new() { Kind = UiNodeKindName.Icon, Glyph = "\uE712", FontSize = 15 }] }
            ]},
            new() { Kind = "row", Spacing = 12, Children =
            [
                new() { Kind = "button", Text = "向鲸鲸提问", FontSize = 12, Command = "show", Variant = "accent" },
                new() { Kind = "text", Text = "Ctrl + Alt + J", Tone = "muted", FontSize = 12 }
            ]}
        ]
    };

    public bool TryExecuteCommand(string commandId, string? argument)
    {
        if (commandId == "menu") { OpenMenu(); return true; }
        if (commandId != "show" && !Pages.Any(p => p.Id == commandId)) return false;
        lock (gate)
        {
            if (host is null) return true;
            try
            {
                if (panel is null || panel.HasExited)
                {
                    Disconnect();
                    string data = host.Storage.Directory;
                    if (!Path.IsPathFullyQualified(data) || Path.GetFileName(data) != "data")
                        throw new IOException();
                    string exe = Path.Combine(Path.GetDirectoryName(data)!, "panel", "Companion.Panel.exe");
                    var start = new ProcessStartInfo(exe)
                    {
                        UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)!,
                        RedirectStandardInput = true, RedirectStandardOutput = true,
                        StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
                    };
                    panel = Process.Start(start) ?? throw new IOException();
                    panel.OutputDataReceived += Receive;
                    panel.BeginOutputReadLine();
                    if (host.Storage.TryReadText(SettingsFile, out string blob) && blob.Length is > 0 and <= 16384)
                        Send(new("load", Payload: blob));
                }
                Sync(commandId == "show" ? "show" : "session");
                if (commandId != "show") Send(new("edit", Payload: commandId));
            }
            catch
            {
                Disconnect();
                host.ShowNotice("鲸鲸陪玩", "陪玩服务未启动，请检查 panel 文件夹和 .NET 8 桌面运行时。");
            }
        }
        return true;
    }

    void Receive(object sender, DataReceivedEventArgs e)
    {
        lock (gate)
        {
            if (sender != panel || host is null) return;
            if (e.Data is null) { Disconnect(); return; }
            if (e.Data.Length > 4 * 1024 * 1024) return; // includes an optional resized JPEG preview
            try
            {
                var reply = JsonSerializer.Deserialize<Bridge>(e.Data);
                if (reply?.Action is "editor" or "error" or "applied" or "chat" or "toggle" or "update" or "trialResult")
                {
                    DispatchEditor(sender, reply);
                    return;
                }
                if (reply?.Action is not ("saveEditor" or "forget") || reply.Payload.Length > 16384) return;
                bool ok = reply.Action == "forget" ? host.Storage.TryDelete(SettingsFile)
                    : host.Storage.TryWriteText(SettingsFile, reply.Payload);
                if (reply.Action == "saveEditor") Send(new(ok ? "editorSaved" : "editorDenied"));
                else Send(new(ok ? "saved" : "denied"));
            }
            catch { Disconnect(); }
        }
    }

    void Send(Bridge message) => panel!.StandardInput.WriteLine(JsonSerializer.Serialize(message));

    void Sync(string action)
    {
        if (panel is null || host is null) return;
        string title = "";
        try { title = host.Launcher.SaveSlots.FirstOrDefault(s => s.IsActive)?.Title ?? ""; }
        catch { /* A missing save must not prevent chat. */ }
        Send(new(action, pid, workingDirectory, title[..Math.Min(80, title.Length)]));
    }

    public void OnGameLaunching(LaunchSessionInfo session) { }
    public void OnGameStarted(LaunchSessionInfo session) => Update(session.ProcessId, session.WorkingDirectory);
    public void OnGameExited(GameExitInfo session) => Update(0, "");

    void Update(int processId, string directory)
    {
        lock (gate)
        {
            pid = processId;
            workingDirectory = directory;
            try { Sync("session"); } catch { Disconnect(); }
        }
    }

    void Disconnect()
    {
        var old = panel;
        panel = null;
        if (old is null) return;
        old.OutputDataReceived -= Receive;
        try { old.StandardInput.Close(); } catch (IOException) { }
        old.Dispose();
    }

    public void Shutdown()
    {
        CloseEditor();
        lock (gate) { host = null; Disconnect(); }
    }
}
