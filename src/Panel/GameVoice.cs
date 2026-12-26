using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace Companion;

public partial class Guide
{
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    readonly DispatcherTimer voiceTimer = new() { Interval = TimeSpan.FromMilliseconds(32) };
    Subtitle? subtitles;
    Microphone? recorder;
    CancellationTokenSource? voiceJob;
    Provider? recordingProfile;
    byte[]? screenshot;
    long started;
    int held;
    enum VoiceUse { Game, Trial, Dictation }
    VoiceUse voiceUse;
    string voiceDraft = "";
    bool armed, gameActive;
    bool VoiceBusy => recorder != null || voiceJob != null;

    void MonitorVoice()
    {
        armed = false;
        voiceTimer.IsEnabled = !closed && (VoiceBusy || session.Pid > 0 && provider?.Voice?.Enabled == true);
        if (!voiceTimer.IsEnabled) { subtitles?.Dismiss(); gameActive = false; }
    }

    void CloseVoice()
    {
        AbortVoice();
        voiceTimer.Stop();
        subtitles?.Close();
    }

    void AbortVoice(string? reason = null)
    {
        voiceJob?.Cancel();
        recorder?.Dispose();
        recorder = null;
        recordingProfile = null;
        if (screenshot != null) Array.Clear(screenshot);
        screenshot = null;
        held = 0;
        armed = false;
        Silence();
        subtitles?.Dismiss();
        var use = voiceUse;
        voiceDraft = "";
        if (voiceJob == null) voiceUse = VoiceUse.Game;
        if (use == VoiceUse.Trial) Store(new("trialResult", Payload: reason ?? "试说已取消。"));
        if (use == VoiceUse.Dictation) { status = reason ?? "听写已取消。"; Publish(); }
        MonitorVoice();
    }

    void Notice(string text, int ms = 0)
    {
        if (closed) return;
        if (voiceUse == VoiceUse.Trial) { Store(new("trialResult", Payload: text)); return; }
        if (voiceUse == VoiceUse.Dictation) { status = text; return; }
        if (!Game.Foreground(session.Pid, out var area)) return;
        (subtitles ??= new Subtitle()).Display(area, text, ms);
    }

    void PollVoice()
    {
        if (closed) return;
        if (recorder != null && Environment.TickCount64 - started >= SpeechAudio.Seconds * 1000)
        {
            bool game = voiceUse == VoiceUse.Game;
            const string timeout = "录音超过 15 秒，已取消。";
            AbortVoice(timeout);
            if (game) Notice(timeout);
            return;
        }
        if (voiceUse != VoiceUse.Game) return;
        if (provider?.Voice is not { Enabled: true } v || !Game.Foreground(session.Pid, out var area))
        {
            if (gameActive) { gameActive = false; AbortVoice(); }
            return;
        }
        if (!gameActive)
        {
            gameActive = true;
            armed = false;

        }
        subtitles?.Tick(area);
        if (Down(v.CancelKey))
        {
            if (armed || VoiceBusy || subtitles?.IsVisible == true) AbortVoice();
            return;
        }
        if (recorder != null)
        {
            if (!Down(held)) ReleaseVoice();
            return;
        }
        if (Busy) { armed = false; return; }
        bool talk = Down(v.TalkKey), picture = v.AllowPicture && Down(v.PictureKey);
        if (!talk && !picture) { armed = true; return; }
        if (!armed || talk == picture) { armed = false; return; }
        armed = false;
        StartVoice(provider, VoiceUse.Game, picture ? v.PictureKey : v.TalkKey, picture);
    }

    void StartVoice(Provider profile, VoiceUse use, int key = 0, bool withPicture = false, string draft = "")
    {
        voiceUse = use;
        voiceDraft = draft;
        try
        {
            Silence();
            subtitles?.Dismiss();
            recordingProfile = profile;
            held = key;
            recorder = new Microphone();
            started = Environment.TickCount64;
            voiceTimer.Start();
            if (withPicture) screenshot = Game.Encode(Game.Capture(session.Pid));
            if (use == VoiceUse.Trial) return;
            if (use == VoiceUse.Dictation)
            {
                status = profile.Voice?.Route switch {
                    SpeechRoute.Local => "录音中 · 结束后在本机识别。",
                    SpeechRoute.Custom => "录音中 · 结束后上传到独立语音 API。",
                    _ => "录音中 · 结束后上传到聊天服务的转写接口。"
                };
                Publish();
                return;
            }
            Notice(withPicture ? "正在听 · 松开发送语音和画面" : "正在听…", 15500);
        }
        catch (Exception ex)
        {
            string message = ex is Hint ? ex.Message : "无法开始录音，请检查麦克风。";
            AbortVoice(message);
            if (use == VoiceUse.Game) Notice(message);
        }
    }

    async void ReleaseVoice()
    {
        var mic = recorder!;
        var profile = recordingProfile!;
        var image = screenshot;
        recorder = null;
        recordingProfile = null;
        screenshot = null;
        using var cts = new CancellationTokenSource();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(80));
        voiceJob = cts;
        bool game = voiceUse == VoiceUse.Game;
        string? draft = null;
        try
        {
            if (game && !Game.Foreground(session.Pid, out _)) return;
            var wav = mic.Finish();
            if (game) Notice("正在识别语音…", 26000);
            if (voiceUse == VoiceUse.Dictation) { status = "正在转写…"; Publish(); }
            var turn = await VoiceFlow.Run(client, profile, wav, image,
                Mode, !game,
                text =>
                {
                    if (voiceUse == VoiceUse.Dictation)
                    {
                        draft = Chat.Clip(voiceDraft + text, 600);
                        status = voiceDraft.Length + text.Length > 600
                            ? "已截至 600 字符，请核对后发送。" : "已转写，请核对后发送。";
                    }
                    else if (voiceUse == VoiceUse.Trial) Store(new("trialResult", Payload: "转写成功 · " + Chat.Clip(text, 80)));
                    else
                    {
                        if (!Game.Foreground(session.Pid, out _)) { cts.Cancel(); return; }
                        Notice("收到，正在回答…", 56000);
                    }
                }, deadline.Token);
            if (turn == null || closed || cts.IsCancellationRequested || !Game.Foreground(session.Pid, out _)) return;
            last = turn;
            Notice(turn.Answer);
            status = "游戏语音 · 最近一次问答";
            if (provider?.ReadAloud == true) Speak(turn.Answer);
        }
        catch (OperationCanceledException) { if (!cts.IsCancellationRequested) Notice("语音请求超时。"); }
        catch (Hint ex) { if (!cts.IsCancellationRequested) Notice(ex.Message); }
        catch { if (!cts.IsCancellationRequested) Notice("语音请求未完成，请检查连接或语音设置。"); }
        finally
        {
            mic.Dispose();
            if (image != null) Array.Clear(image);
            voiceJob = null;
            voiceUse = VoiceUse.Game;
            voiceDraft = "";
            MonitorVoice();
            Publish(draft: draft);
        }
    }
}
