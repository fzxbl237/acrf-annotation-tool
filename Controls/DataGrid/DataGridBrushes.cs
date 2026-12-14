using Avalonia.Media;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Immutable light-theme palette used by self-drawn DataGrid layers in AcrfAnnotationTool.
/// </summary>
internal static class DataGridBrushes
{
    public static readonly SolidColorBrush Surface = new(Color.Parse("#FFFFFF"));
    public static readonly SolidColorBrush Header = new(Color.Parse("#FAFAFB"));
    public static readonly SolidColorBrush Subtle = new(Color.Parse("#F5F5F5"));
    public static readonly SolidColorBrush Text = new(Color.Parse("#181D1F"));
    public static readonly SolidColorBrush HeaderText = new(Color.Parse("#333333"));
    public static readonly SolidColorBrush MutedText = new(Color.Parse("#8C8C8C"));
    public static readonly SolidColorBrush Border = new(Color.Parse("#D9D9D9"));
    public static readonly SolidColorBrush Divider = new(Color.Parse("#E5E7EB"));
    public static readonly SolidColorBrush Hover = new(Color.Parse("#F5FAFF"));
    public static readonly SolidColorBrush Selected = new(Color.Parse("#E6F4FF"));
    public static readonly SolidColorBrush Pressed = new(Color.Parse("#E0E0E0"));
    public static readonly SolidColorBrush Link = new(Color.Parse("#1677FF"));
    public static readonly SolidColorBrush FrozenEdgeShadow = new(Color.Parse("#22000000"));
    public static readonly SolidColorBrush SearchFill = new(Color.Parse("#FFF3B0"));
    public static readonly SolidColorBrush CurrentSearchFill = new(Color.Parse("#FFE082"));

    public static readonly SolidColorBrush ErrorAccent = new(Color.Parse("#FF4D4F"));
    public static readonly SolidColorBrush ErrorFill = new(Color.Parse("#FFF2F0"));
    public static readonly SolidColorBrush ErrorBorder = new(Color.Parse("#FFCCC7"));
    public static readonly SolidColorBrush ErrorText = new(Color.Parse("#CF1322"));
    public static readonly SolidColorBrush ErrorTip = new(Color.Parse("#FFF2F0"));

    public static readonly SolidColorBrush WarningAccent = new(Color.Parse("#FAAD14"));
    public static readonly SolidColorBrush WarningFill = new(Color.Parse("#FFFBE6"));
    public static readonly SolidColorBrush WarningBorder = new(Color.Parse("#FFE58F"));
    public static readonly SolidColorBrush WarningText = new(Color.Parse("#D48806"));
    public static readonly SolidColorBrush WarningTip = new(Color.Parse("#FFFBE6"));

    public static readonly SolidColorBrush InfoAccent = new(Color.Parse("#1677FF"));
    public static readonly SolidColorBrush InfoFill = new(Color.Parse("#E6F4FF"));
    public static readonly SolidColorBrush InfoBorder = new(Color.Parse("#91CAFF"));
    public static readonly SolidColorBrush InfoText = new(Color.Parse("#0958D9"));
    public static readonly SolidColorBrush InfoTip = new(Color.Parse("#E6F4FF"));

    public static readonly SolidColorBrush SuccessFill = new(Color.Parse("#F6FFED"));
    public static readonly SolidColorBrush SuccessBorder = new(Color.Parse("#B7EB8F"));
    public static readonly SolidColorBrush SuccessText = new(Color.Parse("#389E0D"));

    public static readonly SolidColorBrush TooltipBackground = new(Color.Parse("#FFFFFF"));
    public static readonly SolidColorBrush TooltipBorder = new(Color.Parse("#DCDCDC"));
    public static readonly SolidColorBrush TooltipForeground = new(Color.Parse("#181D1F"));
}
