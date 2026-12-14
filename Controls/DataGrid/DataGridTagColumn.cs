using System.Globalization;
using AtomTag = AtomUI.Desktop.Controls.Tag;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;

namespace PatChes.Controls.DataGrid;

public class DataGridTagColumn : DataGridBoundColumn
{
    public static readonly StyledProperty<IValueConverter?> ColorConverterProperty =
        AvaloniaProperty.Register<DataGridTagColumn, IValueConverter?>(nameof(ColorConverter));

    public static readonly StyledProperty<object?> ColorConverterParameterProperty =
        AvaloniaProperty.Register<DataGridTagColumn, object?>(nameof(ColorConverterParameter));

    public IValueConverter? ColorConverter
    {
        get => GetValue(ColorConverterProperty);
        set => SetValue(ColorConverterProperty, value);
    }

    public object? ColorConverterParameter
    {
        get => GetValue(ColorConverterParameterProperty);
        set => SetValue(ColorConverterParameterProperty, value);
    }

    public DataGridTagColumn()
    {
        IsReadOnly = true;
    }

    internal string? ResolveTagColorKey(object? value)
    {
        if (ColorConverter != null)
            return ColorConverter.Convert(value, typeof(string), ColorConverterParameter, CultureInfo.CurrentCulture)?.ToString();

        return value?.ToString();
    }

    public override Control GenerateElement(DataGridCell cell, object? dataItem)
    {
        var tag = new AtomTag
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0),
        };

        if (Binding == null || dataItem == null)
        {
            return tag;
        }

        var textBinding = CloneBinding(Binding, BindingMode.OneWay);
        tag.Bind(AtomTag.TextProperty, textBinding);

        if (ColorConverter == null)
        {
            return tag;
        }

        var colorBinding = CloneBinding(Binding, BindingMode.OneWay);
        if (colorBinding is Binding colorDataBinding)
        {
            colorDataBinding.Converter = ColorConverter;
            colorDataBinding.ConverterParameter = ColorConverterParameter;
        }
        if (colorBinding is CompiledBinding compiledColorBinding)
        {
            compiledColorBinding.Converter = ColorConverter;
            compiledColorBinding.ConverterParameter = ColorConverterParameter;
        }
        tag.Bind(AtomTag.TagColorProperty, colorBinding);

        return tag;
    }

    public override Control? GenerateEditingElement(DataGridCell cell, object? dataItem) => null;

    protected override Control? GenerateEditingElementDirect(DataGridCell cell, object? dataItem) => null;
}
