using AtomUI.Desktop.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using TextBlock = AtomUI.Desktop.Controls.TextBlock;
using Window = AtomUI.Desktop.Controls.Window;

namespace AcrfAnnotationTool.Services;

public static class UiDialog
{
    private const double DialogMaxWidth = 520;
    private const double MessageMaxWidth = 440;

    public static async Task<bool> ConfirmAsync(string message, string title = "确认")
    {
        var result = await MessageBox.ShowMessageBoxModalAsync(
            BuildText(message),
            null,
            new MessageBoxOptions
            {
                Title = title,
                Style = MessageBoxStyle.Confirm,
                IsDragMovable = false,
                IsCenterOnStartup = true,
                HostType = DialogHostType.Overlay,
                IsMaskClosable = false,
                MinWidth = 420,
                MaxWidth = DialogMaxWidth
            },
            GetMainWindow());

        return result is DialogCode.Accepted;
    }

    private static Control BuildText(string? message)
    {
        return new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.WrapWithOverflow,
            MaxWidth = MessageMaxWidth
        };
    }

    private static Window? GetMainWindow()
    {
        return Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow as Window
            : null;
    }
}
