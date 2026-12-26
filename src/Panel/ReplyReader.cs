using System.IO;
using System.Text;
using System.Text.Json;

namespace Companion;

// Some gateways return JSON with an SSE header or vice versa. Inspect the wire format.
internal sealed class ReplyReader(Action<string> progress)
{
    readonly StringBuilder answer = new();
    int? usage;
    int? generated;
    bool reasoning;
    bool refused;
    string? finish;

    static JsonElement Field(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value : default;

    static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    static int? Number(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) ? n : null;

    static string? Content(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String) return value.GetString();
        if (value.ValueKind == JsonValueKind.Array)
            return string.Concat(value.EnumerateArray().Select(Content));
        if (value.ValueKind != JsonValueKind.Object) return null;
        if (Text(Field(value, "type")) is not (null or "text" or "output_text")) return null;
        var text = Field(value, "text");
        return Text(text) ?? Text(Field(text, "value"));
    }

    void Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (Field(root, "error").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            || Text(Field(root, "type")) == "error")
            throw new Hint("网关返回错误，检查模型权限、图片支持与请求参数。");
        if (Field(root, "data").ValueKind == JsonValueKind.Object && Field(root, "choices").ValueKind == JsonValueKind.Undefined)
            root = Field(root, "data");
        var counts = Field(root, "usage");
        usage = Number(Field(counts, "total_tokens")) ?? usage;
        generated = Number(Field(counts, "completion_tokens")) ?? generated;
        reasoning |= Number(Field(Field(counts, "completion_tokens_details"), "reasoning_tokens")) > 0;
        var choices = Field(root, "choices");
        if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0) return;
        var choice = choices[0];
        var reason = Text(Field(choice, "finish_reason"));
        if (!string.IsNullOrEmpty(reason)) finish = reason;
        var delta = Field(choice, "delta");
        var message = Field(choice, "message");
        foreach (var part in new[] { delta, message })
        {
            // Never append, speak or save reasoning fields, even when the final answer is empty.
            reasoning |= !string.IsNullOrWhiteSpace(Text(Field(part, "reasoning_content")))
                      || !string.IsNullOrWhiteSpace(Text(Field(part, "reasoning")));
            refused |= !string.IsNullOrWhiteSpace(Text(Field(part, "refusal")));
        }
        var visible = Content(Field(delta, "content"));
        if (string.IsNullOrEmpty(visible)) visible = Content(Field(message, "content")) ?? Content(Field(choice, "text"));
        if (string.IsNullOrEmpty(visible)) return;
        answer.Append(visible);
        if (answer.Length > 6000) throw new Hint("回复过长，已停止读取。");
        progress(answer.ToString());
    }

    Answer Result(int limit, bool image)
    {
        bool truncated = finish is "length" or "max_tokens" or "max_output_tokens";
        if (finish == "content_filter" || refused) throw new Hint("服务商拒绝了本次内容，请调整问题或图片。");
        if (finish is "tool_calls" or "function_call") throw new Hint("模型请求了工具调用，陪玩仅支持文字回复。");
        string text = answer.ToString().Trim();
        if (text != "") return new(text, usage, truncated);
        if (truncated || generated >= limit)
            throw new Hint($"输出达到上限（请求 {limit} Token），正文为空。请在配置中提高上限或关闭思考。");
        if (reasoning) throw new Hint("仅收到推理数据，没有最终回答。请关闭思考或提高输出上限。");
        throw new Hint(image ? "带图请求未返回正文。试试「只提文字」，或确认网关支持图片。"
                             : "接口未返回文字。请检查 Chat Completions 兼容性或取消流式回复。");
    }

    internal static async Task<Answer> Read(Stream body, int limit, bool image, Action<string> progress, CancellationToken token)
    {
        using var reader = new StreamReader(body, Encoding.UTF8);
        var reply = new ReplyReader(progress);
        var pending = new StringBuilder();
        var buffer = new char[4096];
        bool? stream = null;
        int size = 0;
        bool done = false;
        try
        {
            while (!done)
            {
                int n = await reader.ReadAsync(buffer.AsMemory(), token);
                size += n;
                if (size > 512 * 1024) throw new Hint("响应超出大小限制。");
                pending.Append(buffer, 0, n);
                if (stream == null)
                {
                    var first = pending.ToString().TrimStart();
                    if (first.Length == 0 && n != 0) { pending.Clear(); continue; }
                    if (first.Length == 0) break;
                    stream = first[0] != '{';
                }
                if (stream == false)
                {
                    if (n != 0) continue;
                    reply.Parse(pending.ToString());
                    break;
                }
                var lines = pending.ToString().Split('\n');
                pending.Clear();
                if (n != 0) pending.Append(lines[^1]);
                if (pending.Length > 65536) throw new Hint("流式响应行过长。");
                for (int i = 0; i < lines.Length - (n == 0 ? 0 : 1); ++i)
                {
                    var line = lines[i].Trim();
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                    string data = line[5..].Trim();
                    if (data == "[DONE]") { done = true; break; }
                    if (data.Length != 0) reply.Parse(data);
                }
                if (n == 0) break;
            }
        }
        catch (JsonException) { throw new Hint("网关响应不是完整的 Chat Completions 数据，请检查流式设置。"); }
        if (stream == true && !done && reply.finish == null && reply.answer.Length > 0)
            throw new Hint("连接提前结束，回复可能不完整。");
        return reply.Result(limit, image);
    }
}
