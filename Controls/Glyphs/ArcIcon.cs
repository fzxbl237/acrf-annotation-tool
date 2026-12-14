using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;

namespace AcrfAnnotationTool.Controls;

/// <summary>
/// Renders a 24×24 stroked Lucide <see cref="ArcIcons"/> geometry inside a <see cref="PathIcon"/>
/// so it works seamlessly with AtomUI icon slots, <see cref="ButtonGroupItem"/>, and <see cref="Menus.MenuEntry"/>.
/// </summary>
public class ArcIcon : PathIcon
{
    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<ArcIcon, double>(nameof(StrokeThickness), 1.75);

    private Pen? _pen;
    private IBrush? _penBrush;
    private double _penThickness;

    static ArcIcon()
    {
        AffectsRender<ArcIcon>(DataProperty, StrokeThicknessProperty, ForegroundProperty);
        WidthProperty.OverrideDefaultValue<ArcIcon>(16);
        HeightProperty.OverrideDefaultValue<ArcIcon>(16);
        TemplateProperty.OverrideDefaultValue<ArcIcon>(null);
        IsHitTestVisibleProperty.OverrideDefaultValue<ArcIcon>(false);
    }

    public ArcIcon()
    {
    }

    public ArcIcon(Geometry data, double size = 16, double strokeThickness = 1.75)
    {
        Data = data;
        Width = size;
        Height = size;
        StrokeThickness = strokeThickness;
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsNaN(Width) ? 16 : Width, double.IsNaN(Height) ? 16 : Height);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty && Foreground is null)
        {
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var data = Data;
        if (data is null)
        {
            return;
        }

        var side = Math.Min(Bounds.Width, Bounds.Height);
        if (side <= 0)
        {
            return;
        }

        var brush = Foreground ?? (ActualThemeVariant == ThemeVariant.Dark ? Brushes.White : Brushes.Black);
        if (_pen is null || !ReferenceEquals(_penBrush, brush) || Math.Abs(_penThickness - StrokeThickness) > double.Epsilon)
        {
            _pen = new Pen(brush, StrokeThickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            _penBrush = brush;
            _penThickness = StrokeThickness;
        }

        var scale = side / 24.0;
        var offsetX = (Bounds.Width - 24.0 * scale) / 2.0;
        var offsetY = (Bounds.Height - 24.0 * scale) / 2.0;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY)))
        {
            context.DrawGeometry(null, _pen, data);
        }
    }
}

/// <summary>XAML markup extension that creates an <see cref="ArcIcon"/> from a static <see cref="ArcIcons"/> geometry.</summary>
public sealed class ArcIconExtension : MarkupExtension
{
    public ArcIconExtension()
    {
    }

    public ArcIconExtension(Geometry data)
    {
        Data = data;
    }

    [Avalonia.Metadata.Content]
    public Geometry? Data { get; set; }

    public double? Size { get; set; }

    public double StrokeThickness { get; set; } = 1.75;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var icon = new ArcIcon
        {
            Data = Data,
            StrokeThickness = StrokeThickness
        };
        if (Size is { } size)
        {
            icon.Width = size;
            icon.Height = size;
        }
        return icon;
    }
}
