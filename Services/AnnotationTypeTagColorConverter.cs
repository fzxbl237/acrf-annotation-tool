using System.Globalization;
using Avalonia.Data.Converters;

namespace AcrfAnnotationTool.Services;

public sealed class AnnotationTypeTagColorConverter : IValueConverter
{
    public static AnnotationTypeTagColorConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string type
            ? type.Trim().ToLowerInvariant() switch
            {
                "header" => "blue",
                "variable" => "green",
                "value" => "orange",
                _ => null
            }
            : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
