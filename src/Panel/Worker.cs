using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Companion;

// Message-only worker. The only visible WPF visual is the non-activating in-game subtitle.
public partial class Guide : DispatcherObject
{
    readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    Bridge session = new("session");
    Provider? provider, pendingSave;
    int revision;
    bool remember, closed, readingText;
    int Mode => provider?.Mode ?? 0;
    Turn? last;
    byte[]? photo;
    CancellationTokenSource? sending;
    bool Busy => sending != null || readingText || VoiceBusy || pendingSave != null;
    string status = "", partialAnswer = "", question = "", facts = "";

    [STAThread]
    public static void Main()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return;
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
        Console.SetIn(new StreamReader(Console.OpenStandardInput(), Encoding.UTF8));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var guide = new Guide();
        app.Startup += (_, _) => { _ = Task.Run(guide.ReadHost); };
        app.Run();
    }

    public Guide() => voiceTimer.Tick += (_, _) => PollVoice();

    async Task ReadHost()
    {
        try
        {
            while (await Console.In.ReadLineAsync() is { } line)
            {
                var message = JsonSerializer.Deserialize<Bridge>(line);
                if (message != null) await Dispatcher.InvokeAsync(() => Receive(message));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException) { }
        finally { if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.BeginInvoke(new Action(Close)); }
    }

    void Close()
    {
        closed = true;
        CloseVoice();
        sending?.Cancel();
        client.Dispose();
        UnbindKeys();
        Silence();
        Application.Current.Shutdown();
    }

    void Store(Bridge message)
    {
        if (closed) return;
        try { Console.WriteLine(JsonSerializer.Serialize(message)); }
        catch (IOException) { Dispatcher.BeginInvoke(new Action(Close)); }
    }

    void Receive(Bridge message)
    {
        try
        {
            switch (message.Action)
            {
                case "load":
                    var data = ProtectedData.Unprotect(Convert.FromBase64String(message.Payload), null,
                        DataProtectionScope.CurrentUser);
                    var saved = JsonSerializer.Deserialize<Provider>(data) ?? throw new JsonException();
                    saved.Endpoint();
                    saved.Voice?.Validate(saved);
                    provider = saved;
                    remember = true;
                    BindKeys();
                    return;
                case "editorSaved":
                    if (pendingSave is { } profile)
                    {
                        pendingSave = null;
                        CommitEditor(profile, true);
                    }
                    return;
                case "editorDenied":
                    pendingSave = null;
                    throw new Hint("保存失败，请检查存储权限或取消勾选加密保存。");
                case "forget":
                    if (Busy) throw new Hint("请先完成当前操作。");
                    Store(new("forget"));
                    return;
                case "denied": throw new Hint("删除失败，请检查插件存储权限。");
                case "saved":
                    remember = false;
                    provider = null;
                    revision++;
                    ResetChat();
                    MonitorVoice();
                    UnbindKeys();
                    Store(new("applied"));
                    return;
                case "edit":
                    OpenEditor(message.Payload);
                    return;
                case "apply": case "trial":
                    if (Busy) throw new Hint("请等当前操作完成后再应用。");
                    var edit = JsonSerializer.Deserialize<Edit>(message.Payload) ?? throw new JsonException();
                    var next = edit.Resolve(provider, revision);
                    if (message.Action == "trial") StartVoice(next, VoiceUse.Trial);
                    else if (edit.Remember)
                    {
                        var encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(next), null,
                            DataProtectionScope.CurrentUser);
                        if (encrypted.Length > 12000) throw new Hint("配置过长，无法加密保存。");
                        pendingSave = next;
                        Store(new("saveEditor", Payload: Convert.ToBase64String(encrypted)));
                    }
                    else CommitEditor(next, false);
                    return;
                case "finishTrial": if (voiceUse == VoiceUse.Trial && recorder != null) ReleaseVoice(); return;
                case "cancelTrial": if (voiceUse == VoiceUse.Trial) AbortVoice(); return;
                case "finishDictation": if (voiceUse == VoiceUse.Dictation && recorder != null) ReleaseVoice(); return;
                case "cancelDictation": if (voiceUse == VoiceUse.Dictation) AbortVoice(); return;
                case "show": case "session":
                    if (session.Pid != message.Pid)
                    {
                        AbortVoice();
                        sending?.Cancel();
                        ResetChat();
                    }
                    session = message;
                    MonitorVoice();
                    var live = Game.Read(session);
                    var save = string.IsNullOrWhiteSpace(session.Save) ? "" : "所选存档 " + Chat.Clip(session.Save.Trim(), 40);
                    facts = string.Join(" · ", new[] { save, live }.Where(s => s.Length > 0));
                    if (message.Action == "show") ShowChat();
                    else Publish();
                    return;
                case "stop": sending?.Cancel(); Silence(); return;
            }
            if (provider == null || Busy) { Publish(); return; }
            switch (message.Action)
            {
                case "ask": Submit(JsonSerializer.Deserialize<Prompt>(message.Payload)!); return;
                case "clear": ResetChat(); break;
                case "drop": photo = null; status = ""; break;
                case "paste": Preview(Clipboard.GetImage); return;
                case "ocr": ReadText(message.Payload); return;
                case "dictate":
                    if (message.Payload.Length >= 600) throw new Hint("输入框已满，请先精简文字。");
                    StartVoice(provider, VoiceUse.Dictation, draft: message.Payload);
                    return;
            }
            Publish();
        }
        catch (Hint ex) { Store(new("error", Payload: ex.Message)); }
        catch { Store(new("error", Payload: "操作未完成，请检查配置。")); }
    }

    void CommitEditor(Provider next, bool persist)
    {
        if (provider == null || next.Endpoint() != provider.Endpoint() || next.Model != provider.Model || next.Key != provider.Key)
            ResetChat();
        if (!next.ReadAloud) Silence();
        provider = next;
        remember = persist;
        revision++;
        MonitorVoice();
        BindKeys();
        Store(new("applied"));
    }

    void OpenEditor(string page) =>
        Store(new("editor", Payload: JsonSerializer.Serialize(Edit.From(page, provider, remember, revision))));

    void ShowChat()
    {
        if (provider == null) OpenEditor("configure");
        else Publish("chat", true);
    }

    void Publish(string action = "update", bool picture = false, string? draft = null)
    {
        var view = new ChatView(sending == null ? last?.Question ?? "" : question,
            sending == null ? last?.Answer ?? "" : partialAnswer, status, facts, Busy, sending != null,
            photo != null, picture && photo != null ? Convert.ToBase64String(photo) : null, draft,
            provider?.Voice?.Route ?? SpeechRoute.Shared, voiceUse == VoiceUse.Dictation,
            voiceUse == VoiceUse.Dictation && recorder != null);
        Store(new(action, Payload: JsonSerializer.Serialize(view)));
    }

    void ResetChat()
    {
        Silence();
        last = null;
        photo = null;
        status = question = partialAnswer = "";
    }

    void Preview(Func<BitmapSource?> capture)
    {
        if (Busy || provider == null) return;
        photo = null;
        try
        {
            photo = Game.Encode(capture() ?? throw new Hint("剪贴板中没有图片。"));
            status = "图片未上传，请核对后再发送。";
        }
        catch (Hint ex) { status = ex.Message; }
        catch { status = "无法获取图片。"; }
        Publish("chat", true);
    }

    async void Submit(Prompt request)
    {
        if (provider == null || Busy) return;
        question = request.Text.Trim();
        var image = request.Picture ? photo : null;
        if (question == "" && image != null) question = "看图告诉我下一步怎么做？";
        if (question == "") { status = "先输入问题或附上一张图片。"; Publish(); return; }
        var ask = new Ask(Mode, question, request.Attach ? facts : "", request.Previous ? last : null, image);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        sending = cancel;
        Silence();
        partialAnswer = "";
        status = "正在回答…";
        Publish();
        long updated = 0;
        bool success = false;
        try
        {
            var answer = await Chat.Send(client, provider, ask, text =>
            {
                partialAnswer = text;
                if (Environment.TickCount64 - updated < 80) return;
                updated = Environment.TickCount64;
                Publish();
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            last = new(question, answer.Text);
            if (image != null) photo = null;
            success = true;
            status = (answer.Tokens is int n ? $"本次 {n} tokens" : "回答完成") +
                (answer.Truncated ? " · 输出达到上限" : "");
            if (provider.ReadAloud) Speak(answer.Text);
        }
        catch (OperationCanceledException) { status = "已停止或超时，服务商可能已计费。"; }
        catch (Hint ex) { status = ex.Message; }
        catch (HttpRequestException) { status = "连接失败，请检查网络、证书和 API 地址。"; }
        catch { status = "未能读取回复，请检查接口格式。"; }
        finally { sending = null; Publish(draft: success ? "" : null); }
    }
}
