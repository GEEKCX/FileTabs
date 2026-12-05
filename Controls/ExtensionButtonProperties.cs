using System.Windows;

namespace FileTabs;

/// <summary>
/// 扩展工具栏按钮的附加视觉状态：用于标记对应独立小窗/预览窗当前是否处于打开态，
/// 让 App.xaml 的 FileTabs.ExtensionCommandButton 模板在浅/深主题下自动渲染激活底色与底部指示条。
/// </summary>
public static class ExtensionButtonProperties
{
    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.RegisterAttached(
            "IsActive",
            typeof(bool),
            typeof(ExtensionButtonProperties),
            new FrameworkPropertyMetadata(false));

    public static bool GetIsActive(DependencyObject element)
        => (bool)element.GetValue(IsActiveProperty);

    public static void SetIsActive(DependencyObject element, bool value)
        => element.SetValue(IsActiveProperty, value);
}
