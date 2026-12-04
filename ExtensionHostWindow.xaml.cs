using System.Windows;

namespace FileTabs;

/// <summary>
/// 通用独立插件小窗：一个 Window 形态的扩展一个实例（由 MainWindow 按
/// FeatureId 复用），非模态，页面通过 IExtensionHost 与主窗口实时通信。
/// </summary>
public partial class ExtensionHostWindow : Window, IExtensionHost
{
    public ExtensionFeature Feature { get; }

    public ExtensionsContext Context { get; }

    public string? InitialFolder => Context.CurrentFolder;

    public Window? OwnerWindow => this;

    public event EventHandler<string>? OpenPathRequested;

    public event EventHandler? RefreshRequested;

    public ExtensionHostWindow(ExtensionFeature feature, ExtensionsContext context)
    {
        Feature = feature;
        Context = context;
        InitializeComponent();

        Title = feature.Title;
        Width = feature.DefaultWidth;
        Height = feature.DefaultHeight;
        MinWidth = feature.MinWidth;
        MinHeight = feature.MinHeight;

        if (feature.CreateContent?.Invoke(this) is { } content)
        {
            FeatureHost.Content = content;
        }
    }

    public void RequestOpenPath(string path) => OpenPathRequested?.Invoke(this, path);

    public void RequestRefresh() => RefreshRequested?.Invoke(this, EventArgs.Empty);

    public void CloseHost() => Close();
}
