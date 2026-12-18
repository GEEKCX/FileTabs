using System.Windows;
// WinForms (UseWindowsForms) and WPF both define MessageBox; WPF wins here.
using MessageBox = System.Windows.MessageBox;

namespace FileTabs;

/// <summary>
/// 单行文本输入对话框：标题、字段名和空输入提示由调用方传入，
/// 外观与设置页共用同一组 DynamicResource 画刷。
/// </summary>
public partial class InputDialog : Window
{
    private readonly string _emptyMessage;

    public InputDialog(string title, string label, string emptyMessage, string initialText = "")
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = label;
        InputBox.Text = initialText;
        _emptyMessage = emptyMessage;
        Loaded += (_, _) =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    /// <summary>用户点「保存」后的输入内容（已通过非空校验）。</summary>
    public string ResponseText => InputBox.Text;

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(InputBox.Text))
        {
            MessageBox.Show(this, _emptyMessage, "FileTabs",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }
}
