using System.Net.Http;

namespace Companion;

internal static class VoiceFlow
{
    // The voice path never inherits a panel draft, its attachments or earlier turns.
    internal static async Task<Turn?> Run(HttpClient client, Provider profile, byte[] wav, byte[]? picture,
        int mode, bool transcribeOnly, Action<string> transcribed, CancellationToken token)
    {
        var voice = profile.Voice ?? new();
        if (!transcribeOnly && !voice.Enabled)
        {
            Array.Clear(wav);
            throw new Hint("游戏语音未开启。");
        }
        var question = await Transcription.Run(client, profile, voice, wav, token);
        token.ThrowIfCancellationRequested();
        transcribed(question);
        if (transcribeOnly) return null;
        token.ThrowIfCancellationRequested();

        var ask = new Ask(mode, question, "", null, voice.AllowPicture ? picture : null, true);
        var answer = await Chat.Send(client, profile, ask, _ => { }, token);
        token.ThrowIfCancellationRequested();
        return new(question, answer.Text);
    }
}

