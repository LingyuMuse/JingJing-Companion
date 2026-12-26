namespace Companion;

// Private redirected pipes only. Never pass API keys on the command line.
internal record Bridge(string Action, int Pid = 0, string Directory = "", string Save = "", string Payload = "");

internal record ChatView(string Question, string Answer, string Status, string Context,
    bool Busy, bool CanStop, bool HasPicture, string? Photo = null, string? Draft = null,
    SpeechRoute Route = SpeechRoute.Shared, bool Dictating = false, bool Recording = false);
internal record Prompt(string Text, bool Previous, bool Attach, bool Picture);
