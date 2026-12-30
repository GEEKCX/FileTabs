using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using Panel = System.Windows.Controls.Panel;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;

namespace FileTabs;

/// <summary>Chrome 式扩展菜单的内容。首次打开时才构建，不增加主窗口启动开销。</summary>
internal sealed class ExtensionMenuBuilder
{
    private readonly Action<ExtensionFeature> _open;
    private readonly Action<ExtensionFeature> _enable;
    private readonly Action<ExtensionFeature, bool> _pin;
    private readonly Func<ExtensionFeature, string> _shortcut;

    internal ExtensionMenuBuilder(
        Action<ExtensionFeature> open, Action<ExtensionFeature> enable,
        Action<ExtensionFeature, bool> pin, Func<ExtensionFeature, string> shortcut)
    {
        _open = open;
        _enable = enable;
        _pin = pin;
        _shortcut = shortcut;
    }

    internal void Build(Panel host, IReadOnlyList<ExtensionFeature> enabled,
        IReadOnlyList<ExtensionFeature> disabled, ExtensionSettings settings,
        Action editLayout, Action manage)
    {
        host.Children.Clear();
        host.Children.Add(Header("扩展"));
        if (enabled.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "启用后，扩展会出现在这里和工具栏上。",
                FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 0, 10, 6),
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "FileTabs.ChromeMutedTextBrush");
            host.Children.Add(empty);
        }
        foreach (var feature in enabled)
        {
            host.Children.Add(EnabledRow(feature, ExtensionSettingsLogic.IsPinned(settings, feature.Id)));
        }

        if (disabled.Count > 0)
        {
            if (enabled.Count > 0) host.Children.Add(Separator());
            host.Children.Add(Header("未启用"));
            foreach (var feature in disabled) host.Children.Add(DisabledRow(feature));
        }

        host.Children.Add(Separator());
        if (enabled.Count > 0)
        {
            host.Children.Add(Row(LucideIconKind.GripVertical, "自由布局", null, "ExtensionMenuLayout", editLayout));
        }
        host.Children.Add(Row(LucideIconKind.Settings, "管理扩展", null, "ExtensionMenuManage", manage));
    }

    private UIElement EnabledRow(ExtensionFeature feature, bool pinned)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var shortcut = _shortcut(feature);
        UIElement? hint = null;
        if (shortcut.Length > 0)
        {
            var border = new Border
            {
                Margin = new Thickness(8, 0, 0, 0),
                Child = new TextBlock { Text = shortcut, VerticalAlignment = VerticalAlignment.Center },
            };
            border.SetResourceReference(FrameworkElement.StyleProperty, "FileTabs.KeyHint");
            hint = border;
        }
        var row = Row(feature.Icon, feature.Title, hint, "ExtensionOpen_" + feature.Id, () => _open(feature));
        row.ToolTip = feature.Description;
        grid.Children.Add(row);

        var pin = new ToggleButton
        {
            IsChecked = pinned,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new LucideIcon { Width = 15, Height = 15 },
        };
        pin.SetResourceReference(FrameworkElement.StyleProperty, "FileTabs.CommandToggle");
        AutomationProperties.SetAutomationId(pin, "ExtensionPin_" + feature.Id);
        void Describe()
        {
            var on = pin.IsChecked == true;
            ((LucideIcon)pin.Content).Kind = on ? LucideIconKind.Pin : LucideIconKind.PinOff;
            pin.ToolTip = on ? "从工具栏取消固定" : "固定到工具栏";
            AutomationProperties.SetName(pin, $"{pin.ToolTip}：{feature.Title}");
        }
        Describe();
        pin.Click += (_, _) =>
        {
            Describe();
            _pin(feature, pin.IsChecked == true);
        };
        Grid.SetColumn(pin, 1);
        grid.Children.Add(pin);
        return grid;
    }

    private UIElement DisabledRow(ExtensionFeature feature)
    {
        var action = new TextBlock { Text = "启用", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        action.SetResourceReference(TextBlock.ForegroundProperty, "FileTabs.AccentBrush");
        var row = Row(feature.Icon, feature.Title, action, "ExtensionEnable_" + feature.Id, () => _enable(feature));
        row.ToolTip = feature.Description;
        AutomationProperties.SetName(row, "启用 " + feature.Title);
        return row;
    }

    private static Button Row(LucideIconKind icon, string title, UIElement? trailing, string id, Action click)
    {
        var content = new DockPanel { LastChildFill = true };
        var glyph = new LucideIcon { Kind = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 10, 0) };
        glyph.SetResourceReference(LucideIcon.ForegroundProperty, "FileTabs.FavoritesMenuIconBrush");
        content.Children.Add(glyph);
        if (trailing is not null)
        {
            DockPanel.SetDock(trailing, Dock.Right);
            content.Children.Add(trailing);
        }
        var text = new TextBlock
        {
            Text = title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "FileTabs.ChromeTextBrush");
        content.Children.Add(text);

        var button = new Button
        {
            Content = content, Height = 34, Padding = new Thickness(10, 0, 10, 0),
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, "FileTabs.IconButtonBase");
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, title);
        button.Click += (_, _) => click();
        return button;
    }

    private static TextBlock Header(string text)
    {
        var header = new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(10, 6, 10, 4) };
        header.SetResourceReference(TextBlock.ForegroundProperty, "FileTabs.ChromeMutedTextBrush");
        return header;
    }

    private static Border Separator()
    {
        var line = new Border { Height = 1, Margin = new Thickness(4, 6, 4, 6) };
        line.SetResourceReference(Border.BackgroundProperty, "FileTabs.FavoritesMenuSeparatorBrush");
        return line;
    }
}
