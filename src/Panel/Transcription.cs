using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Companion;

internal static class Transcription
{
    internal static async Task<string> Run(HttpClient client, Provider chat, VoiceSettings voice, byte[] wav, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            string text = voice.Route == SpeechRoute.Local
                ? await Local(wav, deadline.Token)
                : await Upload(client, chat, voice, wav, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(text)) throw new Hint("没有识别到说话声，未发送给聊天模型。");
            return Chat.Clip(text.Trim(), 600);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new Hint("转写超时，未自动重试。"); }
        catch (HttpRequestException) { throw new Hint("转写连接失败，请检查语音地址或选择本机离线。"); }
        catch (JsonException) { throw new Hint("转写接口未返回有效 JSON，请核对语音服务地址。"); }
        finally { Array.Clear(wav); }
    }

    static async Task<string> Upload(HttpClient client, Provider chat, VoiceSettings voice, byte[] wav, CancellationToken token)
    {
        var target = voice.Target(chat);
        using var request = new HttpRequestMessage(HttpMethod.Post, target.Uri);
        if (target.Key != "") request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.Key);
        var form = new MultipartFormDataContent();
        request.Content = form;
        var file = new ByteArrayContent(wav);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "speech.wav");
        if (voice.Model != "") form.Add(new StringContent(voice.Model), "model");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode)
            throw new Hint((int)response.StatusCode switch
            {
                401 or 403 => "转写鉴权失败，请检查语音密钥和权限。",
                404 or 405 or 501 => "网关未提供此转写接口。请更换语音接口或选本机离线。",
                400 or 415 or 422 => "转写参数被拒绝，请检查语音模型 ID 和接口格式。",
                429 => "语音服务限流，请稍后再试。",
                _ => $"语音服务返回 HTTP {(int)response.StatusCode}，未重试。"
            });
        using var stream = await response.Content.ReadAsStreamAsync(token);
        var bytes = new byte[32769];
        int n = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token);
        if (n == bytes.Length) throw new Hint("语音接口响应过大，已停止读取。");
        using var json = JsonDocument.Parse(bytes.AsMemory(0, n));
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
            throw new Hint("语音服务报告错误，未请求聊天模型。");
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object) root = data;
        if (root.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String) return text.GetString()!;
        throw new Hint("转写接口缺少 text 字段，请检查网关是否支持语音识别。");
    }

    static async Task<string> Local(byte[] wav, CancellationToken token)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "Companion.LocalSpeech.exe");
        if (!File.Exists(exe)) throw new Hint("未安装本机识别组件，请重新解压插件。");
        using var process = Process.Start(new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
        }) ?? throw new Hint("无法启动本机识别组件。");
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(wav, token);
            process.StandardInput.Close();
            string text = await process.StandardOutput.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0) throw new Hint("本机听写不可用，请安装 Windows 桌面语音识别语言包。");
            return text;
        }
        finally { if (!process.HasExited) { try { process.Kill(); } catch (InvalidOperationException) { } } }
    }
}
