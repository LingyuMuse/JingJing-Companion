using System.Net.Http;
using System.Text.Json;
using Companion;

internal static class CompatibilityChecks
{
    internal static async Task Run(HttpClient http, Stub stub, Ask basic, Action<bool, string> check)
    {
        var profile = JsonSerializer.Deserialize<Provider>("""
            {"Address":"http://127.0.0.1:1234/v1","Model":"deveco/DeepSeek-V4.1-Flash-1214","Key":"","Modern":false,"Stream":true}
            """)!;
        var image = basic with { Mode = 2, Picture = [1, 2] };
        using var request = JsonDocument.Parse(Chat.Build(profile, image));
        check(request.RootElement.GetProperty("thinking").GetProperty("type").GetString() == "disabled"
            && request.RootElement.GetProperty("max_tokens").GetInt32() == 1024, "existing Flash profile gains fast mode and headroom");
        using var custom = JsonDocument.Parse(Chat.Build(profile with { DisableThinking = false, OutputLimit = 2048 }, image));
        check(!custom.RootElement.TryGetProperty("thinking", out _) &&
            custom.RootElement.GetProperty("max_tokens").GetInt32() == 2048, "manual provider override");
        check(!Chat.Build(profile with { Model = "another-model" }, basic).Contains("thinking"), "other providers retain default schema");

        var seen = new List<string>();
        async Task<Answer> Send(Ask ask) => await Chat.Send(http, profile, ask, seen.Add, default);
        async Task ExpectHint(string expected, string name)
        {
            int before = stub.Count;
            try { await Send(image); throw new Exception(name); }
            catch (Hint e) { check(e.Message.Contains(expected) && !e.Message.Contains("private") && stub.Count == before+1, name); }
        }

        stub.Media = "application/json";
        stub.Body = """
            data: {"choices":[{"delta":{"reasoning_content":"private"}}]}

            data: {"choices":[{"delta":{"content":[{"type":"text","text":"向左"}]}}]}
            data: {"choices":[{"delta":{"content":"转"},"finish_reason":"stop"}]}
            data: [DONE]
            """;
        check((await Send(image)).Text == "向左转" && seen.SequenceEqual(new[]{"向左","向左转"}), "SSE mislabeled JSON and typed text");
        stub.Media = "text/event-stream";
        stub.Body = """{"choices":[{"message":{"content":[{"type":"reasoning","text":"private"},{"type":"output_text","text":"完成"}]}}]}""";
        check((await Send(basic)).Text == "完成", "JSON mislabeled SSE with output_text");
        stub.Body = """{"error":null,"data":{"choices":[{"text":"OK"}]}}""";
        check((await Send(basic)).Text == "OK", "wrapped gateway choice.text");
        stub.Body = """{"choices":[{"message":{"content":null,"reasoning_content":"private"},"finish_reason":"length"}]}""";
        await ExpectHint("上限", "empty content at token cap");
        stub.Body = """{"choices":[{"message":{"content":"","reasoning_content":"private"},"finish_reason":"stop"}]}""";
        await ExpectHint("推理", "reasoning only is not an answer");
        stub.Body = "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"private\"}}]}\n\ndata: [DONE]";
        await ExpectHint("推理", "reasoning-only stream");
        stub.Body = """{"choices":[{"message":{"content":"先向左"},"finish_reason":"length"}]}""";
        check((await Send(image)) == new Answer("先向左", null, true), "preserve partial reply with truncation warning");
        stub.Body = """{"choices":[{"message":{"content":""},"finish_reason":"content_filter"}]}""";
        await ExpectHint("拒绝", "content filter hint");
        stub.Body = """{"choices":[{"message":{"content":""},"finish_reason":"stop"}]}""";
        await ExpectHint("只提文字", "empty image response with OCR fallback");
        check(seen.All(s => !s.Contains("private")), "reasoning never reaches UI");
    }
}
