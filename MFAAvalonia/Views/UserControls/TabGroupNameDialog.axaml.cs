using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;

namespace MFAAvalonia.Views.UserControls;

public partial class TabGroupNameDialog : UserControl
{
    public TabGroupNameDialog()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);

        // 打开就把焦点放进输入框，光标放在末尾，直接打字就行
        var input = this.FindControl<TextBox>("NameInput");
        if (input != null)
        {
            input.AttachedToVisualTree += (_, _) =>
            {
                input.Focus();
                input.CaretIndex = input.Text?.Length ?? 0;
            };
        }
    }
}
