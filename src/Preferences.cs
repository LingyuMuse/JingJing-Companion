namespace Companion;

internal record Provider(string Address, string Model, string Key, bool Stream, bool Modern,
    bool? DisableThinking = null, int? OutputLimit = null, VoiceSettings? Voice = null, int Mode = 0, bool ReadAloud = false)
{
    internal static bool IsDeepSeekFlash(string model) =>
        model.Split('/').Last().StartsWith("deepseek-", StringComparison.OrdinalIgnoreCase)
        && model.Contains("flash", StringComparison.OrdinalIgnoreCase);

    // Old encrypted profiles have neither field. Preserve the original limits for other models.
    internal bool Fast => DisableThinking ?? IsDeepSeekFlash(Model);
    internal int Limit(int mode) => OutputLimit ?? (IsDeepSeekFlash(Model) ? 1024 : mode == 0 ? 320 : 160);

    internal Uri Endpoint()
    {
        if (OutputLimit is < 128 or > 8192) throw new Hint("输出上限请留空或填写 128–8192。");
        if (!Uri.TryCreate(Address.TrimEnd('/'), UriKind.Absolute, out var uri)
            || uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)
            || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" || uri.Host.Length == 0)
            throw new Hint("填写 HTTPS 地址或本机 HTTP 地址，不含账号、查询参数或片段。");
        if (string.IsNullOrWhiteSpace(Model) || Model.Length > 128) throw new Hint("请填写服务商提供的模型 ID。");
        if (Key.Length > 2048 || Key.Any(c => c < 33 || c > 126)) throw new Hint("请检查密钥，不能包含空格或换行。");
        return uri.AbsolutePath.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? uri : new Uri(uri.AbsoluteUri.TrimEnd('/') + "/chat/completions");
    }
}

internal class Hint(string message) : Exception(message);

internal enum SpeechRoute { Shared, Custom, Local }

internal record VoiceSettings(
    bool Enabled = false, bool AllowPicture = false,
    SpeechRoute Route = SpeechRoute.Shared, string Url = "", string Key = "", string Model = "",
    int TalkKey = 5, int PictureKey = 6, int CancelKey = 120)
{
    internal void Validate(Provider chat, bool awaitingAccount = false)
    {
        if (!Enum.IsDefined(Route)) throw new Hint("请选择语音识别方式。");
        if (!Valid(TalkKey) || !Valid(PictureKey) || !Valid(CancelKey)
            || TalkKey == CancelKey || AllowPicture && (PictureKey == TalkKey || PictureKey == CancelKey))
            throw new Hint("请为说话、带图和取消选择不同的按键。");
        if (Route == SpeechRoute.Custom || Route == SpeechRoute.Shared && !awaitingAccount) Target(chat);
    }

    // Virtual key codes shared by the focused WinUI editor and the foreground game poller.
    internal static bool Valid(int key) => key is 2 or 4 or 5 or 6 or 8 or 9 or 13
        or >= 16 and <= 20 or >= 32 and <= 40 or 44 or 45 or 46
        or >= 48 and <= 57 or >= 65 and <= 90 or >= 96 and <= 135
        or 144 or 145 or >= 186 and <= 192 or >= 219 and <= 222 or 226;

    internal (Uri Uri, string Key) Target(Provider chat)
    {
        if (Model.Length > 128 || Model.Any(char.IsControl)) throw new Hint("请检查语音模型 ID。");
        if (Route == SpeechRoute.Shared)
        {
            var endpoint = chat.Endpoint();
            var root = endpoint.AbsoluteUri[..^"/chat/completions".Length].TrimEnd('/');
            return (new Uri(root + (Model.Length == 0 ? "/tools/asr" : "/audio/transcriptions")), chat.Key);
        }
        if (Route != SpeechRoute.Custom) throw new Hint("本机识别无需网络地址。");
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || Url.Length > 512 ||
            uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)
            || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" || uri.Host.Length == 0
            || uri.AbsolutePath == "/") throw new Hint("请填写完整的 HTTPS 转写接口地址或本机 HTTP 地址。");
        if (Key.Length > 2048 || Key.Any(c => c < 33 || c > 126)) throw new Hint("请检查独立语音密钥。");
        if (uri.AbsolutePath.TrimEnd('/').EndsWith("/audio/transcriptions", StringComparison.OrdinalIgnoreCase) && Model.Length == 0)
            throw new Hint("使用 audio/transcriptions 时需要填写语音模型 ID。");
        return (uri, Key); // Do not leak the chat provider's key to a separate server.
    }
}


// Only the panel holds existing keys. A form receives presence flags, never the saved secrets.
internal record Edit(string Page, Provider Profile, bool Remember, bool KeepKey, bool KeepVoiceKey, int Revision)
{
    internal static Edit From(string page, Provider? current, bool remember, int revision)
    {
        var p = current ?? new("", "", "", true, false);
        var v = p.Voice ?? new();
        return new(page, p with { Key = "", Voice = v with { Key = "" } }, remember,
            p.Key.Length > 0, v.Key.Length > 0, revision);
    }

    internal Provider Resolve(Provider? current, int revision)
    {
        if (revision != Revision) throw new Hint("设置已变化，请重新打开菜单。");
        var v = Profile.Voice ?? new();
        if (KeepVoiceKey && v.Route == SpeechRoute.Custom && current?.Voice is { Route: SpeechRoute.Custom } old
            && old.Url == v.Url) v = v with { Key = old.Key };
        var p = Profile with {
            Key = KeepKey && current?.Address == Profile.Address ? current.Key : Profile.Key, Voice = v
        };
        p.Endpoint();
        v.Validate(p);
        return p;
    }
}
