using LauncherVI.Plugins;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Text.Json;
using Windows.Foundation;
using Windows.System;

namespace Companion;

internal sealed partial class Conversation : StackPanel
{
    readonly TextBlock question = new() { TextWrapping = TextWrapping.Wrap, Opacity = .74, MaxLines = 2,
        TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 };
    readonly TextBlock answer = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    readonly TextBlock note = new() { TextWrapping = TextWrapping.Wrap, Opacity = .78, FontSize = 12 };
    readonly TextBox input = new() { MaxLength = 600, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
        PlaceholderText = "输入问题，按 Enter 发送", MinHeight = 62, MaxHeight = 104 };
    readonly StackPanel attachment = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    readonly Image thumb = new() { Width = 82, Height = 56 };
    readonly StackPanel tools = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    readonly CheckBox previous = new() { Content = "带上轮", MinWidth = 0 };
    readonly CheckBox context = new() { Content = "附状态", MinWidth = 0 };
    readonly Button submit, dictate;
    readonly Action<Bridge> send;
    readonly ScrollViewer scroll;
    byte[]? picture;
    bool canStop, dictating, recording;
    internal string Draft => input.Text;

    internal Conversation(Size size, string draft, Action<Bridge> send, IFilePickerService files)
    {
        this.send = send;
        Width = Math.Clamp(size.Width - 80, 290, 328);
        Spacing = 9;
        Children.Add(new TextBlock { Text = "鲸鲸陪玩", FontSize = 17, FontWeight = FontWeights.SemiBold });
        Children.Add(question);
        scroll = new ScrollViewer { Content = answer, MinHeight = 42, MaxHeight = Math.Clamp(size.Height - 380, 65, 192),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Children.Add(scroll);
        attachment.Children.Add(thumb);
        attachment.Children.Add(ActionButton("只提文字", () => Send(new("ocr", Payload: Draft))));
        attachment.Children.Add(ActionButton("收藏", async () =>
        {
            var data = picture;
            if (data == null) return;
            try
            {
                var path = await files.SaveFileAsync("记住这里", $"VI-{DateTime.Now:yyyyMMdd-HHmmss}.jpg",
                    [new FilePickerFilter("JPEG 图片", "*.jpg")]);
                if (path == null) return;
                await File.WriteAllBytesAsync(path, data);
                if (picture == data) Send(new("drop"));
            }
            catch { Report("图片保存失败。"); }
        }));
        attachment.Children.Add(ActionButton("移除", () => Send(new("drop"))));
        Children.Add(attachment);
        Children.Add(note);
        input.Text = draft;
        AutomationProperties.SetName(input, "向鲸鲸提问");
        input.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter ||
                Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown && submit!.IsEnabled) Ask();
        };
        Children.Add(input);
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16,
            Children = { previous, context } });
        tools.Children.Add(ActionButton("贴图", () => Send(new("paste"))));
        dictate = ActionButton("听写", () =>
        {
            if (recording) Send(new("finishDictation"));
            else
            {
                if (Draft.Length >= 600) { Report("输入框已满，请先精简文字。"); return; }
                dictating = true;
                Send(new("dictate", Payload: Draft));
            }
        });
        tools.Children.Add(dictate);
        tools.Children.Add(ActionButton("清空", () => { input.Text = ""; Send(new("clear")); }));
        submit = ActionButton("发送", Ask);
        submit.MinWidth = 76;
        if (Application.Current.Resources["AccentButtonStyle"] is Style accent) submit.Style = accent;
        submit.HorizontalAlignment = HorizontalAlignment.Right;
        Children.Add(new Grid { Children = { tools, submit } });
        Loaded += (_, _) => input.Focus(FocusState.Programmatic);
    }

    static Button ActionButton(string label, Action action)
    {
        var b = new Button { Content = label, Padding = new Thickness(9,5,9,5), FontSize = 13, MinWidth = 0 };
        b.Click += (_, _) => action();
        return b;
    }

    void Send(Bridge message)
    {
        try { send(message); }
        catch (Hint e) { submit.IsEnabled = true; Report(e.Message); }
    }

    void Ask()
    {
        if (dictating) { CancelDictation(); return; }
        if (canStop) { Send(new("stop")); return; }
        if (string.IsNullOrWhiteSpace(input.Text) && picture == null) { Report("请输入问题或贴图。"); return; }
        var prompt = new Prompt(input.Text, previous.IsChecked == true, context.IsChecked == true, picture != null);
        submit.IsEnabled = false;
        Send(new("ask", Payload: JsonSerializer.Serialize(prompt)));
        previous.IsChecked = context.IsChecked = false;
    }

    internal void CancelDictation()
    {
        if (dictating) Send(new("cancelDictation"));
    }

    internal void Report(string text)
    {
        note.Text = text;
        note.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void Update(ChatView state)
    {
        if (question.Text != state.Question) scroll.ChangeView(null, 0, null);
        question.Text = state.Question;
        question.Visibility = state.Question == "" ? Visibility.Collapsed : Visibility.Visible;
        answer.Text = state.Answer != "" ? state.Answer : state.CanStop ? "正在回答…" : "卡在哪一步了？告诉我任务目标，或贴一张截图。";
        Report(state.Status);
        if (state.Draft != null) { input.Text = state.Draft; input.SelectionStart = input.Text.Length; }
        input.IsEnabled = !state.Busy;
        foreach (var button in attachment.Children.Concat(tools.Children).OfType<Button>()) button.IsEnabled = !state.Busy;
        dictating = state.Dictating;
        recording = state.Recording;
        dictate.IsEnabled = recording || !state.Busy;
        dictate.Content = recording ? "结束并转写" : "听写";
        ToolTipService.SetToolTip(dictate, state.Route switch {
            SpeechRoute.Local => "本机离线识别",
            SpeechRoute.Custom => "使用独立语音 API 转写",
            _ => "复用聊天 API 和密钥转写"
        });
        context.IsEnabled = !state.Busy && state.Context.Length > 0;
        ToolTipService.SetToolTip(context, state.Context.Length > 0 ? state.Context : "暂无游戏状态");
        previous.IsEnabled = !state.Busy && state.Answer != "";
        canStop = state.CanStop;
        submit.Content = dictating ? "取消" : canStop ? "停止" : "发送";
        submit.IsEnabled = dictating || canStop || !state.Busy;
        if (!state.HasPicture) { picture = null; thumb.Source = null; }
        else if (state.Photo != null)
        {
            picture = Convert.FromBase64String(state.Photo);
            using var stream = new MemoryStream(picture).AsRandomAccessStream();
            var image = new BitmapImage();
            image.SetSource(stream);
            thumb.Source = image;
        }
        attachment.Visibility = picture != null ? Visibility.Visible : Visibility.Collapsed;
    }
}
