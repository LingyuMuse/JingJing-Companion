using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Companion;

internal sealed partial class SettingsForm
{
    readonly List<Button> bindings = [];
    int[] codes = [];
    int listening = -1;

    static string KeyLabel(int key) => key switch
    {
        2 => "鼠标右键", 4 => "鼠标中键", 5 => "鼠标侧键 1", 6 => "鼠标侧键 2",
        8 => "Backspace", 9 => "Tab", 13 => "Enter", 16 => "Shift", 17 => "Ctrl", 18 => "Alt",
        19 => "Pause", 20 => "Caps Lock", 32 => "空格", 33 => "Page Up", 34 => "Page Down",
        37 => "←", 38 => "↑", 39 => "→", 40 => "↓", 44 => "Print Screen",
        >= 48 and <= 57 or >= 65 and <= 90 => ((char)key).ToString(),
        >= 96 and <= 105 => $"小键盘 {key - 96}",
        >= 106 and <= 111 => "小键盘 " + "*+,-./"[key - 106],
        >= 112 and <= 135 => $"F{key - 111}",
        144 => "Num Lock", 145 => "Scroll Lock",
        >= 186 and <= 192 => ";=,-./\x60"[key - 186].ToString(),
        219 => "[", 220 or 226 => "\\", 221 => "]", 222 => "'",
        _ => ((VirtualKey)key).ToString()
    };

    Func<Edit> Shortcuts()
    {
        var v = edit.Profile.Voice ?? new();
        var defaults = new VoiceSettings();
        codes = [v.TalkKey, v.PictureKey, v.CancelKey];
        AddBinding("按住说话", defaults.TalkKey);
        AddBinding("带图提问", defaults.PictureKey);
        AddBinding("中断回答", defaults.CancelKey);
        fields.Children.Add(Note("点击键位后按下新键，Esc 取消录入。"));
        fields.Children.Add(Note("主页提问    Ctrl + Alt + J\n游戏截图    Ctrl + Alt + G"));

        // Capture only while this flyout has focus. No global key hook or background listener.
        PreviewKeyDown += (_, e) =>
        {
            if (listening < 0) return;
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) CaptureKey((int)e.OriginalKey);
        };
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (listening < 0) return;
            var p = e.GetCurrentPoint(this).Properties;
            int key = p.IsXButton1Pressed ? 5 : p.IsXButton2Pressed ? 6 :
                p.IsMiddleButtonPressed ? 4 : p.IsRightButtonPressed ? 2 : 0;
            if (key == 0) return;
            e.Handled = true;
            CaptureKey(key);
        }), true);
        return () =>
        {
            EndCapture();
            if (codes.Distinct().Count() != codes.Length) throw new Hint("请为三个操作选择不同的按键。");
            return edit with { Profile = edit.Profile with { Voice = v with {
                TalkKey = codes[0], PictureKey = codes[1], CancelKey = codes[2]
            }}};
        };
    }

    void AddBinding(string name, int defaultKey)
    {
        int index = bindings.Count;
        var field = new Button
        {
            Content = KeyLabel(codes[index]), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12,5,12,5)
        };
        var reset = new Button { Content = "重置", MinWidth = 64 };
        bindings.Add(field);
        AutomationProperties.SetName(field, name);
        AutomationProperties.SetName(reset, "重置" + name);
        AutomationProperties.SetAutomationId(field, $"Companion.Key{index}");
        AutomationProperties.SetAutomationId(reset, $"Companion.Reset{index}");
        ToolTipService.SetToolTip(reset, "恢复为 " + KeyLabel(defaultKey));
        field.Click += (_, _) =>
        {
            bool cancel = listening == index;
            EndCapture();
            if (cancel) return;
            error.Visibility = Visibility.Collapsed;
            field.Focus(FocusState.Programmatic);
            listening = index;
            field.Content = "请按下新键…";
        };
        field.LostFocus += (_, _) => { if (listening == index) EndCapture(); };
        reset.Click += (_, _) =>
        {
            EndCapture();
            codes[index] = defaultKey;
            field.Content = KeyLabel(defaultKey);
            error.Visibility = Visibility.Collapsed;
        };
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(reset, 1);
        row.Children.Add(field);
        row.Children.Add(reset);
        fields.Children.Add(new StackPanel { Spacing = 5, Children = { new TextBlock { Text = name }, row } });
    }

    void CaptureKey(int key)
    {
        if (listening < 0) return;
        if (key == (int)VirtualKey.Escape) { EndCapture(); return; }
        if (!VoiceSettings.Valid(key))
        {
            Report("此键无法绑定，请换一个键或按 Esc 取消。");
            return;
        }
        codes[listening] = key;
        error.Visibility = Visibility.Collapsed;
        EndCapture();
    }

    void EndCapture()
    {
        if (listening < 0) return;
        bindings[listening].Content = KeyLabel(codes[listening]);
        listening = -1;
    }
}
