using Companion;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

static class VoiceChecks
{
    static byte[] Sample()
    {
        var samples = new short[16000];
        Array.Fill<short>(samples, 3000, 5000, 5500);
        return SpeechAudio.Encode(MemoryMarshal.AsBytes(samples.AsSpan()));
    }

    internal static async Task Run(Action<bool,string> check)
    {
        void Reject(Action action, string label)
        {
            try { action(); throw new Exception(label); } catch (Hint) { check(true,label); }
        }
        var profile = new Provider("https://chat.invalid/v1/chat/completions","flash","chat-only",false,false);
        var settings = new VoiceSettings(Enabled: true);
        profile = profile with { Voice = settings };
        var old = JsonSerializer.Deserialize<Provider>("""{"Address":"https://example.invalid/v1","Model":"model","Key":"","Stream":true,"Modern":false}""");
        check(old?.Voice == null && !new VoiceSettings().Enabled, "legacy settings cannot enable auto upload");
        check(JsonSerializer.Deserialize<Provider>(JsonSerializer.Serialize(profile)) == profile, "voice settings round-trip");
        Reject(() => SpeechAudio.Encode(new byte[200]),"reject accidental tap");
        Reject(() => SpeechAudio.Encode(new byte[32000]),"silence rejected locally");
        Reject(() => SpeechAudio.Encode(new byte[480002]),"reject recording over fifteen seconds");
        var wav = Sample();
        check(Encoding.ASCII.GetString(wav,0,4) == "RIFF" && Encoding.ASCII.GetString(wav,8,4) == "WAVE" &&
            BitConverter.ToInt32(wav,24) == 16000 && BitConverter.ToInt16(wav,22) == 1 &&
            BitConverter.ToInt16(wav,34) == 16 && BitConverter.ToInt32(wav,40) == wav.Length - 44 &&
            wav.Length < 32044, "16 kHz mono PCM WAV and trim");
        Reject(() => (settings with { TalkKey = 120 }).Validate(profile),"reject overlapping controls");
        var rebound = settings with { TalkKey = 'V', PictureKey = 117, CancelKey = 4 };
        rebound.Validate(profile);
        check(JsonSerializer.Deserialize<VoiceSettings>(JsonSerializer.Serialize(rebound)) == rebound,
            "letters, function keys and mouse bindings round-trip");
        Reject(() => (settings with { TalkKey = 27 }).Validate(profile), "Esc reserved for cancelling capture");
        Reject(() => (settings with { TalkKey = 1 }).Validate(profile), "left mouse button reserved for UI");
        var custom = settings with { Route = SpeechRoute.Custom, Url="https://speech.invalid/v1/audio/transcriptions", Model="asr-1" };
        Reject(() => (custom with { Url = "http://not.localhost.invalid/asr" }).Validate(profile),"remote speech must use HTTPS");
        Reject(() => (custom with { Model = "" }).Validate(profile),"require transcription model");
        check((settings with { Model="mp" }).Target(profile).Uri.AbsoluteUri == "https://chat.invalid/v1/audio/transcriptions", "shared OpenAI endpoint");
        var fake = new SpeechStub();
        using var client = new HttpClient(fake) { Timeout = Timeout.InfiniteTimeSpan };
        try { await VoiceFlow.Run(client, profile with {Voice=null}, Sample(), null, 0, false, _=>{}, default); throw new Exception(); }
        catch (Hint) { check(fake.Routes.Count == 0, "disabled game voice makes no request"); }
        string transcript = "";
        var result = await VoiceFlow.Run(client, profile, wav, null, 0, true, s => transcript = s, default);
        check(result == null && transcript == "前面怎么走" && fake.Routes.Count == 1 && fake.Routes[0] == "https://chat.invalid/v1/tools/asr"
            && fake.Auth == "chat-only" && fake.Model == null, "trial calls only /tools/asr using current credentials");
        check(wav.All(b => b == 0), "clear WAV on success");
        result = await VoiceFlow.Run(client, profile, Sample(), [1,2], 0, false, _=>{}, default);
        check(result == new Turn("前面怎么走","左转") && fake.Routes.Count == 3 && !fake.Chat.Contains("image_url")
            && !fake.Chat.Contains("audio/wav"), "speech to subtitle, no unapproved screenshot");
        var visual = profile with { Voice = custom with { AllowPicture=true } };
        await VoiceFlow.Run(client, visual, Sample(), [1,2], 0, false, _=>{}, default);
        check(fake.Auth == null && fake.Model == "asr-1" && fake.Chat.Contains("image_url") && fake.Routes.Count == 5,
            "separate transcription never inherits chat key, explicit picture accepted");
        await VoiceFlow.Run(client, profile with { Voice=custom with { Key="asr-only" } }, Sample(), null, 0, true, _=>{}, default);
        check(fake.Auth == "asr-only" && fake.Routes.Count == 6, "dedicated credentials");
        fake.Status = HttpStatusCode.NotFound;
        try { await VoiceFlow.Run(client, profile, Sample(), null, 0, false, _=>{}, default); throw new Exception(); }
        catch (Hint e) { check(fake.Routes.Count == 7 && e.Message.Contains("网关"), "404 no chat, no retry, no fallback upload"); }
        fake.Status = HttpStatusCode.OK;
        fake.Response = """{"text":" "}""";
        try { await VoiceFlow.Run(client, profile, Sample(), null, 0, false, _=>{}, default); throw new Exception(); }
        catch (Hint) { check(fake.Routes.Count == 8, "empty transcript stops chat"); }
        using var cts = new CancellationTokenSource();
        fake.Response = """{"data":{"text":"取消"}}""";
        try { await VoiceFlow.Run(client, profile, Sample(), null, 0, false, _ => cts.Cancel(), cts.Token); throw new Exception(); }
        catch (OperationCanceledException) { check(fake.Routes.Count == 9, "cancel between recognition and chat"); }
        var dictation = new SpeechStub();
        using var speechClient = new HttpClient(dictation);
        string draft = "已有问题";
        foreach (var route in new[] { settings, settings with { Model="asr-1" }, custom })
        {
            var input = profile with { Voice = route with { Enabled = false } };
            var turn = await VoiceFlow.Run(speechClient, input, Sample(), null, 0, true,
                text => draft += text, default);
            check(turn == null && dictation.Chat == "" && draft.EndsWith("前面怎么走"), "dictation only: " + route.Route + route.Model);
        }
        check(dictation.Routes.SequenceEqual(new[] { "https://chat.invalid/v1/tools/asr",
            "https://chat.invalid/v1/audio/transcriptions", "https://speech.invalid/v1/audio/transcriptions" })
            && draft.StartsWith("已有问题"), "dictation uses selected voice endpoints without automatic chat");
        var pages = Subtitle.Pages(new string('问',120) + "。").ToList();
        check(pages.Count >= 3 && string.Concat(pages).Length == 121 && pages.All(p => p.Length <= 43), "subtitle pagination");
    }

    sealed class SpeechStub : HttpMessageHandler
    {
        internal readonly List<string> Routes = [];
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal string Response = """{"text":"前面怎么走"}""";
        internal string? Auth, Model;
        internal string Chat = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string route = request.RequestUri!.AbsoluteUri;
            Routes.Add(route);
            if (route.EndsWith("/chat/completions"))
            {
                if (request.Headers.Authorization?.Parameter != "chat-only") throw new Exception("auth");
                Chat = await request.Content!.ReadAsStringAsync(token);
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"choices":[{"message":{"content":"左转"}}]}""") };
            }
            Auth = request.Headers.Authorization?.Parameter;
            var parts = (MultipartFormDataContent)request.Content!;
            var file = parts.First();
            if (file.Headers.ContentDisposition!.Name!.Trim('"') != "file" || file.Headers.ContentType!.MediaType != "audio/wav"
                || !(await file.ReadAsByteArrayAsync(token)).SequenceEqual(Sample())) throw new Exception("bad multipart WAV");
            Model = parts.Count() > 1 ? await parts.Last().ReadAsStringAsync(token) : null;
            return new(Status) { Content = new StringContent(Response) };
        }
    }
}

