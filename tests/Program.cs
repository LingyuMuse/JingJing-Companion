using Companion;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

class Checks
{
    static int count;
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
        count++;
    }

    [STAThread]
    static void Main(string[] args)
    {
        var ui = new Guide();
        Check(!typeof(Window).IsAssignableFrom(typeof(Guide)), "no standalone guide window");
        var encoded = Game.Encode(new RenderTargetBitmap(2048, 1024, 96, 96, PixelFormats.Pbgra32));
        var jpeg = BitmapFrame.Create(new MemoryStream(encoded));
        Check(jpeg.PixelWidth == 1024 && jpeg.PixelHeight == 512, "JPEG resize");
        Check(Game.Parse("9 3 67 100") == "游戏时间 09:03 · 生命 67/100", "native snapshot");
        Check(new[]{"", "9 2 5 0", "9 2 4 3", "24 0 2 3", "2 65 3 4", "1 2 3 4 inject"}.All(x => Game.Parse(x) == ""), "reject invalid states");
        if (Environment.GetEnvironmentVariable("COMPANION_OCR_TEST") == "1")
        {
            var canvas = new DrawingVisual();
            using (var dc = canvas.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 480, 104));
                dc.DrawText(new FormattedText("ERROR 502", System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, new Typeface("Arial"), 50, Brushes.Black, 1), new Point(20, 15));
            }
            var sample = new RenderTargetBitmap(480, 104, 96, 96, PixelFormats.Pbgra32);
            sample.Render(canvas);
            sample.Freeze();
            var text = Task.Run(() => LocalText.Extract(sample)).GetAwaiter().GetResult();
            Check(text.Contains("502"), "local OCR on synthetic screenshot");
        }
        ApiChecks().GetAwaiter().GetResult();
        VoiceChecks.Run(Check).GetAwaiter().GetResult();
        // Simulate the game losing focus mid-request without opening a physical microphone.
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        using var pending = new CancellationTokenSource();
        typeof(Guide).GetField("voiceJob", flags)!.SetValue(ui, pending);
        typeof(Guide).GetField("gameActive", flags)!.SetValue(ui, true);
        typeof(Guide).GetMethod("PollVoice", flags)!.Invoke(ui, null);
        Check(pending.IsCancellationRequested, "lost game focus cancels active voice job");
        typeof(Guide).GetField("voiceJob", flags)!.SetValue(ui, null);
        typeof(Guide).GetMethod("MonitorVoice", flags)!.Invoke(ui, null);
        var overlay = new Subtitle();
        var location = new Int32Rect(0, 0, 960, 540);
        overlay.Display(location, "先绕到右边，从车库后门进入。");
        overlay.UpdateLayout();
        Check(overlay.IsVisible && !overlay.IsActive && !overlay.Focusable && !overlay.IsHitTestVisible,
            "subtitle opens without activation");
        overlay.Dismiss();
        Check(!overlay.IsVisible, "overlay hides on dismissal");
        overlay.Close();
        if (args.Length > 0)
        {
            Smoke(args[0]);
            var offline = Path.Combine(Path.GetDirectoryName(args[0])!, "Companion.LocalSpeech.exe");
            if (File.Exists(offline))
            {
                using var p = Process.Start(new ProcessStartInfo(offline)
                    { CreateNoWindow=true, UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true })!;
                var silent = Convert.FromBase64String("UklGRiR9AABXQVZFZm10IBAAAAABAAEAgD4AAAB9AAACABAAZGF0YQB9AAA=");
                p.StandardInput.BaseStream.Write(silent);
                p.StandardInput.BaseStream.Write(new byte[32000]);
                p.StandardInput.Close();
                if (p.WaitForExit(12000))
                {
                    if (p.ExitCode == 3) Console.WriteLine("SKIP offline dictation: desktop recognizer unavailable");
                    else Check(p.ExitCode == 0, "desktop engine processes silence");
                }
                else { p.Kill(); Console.WriteLine("Offline engine probe timed out"); }
            }
        }
        Console.WriteLine($"{count} checks passed");
    }

    static void Smoke(string exe)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.GetFullPath(exe))
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, StandardInputEncoding = new UTF8Encoding(false),
            WindowStyle = ProcessWindowStyle.Hidden
        })!;
        try
        {
            void Send(Bridge command) => p.StandardInput.WriteLine(JsonSerializer.Serialize(command));
            Bridge Read() => JsonSerializer.Deserialize<Bridge>(
                p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult()!)!;
            Send(new("show"));
            var initial = Read();
            Check(initial.Action == "editor" && p.MainWindowHandle == 0, "first launch requests inline configuration without a window");
            var draft = JsonSerializer.Deserialize<Edit>(initial.Payload)!;
            var profile = new Provider("https://example.invalid/v1", "test", "dummy-key", true, false,
                Voice: new(Route: SpeechRoute.Custom, Url: "https://example.invalid/asr", Key: "dummy-voice"));
            var legacy = new { profile.Address, profile.Model, profile.Key, profile.Stream, profile.Modern, profile.Voice };
            var old = System.Security.Cryptography.ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(legacy),
                null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            Send(new("load", Payload: Convert.ToBase64String(old)));
            Send(new("edit", Payload: "reply"));
            var restored = JsonSerializer.Deserialize<Edit>(Read().Payload)!;
            Check(restored.Remember && restored.KeepKey && restored.KeepVoiceKey && restored.Profile.Mode == 0
                && !restored.Profile.ReadAloud && restored.Profile.Model == "test", "load old encrypted profile without new fields");
            Send(new("apply", Payload: JsonSerializer.Serialize(draft with { Profile = profile, Remember = true })));
            var saved = Read();
            Check(saved.Action == "saveEditor" && !saved.Payload.Contains("dummy"), "encrypted storage only");
            Send(new("editorDenied"));
            Check(Read().Action == "error", "save denial reported to inline editor");
            Send(new("apply", Payload: JsonSerializer.Serialize(draft with { Profile = profile, Remember = true })));
            Check(Read().Action == "saveEditor", "same draft can retry after denied write");
            Send(new("editorSaved"));
            Check(Read().Action == "applied", "settings applied");
            Send(new("edit", Payload: "keys"));
            var info = Read();
            var edit = JsonSerializer.Deserialize<Edit>(info.Payload)!;
            p.Refresh();
            Check(edit.Page == "keys" && edit.KeepKey && edit.KeepVoiceKey && !info.Payload.Contains("dummy")
                && p.MainWindowHandle == 0, "no key or window exposed on re-open");
            Check(edit.Resolve(profile, edit.Revision) == profile, "retain original secrets on unchanged endpoints");
            var changed = edit with { Profile = edit.Profile with { Address = "https://other.invalid",
                Voice = edit.Profile.Voice! with { Url = "https://other.invalid/asr" } } };
            Check(changed.Resolve(profile, edit.Revision) is { Key: "", Voice.Key: "" }, "never forward secrets on endpoint changes");
            Send(new("show"));
            var chat = Read();
            p.Refresh();
            Check(chat.Action == "chat" && p.MainWindowHandle == 0, "configured chat only returns inline content");
            Send(new("ask", Payload: JsonSerializer.Serialize(new Prompt("", false, false, false))));
            Check(JsonSerializer.Deserialize<ChatView>(Read().Payload)!.Status.Contains("输入问题"), "blank question stays local");
            using var mock = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            mock.Start();
            var local = profile with { Address = $"http://{mock.LocalEndpoint}/v1", Key = "" };
            Send(new("apply", Payload: JsonSerializer.Serialize(edit with { Profile = local, Remember = false })));
            Check(Read().Action == "applied", "temporary local chat configuration");
            Send(new("ask", Payload: JsonSerializer.Serialize(new Prompt("测试", false, false, false))));
            Check(JsonSerializer.Deserialize<ChatView>(Read().Payload)!.CanStop, "inline chat can cancel");
            using var socket = mock.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            using var stream = socket.GetStream();
            stream.ReadTimeout = 4000;
            using var request = new StreamReader(stream, Encoding.ASCII);
            Check(request.ReadLine() == "POST /v1/chat/completions HTTP/1.1", "worker uses configured endpoint");
            int size = 0;
            while (request.ReadLine() is { Length: > 0 } header)
                if (header.StartsWith("Content-Length: ")) size = int.Parse(header[16..]);
            Check(size > 0 && request.ReadBlock(new char[size], 0, size) == size, "complete JSON request");
            var body = """{"choices":[{"message":{"content":"测试回复"}}]}""";
            var response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
            stream.Write(Encoding.UTF8.GetBytes(response));
            ChatView view;
            do { view = JsonSerializer.Deserialize<ChatView>(Read().Payload)!; } while (view.Busy);
            p.Refresh();
            Check(view.Question == "测试" && view.Answer == "测试回复" && p.MainWindowHandle == 0,
                "inline chat round trip without desktop UI");
            Send(new("clear"));
            Check(JsonSerializer.Deserialize<ChatView>(Read().Payload)!.Answer == "", "clear inline chat");
            p.StandardInput.Close();
            Check(p.WaitForExit(5000) && p.ExitCode == 0, "panel exits on host disconnect");
        }
        finally { if (!p.HasExited) { p.StandardInput.Close(); p.WaitForExit(3000); } }
    }

    static async Task ApiChecks()
    {
        var settings = new Provider("https://example.invalid/v1/", "test-model", "dummy-value", false, false);
        var ask = new Ask(0, "怎么过？", "", null, null);
        Check(settings.Endpoint().AbsolutePath == "/v1/chat/completions", "base URL");
        Check((settings with { Address="http://127.0.0.1:8080/v1/chat/completions" }).Endpoint().IsLoopback, "local full endpoint");
        foreach (var bad in new[]{"http://remote.invalid", "https://a:b@example.invalid", "https://a/v1?key=x", "file:///x"})
        {
            bool rejected = false;
            try { (settings with { Address = bad }).Endpoint(); } catch (Hint) { rejected = true; }
            Check(rejected, "reject " + bad);
        }
        for (int i = 0; i < 3; i++)
        {
            string json = Chat.Build(settings, ask with { Mode = i });
            using var doc = JsonDocument.Parse(json);
            var msgs = doc.RootElement.GetProperty("messages");
            Check(msgs.GetArrayLength() == 2 && msgs[0].GetProperty("role").GetString() == "system"
                && msgs[0].GetProperty("content").GetString()!.Contains(new[]{"成功标志","只给下一步","队友"}[i])
                && msgs[1].GetProperty("content").GetString() == ask.Question
                && !json.Contains(settings.Key) && !json.Contains("image_url")
                && doc.RootElement.GetProperty("max_tokens").GetInt32() == (i == 0 ? 320 : 160), "minimal prompt mode " + i);
        }
        var full = ask with { Previous = new(new string('a',300),new string('b',400)), Picture = [1,2], Context = "HP 30" };
        using var data = JsonDocument.Parse(Chat.Build(settings with { Modern = true }, full));
        var messages = data.RootElement.GetProperty("messages");
        Check(messages.GetArrayLength() == 4 && messages[1].GetProperty("content").GetString()!.Length == 140
            && messages[2].GetProperty("content").GetString()!.Length == 260
            && messages[3].GetProperty("content")[0].GetProperty("text").GetString()!.Contains("HP 30")
            && messages[3].GetProperty("content")[1].GetProperty("image_url").GetProperty("url").GetString()!.StartsWith("data:image/jpeg")
            && data.RootElement.TryGetProperty("max_completion_tokens",out _), "one clipped turn, image, state and modern token cap");
        var compatibility = new Stub();
        using (var probe = new HttpClient(compatibility))
            await CompatibilityChecks.Run(probe, compatibility, ask, Check);
        var handler = new Stub();
        using var http = new HttpClient(handler);
        var answer = await Chat.Send(http, settings, ask, _=>{}, default);
        Check(answer == new Answer("回复", 73) && handler.Key == "Bearer dummy-value", "JSON usage and bearer");
        handler.Body = "data: {\"choices\":[{\"delta\":{\"content\":\"先\"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"走\"}}]}\n\ndata: [DONE]\n\n";
        handler.Media = "text/event-stream";
        var parts = new List<string>();
        answer = await Chat.Send(http, settings with { Stream = true }, ask, parts.Add, default);
        Check(answer.Text == "先走" && parts.SequenceEqual(new[]{"先","先走"}), "incremental SSE");
        handler.Body = handler.Body.Replace("data: [DONE]", "");
        try { await Chat.Send(http, settings, ask, _=>{}, default); throw new Exception(); }
        catch (Hint) { Check(true, "reject incomplete SSE"); }
        handler.Status = HttpStatusCode.TooManyRequests;
        int before = handler.Count;
        try { await Chat.Send(http, settings, ask, _=>{}, default); throw new Exception(); }
        catch (Hint e) { Check(!e.Message.Contains(settings.Key) && handler.Count == before + 1, "429 no retry or key echo"); }
        handler.Stall = true;
        using var cancel = new CancellationTokenSource(60);
        before = handler.Count;
        try { await Chat.Send(http, settings, ask, _=>{}, cancel.Token); throw new Exception(); }
        catch (OperationCanceledException) { Check(handler.Count == before+1, "cancellation no retry"); }
    }
}

class Stub : HttpMessageHandler
{
    internal int Count;
    internal bool Stall;
    internal string? Key;
    internal HttpStatusCode Status = HttpStatusCode.OK;
    internal string Media = "application/json";
    internal string Body = """{"choices":[{"message":{"content":"回复"}}],"usage":{"total_tokens":73}}""";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Count++;
        Key = request.Headers.Authorization?.ToString();
        if (Stall) await Task.Delay(Timeout.Infinite, token);
        return new(Status) { Content = new StringContent(Body, Encoding.UTF8, Media) };
    }
}
