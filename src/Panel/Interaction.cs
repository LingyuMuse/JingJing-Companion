using System.Runtime.InteropServices;
using System.Windows.Interop;


namespace Companion;

public partial class Guide
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint handle, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint handle, int id);
    nint window;
    dynamic? voice;

    HwndSource? source;

    void BindKeys()
    {

        if (source != null) return;
        source = new HwndSource(new HwndSourceParameters("CompanionKeys")
        {
            ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = 0, Height = 0
        });
        window = source.Handle;
        source.AddHook(HotKey);
        bool toggle = RegisterHotKey(window, 1, 0x4003, 'J');
        bool grab = RegisterHotKey(window, 2, 0x4003, 'G');
        if (!toggle || !grab)
            status = "部分热键已占用，可直接在此提问或贴图。";
    }

    void UnbindKeys()
    {
        if (source == null) return;
        UnregisterHotKey(window, 1);
        UnregisterHotKey(window, 2);
        source.Dispose();
        source = null;
    }

    nint HotKey(nint hwnd, int msg, nint key, nint data, ref bool handled)
    {
        if (msg != 0x0312 || closed) return 0;
        handled = true;
        if (VoiceBusy) { AbortVoice(); return 0; }
        if (key == 1) Store(new("toggle"));
        if (key == 2) Preview(() => Game.Capture(session.Pid));
        return 0;
    }

    void Silence()
    {
        try { voice?.Speak("", 3 | 16); } catch { }
    }



    void Speak(string text)
    {
        try
        {
            voice ??= Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice", true)!);
            voice!.Speak(text, 3 | 16); // async, purge queue, plain text only
        }
        catch { status = "回答已完成，Windows 语音不可用。"; }
    }
}
