using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Data;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Evaluates an AOT-safe <see cref="CompiledBinding"/> one-way against row items without instantiating display controls.
/// </summary>
internal sealed class DataGridBindingProbe : StyledElement
{
    public static readonly StyledProperty<object?> ValueProperty =
        AvaloniaProperty.Register<DataGridBindingProbe, object?>("Value", defaultBindingMode: BindingMode.OneWay);

    private readonly IDisposable _subscription;

    public DataGridBindingProbe(CompiledBinding binding)
    {
        _subscription = Bind(ValueProperty, CloneOneWay(binding));
    }

    public object? Read(object item)
    {
        if (!ReferenceEquals(DataContext, item))
            DataContext = item;

        var value = GetValue(ValueProperty);
        if (ReferenceEquals(value, AvaloniaProperty.UnsetValue))
            return null;
        if (value is BindingNotification notification)
            return ReferenceEquals(notification.Value, AvaloniaProperty.UnsetValue) ? null : notification.Value;

        return value;
    }

    public void Release()
    {
        if (DataContext is not null)
            DataContext = null;
    }

    public void Dispose()
    {
        Release();
        _subscription.Dispose();
    }

    private static CompiledBinding CloneOneWay(CompiledBinding compiled) => new()
    {
        Path = compiled.Path,
        Source = compiled.Source,
        Converter = compiled.Converter,
        ConverterParameter = compiled.ConverterParameter,
        ConverterCulture = compiled.ConverterCulture,
        FallbackValue = compiled.FallbackValue,
        TargetNullValue = compiled.TargetNullValue,
        StringFormat = compiled.StringFormat,
        Priority = compiled.Priority,
        Mode = BindingMode.OneWay,
    };
}

/// <summary>
/// AOT-safe cell value accessor: checks <see cref="DataGridColumn.ValueGetter"/> first, then direct
/// <see cref="DataGridBoundColumn.TryGetAnnotationValue"/> (zero binding overhead, zero reflection),
/// falling back to a cached <see cref="DataGridBindingProbe"/> for converters/StringFormat or custom item types.
/// </summary>
internal sealed class DataGridValueAccessor : IDisposable
{
    private readonly Dictionary<DataGridColumn, (CompiledBinding? Binding, DataGridBindingProbe? Probe)> _probes = new();

    public object? ReadValue(DataGridColumn column, object? item)
    {
        if (item is null)
            return null;

        if (column.ValueGetter is { } getter)
            return getter(item);

        if (column is DataGridBoundColumn bound)
        {
            if (bound.Binding is CompiledBinding compiled)
            {
                if (compiled.Converter is null &&
                    string.IsNullOrEmpty(compiled.StringFormat) &&
                    compiled.Source is null &&
                    !string.IsNullOrWhiteSpace(bound.BindingPath) &&
                    DataGridBoundColumn.TryGetAnnotationValue(item, bound.BindingPath, ignoreCase: false, out var fastValue))
                {
                    return fastValue;
                }

                var probe = GetOrCreateProbe(column, compiled);
                if (probe is not null)
                    return probe.Read(item);
            }

            if (!string.IsNullOrWhiteSpace(bound.BindingPath))
            {
                if (DataGridBoundColumn.TryGetAnnotationValue(item, bound.BindingPath, ignoreCase: false, out var direct))
                    return direct;
                return DataGridBoundColumn.GetItemProperty(item, bound.BindingPath)?.GetValue(item);
            }
        }

        return item;
    }

    public string ReadText(DataGridColumn column, object? item)
    {
        var value = ReadValue(column, item);
        return value?.ToString() ?? string.Empty;
    }

    private DataGridBindingProbe? GetOrCreateProbe(DataGridColumn column, CompiledBinding binding)
    {
        if (_probes.TryGetValue(column, out var cached))
        {
            if (ReferenceEquals(cached.Binding, binding))
                return cached.Probe;

            cached.Probe?.Dispose();
        }

        var probe = new DataGridBindingProbe(binding);
        _probes[column] = (binding, probe);
        return probe;
    }

    public void ReleaseAll()
    {
        foreach (var entry in _probes.Values)
            entry.Probe?.Release();
    }

    public void Clear()
    {
        foreach (var entry in _probes.Values)
            entry.Probe?.Dispose();
        _probes.Clear();
    }

    public void Dispose() => Clear();
}
