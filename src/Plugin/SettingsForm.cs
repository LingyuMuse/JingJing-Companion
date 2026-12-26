using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;
using Windows.Foundation;

namespace Companion;

internal sealed partial class SettingsForm : StackPanel
{
    readonly StackPanel fields = new() { Spacing = 10 };
    readonly TextBlock title = new() { FontSize = 17, FontWeight = FontWeights.SemiBold };
    readonly TextBlock error = Note("");
    readonly Button apply = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly Action<Bridge> send;
    readonly Button trial = new() { Content = "开始试说", HorizontalAlignment = HorizontalAlignment.Stretch };
    bool testing;
    readonly CheckBox remember = new() { Content = "在本机加密保存配置和密钥" };
    Edit edit;
    Func<Edit> read = null!;

    internal SettingsForm(Edit initial, Size size, Action<Bridge> send, Action cancel)
    {
        edit = initial;
        this.send = send;
        Width = Math.Clamp(size.Width - 84, 210, 306);
        Spacing = 12;
        Children.Add(title);
        Children.Add(new ScrollViewer
        {
            Content = fields, MaxHeight = Math.Clamp(size.Height - 242, 112, 360),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        remember.IsChecked = initial.Remember;
        ToolTipService.SetToolTip(remember, "使用当前 Windows 用户加密。取消勾选仅对本次生效，保留以前保存的配置。");
        Children.Add(remember);
        error.Visibility = Visibility.Collapsed;
        Children.Add(error);
        var footer = new Grid { ColumnSpacing = 8 };
        footer.ColumnDefinitions.Add(new());
        footer.ColumnDefinitions.Add(new());
        var back = new Button { Content = "取消", HorizontalAlignment = HorizontalAlignment.Stretch };
        back.Click += (_, _) => cancel();
        if (Application.Current.Resources["AccentButtonStyle"] is Style accent) apply.Style = accent;
        apply.Click += (_, _) => Submit();
        Grid.SetColumn(apply, 1);
        footer.Children.Add(back);
        footer.Children.Add(apply);
        Children.Add(footer);
        Build();
    }

    void Build()
    {
        error.Visibility = Visibility.Collapsed;
        fields.Children.Clear();
        title.Text = Widget.Pages.Single(x => x.Id == edit.Page).Title;
        read = edit.Page switch
        {
            "configure" => Account(),
            "reply" => Reply(),
            "options" => Options(),
            "voice" => Speech(),
            "keys" => Shortcuts(),
            _ => throw new ArgumentException()
        };
        apply.Content = NeedsAccount ? "下一步" : "应用";
        remember.Visibility = NeedsAccount ? Visibility.Collapsed : Visibility.Visible;
    }

    bool NeedsAccount => edit.Page != "configure" && edit.Profile.Address.Length == 0;

    internal void Report(string message)
    {
        testing = false;
        trial.IsEnabled = true;
        trial.Content = "开始试说";
        error.Text = message;
        error.Visibility = Visibility.Visible;
        apply.IsEnabled = true;
    }

    internal void Submit()
    {
        try
        {
            var next = read() with { Remember = remember.IsChecked == true };
            next.Profile.Voice?.Validate(next.Profile, NeedsAccount);
            if (NeedsAccount)
            {
                edit = next with { Page = "configure" };
                Build();
                return;
            }
            next.Profile.Endpoint();
            apply.IsEnabled = false;
            send(new("apply", Payload: JsonSerializer.Serialize(next)));
        }
        catch (Hint ex) { Report(ex.Message); }
    }

    static TextBlock Note(string text) => new()
    {
        Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = .82
    };

    static ComboBox Choice(string label, string[] choices, int index) => new()
    {
        Header = label, ItemsSource = choices, SelectedIndex = Math.Clamp(index, 0, choices.Length - 1),
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    static TextBox Input(string label, string value, int length, string placeholder) => new()
    {
        Header = label, Text = value, MaxLength = length, PlaceholderText = placeholder,
        IsSpellCheckEnabled = false, IsTextPredictionEnabled = false
    };

    static CheckBox Toggle(string label, bool value) => new() { Content = label, IsChecked = value };

    // Existing keys are not sent to the launcher. Clearing an address also clears the reuse flag.
    static (PasswordBox Box, Func<bool> Keep) Secret(TextBox address, bool stored)
    {
        var key = new PasswordBox { Header = "API Key", MaxLength = 2048,
            PlaceholderText = stored ? "已设置，留空保留原密钥" : "本机免鉴权服务可留空" };
        address.TextChanging += (_, _) =>
        {
            stored = false;
            key.Password = "";
            key.PlaceholderText = "地址已更改，请重新填写密钥";
        };
        return (key, () => stored && key.Password.Length == 0);
    }

    Func<Edit> Account()
    {
        var p = edit.Profile;
        var address = Input("API 地址", p.Address, 512, "https://…/v1");
        var model = Input("模型 ID", p.Model, 128, "填写服务商提供的模型名称");
        var key = Secret(address, edit.KeepKey);
        fields.Children.Add(address);
        fields.Children.Add(model);
        fields.Children.Add(key.Box);
        fields.Children.Add(Note("兼容 Chat Completions。应用时不会发送请求。"));
        if (edit.Remember || p.Address.Length > 0)
        {
            var remove = new Button { Content = "删除已存配置", HorizontalAlignment = HorizontalAlignment.Stretch };
            bool confirm = false;
            remove.Click += (_, _) =>
            {
                if (!confirm) { confirm = true; remove.Content = "再次点击确认删除并断开"; return; }
                try { send(new("forget")); }
                catch (Hint ex) { Report(ex.Message); }
            };
            fields.Children.Add(remove);
        }
        return () =>
        {
            string id = model.Text.Trim();
            return edit with { KeepKey = key.Keep(), Profile = p with {
                Address = address.Text.Trim(), Model = id, Key = key.Box.Password.Trim(),
                DisableThinking = id == p.Model || p.Address == "" ? p.DisableThinking : null
            }};
        };
    }

    Func<Edit> Reply()
    {
        var p = edit.Profile;
        var mode = Choice("回答方式", ["速通攻略", "只给提示", "陪我聊聊"], p.Mode);
        string[] hints = ["先给出下一步操作，再补充成功标志。", "只给一条线索，保留解谜乐趣。", "像队友一样简短地聊几句。"];
        var detail = Note(hints[mode.SelectedIndex]);
        mode.SelectionChanged += (_, _) => { if (mode.SelectedIndex >= 0) detail.Text = hints[mode.SelectedIndex]; };
        var readAloud = Toggle("朗读鲸鲸的回答", p.ReadAloud);
        fields.Children.Add(mode);
        fields.Children.Add(detail);
        fields.Children.Add(readAloud);
        return () => edit with { Profile = p with { Mode = mode.SelectedIndex, ReadAloud = readAloud.IsChecked == true } };
    }

    Func<Edit> Options()
    {
        var p = edit.Profile;
        var limit = Input("输出上限（Token）", p.OutputLimit?.ToString() ?? "", 4, "自动 · 128–8192");
        var stream = Toggle("流式回复", p.Stream);
        var fast = Toggle("关闭模型思考", p.Fast);
        var modern = Toggle("使用 max_completion_tokens", p.Modern);
        fields.Children.Add(limit);
        fields.Children.Add(stream);
        fields.Children.Add(fast);
        fields.Children.Add(modern);
        return () =>
        {
            int? cap = null;
            if (!string.IsNullOrWhiteSpace(limit.Text))
            {
                if (!int.TryParse(limit.Text, out int n) || n is < 128 or > 8192)
                    throw new Hint("输出上限请留空或填写 128–8192。");
                cap = n;
            }
            return edit with { Profile = p with { OutputLimit = cap, Stream = stream.IsChecked == true,
                DisableThinking = fast.IsChecked == true, Modern = modern.IsChecked == true } };
        };
    }


    Func<Edit> Speech()
    {
        var v = edit.Profile.Voice ?? new();
        var enabled = Toggle("按住说话，松开自动提问", v.Enabled);
        var image = Toggle("允许带图键直接发送游戏画面", v.AllowPicture);
        var route = Choice("语音转文字", ["复用聊天 API 和密钥", "独立语音 API", "本机离线识别"], (int)v.Route);
        var address = Input("转写接口地址", v.Url, 512, "填写完整接口地址");
        var key = Secret(address, edit.KeepVoiceKey);
        var model = Input("语音模型 ID", v.Model, 128, "按服务商要求填写");
        var note = Note("");
        void Refresh()
        {
            address.Visibility = key.Box.Visibility = route.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            model.Visibility = route.SelectedIndex == 2 ? Visibility.Collapsed : Visibility.Visible;
            note.Text = route.SelectedIndex switch
            {
                2 => "音频留在本机。需要 Windows 桌面语音识别语言包。",
                1 => "音频将上传至独立接口。请使用该服务的密钥。",
                _ => "音频将上传至聊天服务。留空使用 /tools/asr，填写模型后使用 /audio/transcriptions。"
            };
        }
        route.SelectionChanged += (_, _) => Refresh();
        Refresh();
        foreach (UIElement item in new UIElement[] { enabled, image, route, address, key.Box, model, note })
            fields.Children.Add(item);
        if (!NeedsAccount)
        {
            fields.Children.Add(trial);
            fields.Children.Add(Note("再次点击结束并转写，最长 15 秒。在线转写会上传录音，可能计费。"));
            trial.Click += (_, _) =>
            {
                try
                {
                    if (testing)
                    {
                        trial.IsEnabled = false;
                        send(new("finishTrial"));
                        return;
                    }
                    var next = read();
                    next.Profile.Voice!.Validate(next.Profile);
                    send(new("trial", Payload: JsonSerializer.Serialize(next)));
                    testing = true;
                    apply.IsEnabled = false;
                    error.Visibility = Visibility.Collapsed;
                    trial.Content = "结束并转写";
                }
                catch (Hint ex) { TrialResult(ex.Message); }
            };
        }
        return () =>
        {
            var source = (SpeechRoute)route.SelectedIndex;
            bool custom = source == SpeechRoute.Custom;
            return edit with { KeepVoiceKey = custom && key.Keep(), Profile = edit.Profile with { Voice = v with {
                Enabled = enabled.IsChecked == true, AllowPicture = image.IsChecked == true, Route = source,
                Url = custom ? address.Text.Trim() : "", Key = custom ? key.Box.Password.Trim() : "",
                Model = source == SpeechRoute.Local ? "" : model.Text.Trim()
            }}};
        };
    }

    internal void TrialResult(string text)
    {
        if (!testing) return;
        Report(text);
    }

    internal void CancelTrial()
    {
        if (!testing) return;
        try { send(new("cancelTrial")); } catch (Hint) { }
    }
}
