using System.Text.Json;
using LauncherVI.Plugins;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Companion;

public sealed partial class Widget
{
    Border? marker;
    DispatcherQueue? ui;
    IOverlayContext? theme;
    Flyout? flyout;
    SettingsForm? form;
    Conversation? chat;
    string draft = "";

    public FrameworkElement CreateOverlay(IOverlayContext context)
    {
        theme = context;
        ui = DispatcherQueue.GetForCurrentThread();
        // Launcher VI sizes the returned root to the entire viewport on every geometry sync.
        // Only its child is a button-sized anchor, independent of card refreshes.
        marker = new Border { IsHitTestVisible = false };
        return new Canvas { IsHitTestVisible = false, Children = { marker } };
    }

    static Button? FindMenu(DependencyObject root)
    {
        if (root is Button b && AutomationProperties.GetAutomationId(b) == MoreId) return b;
        if (root is UIElement { Visibility: Visibility.Collapsed }) return null;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; ++i)
            if (FindMenu(VisualTreeHelper.GetChild(root, i)) is { } match) return match;
        return null;
    }

    void OpenMenu()
    {
        if (theme == null) return;
        var list = new StackPanel { Width = 168, Spacing = 0 };
        var menu = new Flyout();
        foreach (var page in Pages)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            row.Children.Add(new FontIcon {
                Glyph = page.Icon, FontSize = 15, Foreground = theme.Brush(ThemeBrushKeys.Muted),
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets")
            });
            row.Children.Add(new TextBlock { Text = page.Title, FontSize = 13, Foreground = theme.Brush(ThemeBrushKeys.Text) });
            var highlight = theme.Brush(ThemeBrushKeys.Soft);
            var idle = highlight is SolidColorBrush solid ? solid.Color : Microsoft.UI.Colors.Black;
            idle.A = 0;
            var button = new Button {
                Content = row, Height = 36, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10,0,10,0),
                BorderThickness = new Thickness(0), Background = new SolidColorBrush(idle),
                CornerRadius = new CornerRadius(Rounded ? 7 : 0)
            };
            button.Resources["ButtonBackgroundPointerOver"] = highlight;
            button.Resources["ButtonBackgroundPressed"] = highlight;
            // WinUI animates the template presenter back to transparent white on pointer exit.
            // Disable that brush interpolation locally, retaining the native input and focus states.
            button.Loaded += (_, _) =>
            {
                if (VisualTreeHelper.GetChildrenCount(button) > 0 &&
                    VisualTreeHelper.GetChild(button, 0) is ContentPresenter presenter)
                    presenter.BackgroundTransition = null;
            };
            AutomationProperties.SetName(button, page.Title);
            AutomationProperties.SetAutomationId(button, "Companion." + page.Id);
            button.Click += (_, _) =>
            {
                menu.Hide();
                theme?.PlaySound("selected");
                TryExecuteCommand(page.Id, null);
            };
            list.Children.Add(button);
        }
        Present(menu, list, true);
    }

    void Forward(object sender, Bridge message)
    {
        lock (gate)
        {
            if (sender != panel) throw new Hint("陪玩进程已退出，请重新打开菜单。");
            try { Send(message); }
            catch (Exception e) when (e is IOException or InvalidOperationException)
            { throw new Hint("未能连接陪玩服务，请重新打开菜单。"); }
        }
    }

    void DispatchEditor(object sender, Bridge message)
    {
        ui?.TryEnqueue(() =>
        {
            if (sender != panel || host == null || marker?.XamlRoot is not { } root) return;
            try
            {
                switch (message.Action)
                {
                    case "toggle":
                        if (flyout != null) flyout.Hide();
                        else TryExecuteCommand("show", null);
                        return;
                    case "chat": case "update":
                        if (message.Action == "update" && chat == null) return;
                        var view = JsonSerializer.Deserialize<ChatView>(message.Payload)!;
                        if (chat == null)
                        {
                            if (theme?.Window.IsMinimized == true) return;
                            var box = new Conversation(root.Size, draft, m => Forward(sender, m), host.Files);
                            Present(new Flyout(), box);
                        }
                        chat?.Update(view);
                        return;
                    case "trialResult": form?.TrialResult(message.Payload); return;
                    case "error":
                        if (form != null) form.Report(message.Payload);
                        else if (chat != null) chat.Report(message.Payload);
                        else host.ShowNotice("鲸鲸陪玩", message.Payload);
                        return;
                    case "applied":
                        draft = "";
                        theme?.PlaySound("selected");
                        if (form != null) flyout?.Hide();
                        return;
                    case "editor":
                        var edit = JsonSerializer.Deserialize<Edit>(message.Payload)!;
                        var current = new Flyout();
                        var content = new SettingsForm(edit, root.Size, m => Forward(sender, m), current.Hide);
                        Present(current, content);
                        return;
                }
            }
            catch (Exception)
            {
                host.ShowNotice("鲸鲸陪玩", "无法显示卡片内容，请返回主页后重试。");
            }
        });
    }

    static bool Rounded => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    void Present(Flyout current, FrameworkElement content, bool compact = false)
    {
        if (marker?.XamlRoot is not { } root || theme == null ||
            FindMenu(root.Content) is not { } menu || VisualTreeHelper.GetParent(marker) is not Canvas layer)
            return;
        var bounds = menu.TransformToVisual(layer).TransformBounds(new(0,0,menu.ActualWidth,menu.ActualHeight));
        marker.Width = bounds.Width;
        marker.Height = bounds.Height;
        Canvas.SetLeft(marker, bounds.Left);
        Canvas.SetTop(marker, bounds.Top);
        layer.UpdateLayout();
        flyout?.Hide();

        var screen = menu.TransformToVisual(root.Content).TransformBounds(new(0,0,menu.ActualWidth,menu.ActualHeight));
        double width = content.Width + (compact ? 18 : 38);
        current.Placement = screen.Right >= width + 6
            ? FlyoutPlacementMode.BottomEdgeAlignedRight : FlyoutPlacementMode.BottomEdgeAlignedLeft;
        current.ShouldConstrainToRootBounds = true;
        current.AreOpenCloseAnimationsEnabled = false;
        content.RequestedTheme = menu.ActualTheme;
        if (theme.Brush(ThemeBrushKeys.Text) is SolidColorBrush text)
        {
            var c = text.Color;
            content.RequestedTheme = c.R + c.G + c.B > 382 ? ElementTheme.Dark : ElementTheme.Light;
        }
        current.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            Setters = {
                new Setter(FrameworkElement.RequestedThemeProperty, content.RequestedTheme),
                new Setter(Control.PaddingProperty, compact ? new Thickness(8) : new Thickness(18,15,18,16)),
                new Setter(Control.CornerRadiusProperty, new CornerRadius(Rounded ? 12 : 0)),
                new Setter(FrameworkElement.MaxHeightProperty, Math.Max(140, root.Size.Height - 36))
            }
        };
        current.Content = content;
        current.Closed += (_, _) =>
        {
            if (content is SettingsForm settings) settings.CancelTrial();
            if (content is Conversation conversation) conversation.CancelDictation();
            if (flyout != current) return;
            if (chat != null) draft = chat.Draft;
            chat = null;
            form = null;
            flyout = null;
        };
        form = content as SettingsForm;
        chat = content as Conversation;
        flyout = current;
        current.ShowAt(marker);
    }

    void CloseEditor()
    {
        ui?.TryEnqueue(() =>
        {
            flyout?.Hide();
            chat = null;
            form = null;
            flyout = null;
            marker = null;
            theme = null;
        });
        ui = null;
    }
}
