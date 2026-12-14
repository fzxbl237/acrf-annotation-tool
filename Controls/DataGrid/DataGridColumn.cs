using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Base class for DataGrid columns. Defines common properties and editing lifecycle methods.
/// Follows the ProDataGrid DataGridColumn pattern with GenerateElement/GenerateEditingElement split.
/// </summary>
public abstract class DataGridColumn : StyledElement
{
    internal static readonly IBrush DefaultCellTextForeground = DataGridBrushes.Text;

    public static readonly StyledProperty<string?> HeaderProperty =
        AvaloniaProperty.Register<DataGridColumn, string?>(nameof(Header));
    public static readonly StyledProperty<GridLength> WidthProperty =
        AvaloniaProperty.Register<DataGridColumn, GridLength>(nameof(Width), new GridLength(120, GridUnitType.Pixel));
    public static readonly StyledProperty<double> MinWidthProperty =
        AvaloniaProperty.Register<DataGridColumn, double>(nameof(MinWidth), 20);
    public static readonly StyledProperty<double> MaxWidthProperty =
        AvaloniaProperty.Register<DataGridColumn, double>(nameof(MaxWidth), 65536);
    /// <summary>
    /// Minimum width required by fixed header decorations (such as the filter icon) so narrow columns
    /// never squeeze decorations onto adjacent columns.
    /// </summary>
    public static readonly StyledProperty<double> MinimumHeaderWidthProperty =
        AvaloniaProperty.Register<DataGridColumn, double>(nameof(MinimumHeaderWidth));
    public static readonly StyledProperty<bool> IsReadOnlyProperty =
        AvaloniaProperty.Register<DataGridColumn, bool>(nameof(IsReadOnly));
    public static readonly StyledProperty<bool> IsFrozenProperty =
        AvaloniaProperty.Register<DataGridColumn, bool>(nameof(IsFrozen));
    public static readonly StyledProperty<IDataTemplate?> CellTemplateProperty =
        AvaloniaProperty.Register<DataGridColumn, IDataTemplate?>(nameof(CellTemplate));
    public static readonly StyledProperty<IDataTemplate?> EditingTemplateProperty =
        AvaloniaProperty.Register<DataGridColumn, IDataTemplate?>(nameof(EditingTemplate));
    public static readonly StyledProperty<bool> IsVisibleProperty =
        AvaloniaProperty.Register<DataGridColumn, bool>(nameof(IsVisible), true);
    public static readonly StyledProperty<bool> CanUserHideProperty =
        AvaloniaProperty.Register<DataGridColumn, bool>(nameof(CanUserHide), true);

    public string? Header { get => GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public GridLength Width { get => GetValue(WidthProperty); set => SetValue(WidthProperty, value); }
    internal double ActualWidth { get; private set; } = 120;
    internal void SetActualWidth(double width) => ActualWidth = Math.Clamp(width, GetLayoutMinWidth(), MaxWidth);
    public double MinWidth { get => GetValue(MinWidthProperty); set => SetValue(MinWidthProperty, value); }
    public double MinimumHeaderWidth { get => GetValue(MinimumHeaderWidthProperty); set => SetValue(MinimumHeaderWidthProperty, value); }
    internal double GetLayoutMinWidth() => Math.Max(MinWidth, MinimumHeaderWidth);
    public double MaxWidth { get => GetValue(MaxWidthProperty); set => SetValue(MaxWidthProperty, value); }
    public bool IsReadOnly { get => GetValue(IsReadOnlyProperty); set => SetValue(IsReadOnlyProperty, value); }
    public bool IsFrozen { get => GetValue(IsFrozenProperty); set => SetValue(IsFrozenProperty, value); }
    public IDataTemplate? CellTemplate { get => GetValue(CellTemplateProperty); set => SetValue(CellTemplateProperty, value); }
    public IDataTemplate? EditingTemplate { get => GetValue(EditingTemplateProperty); set => SetValue(EditingTemplateProperty, value); }
    public bool IsVisible { get => GetValue(IsVisibleProperty); set => SetValue(IsVisibleProperty, value); }
    public bool CanUserHide { get => GetValue(CanUserHideProperty); set => SetValue(CanUserHideProperty, value); }
    public DataGrid? DataGridOwner { get; internal set; }
    public int Index { get; internal set; } = -1;

    /// <summary>
    /// Optional AOT-safe fast value reader that bypasses Avalonia BindingProbe.
    /// Used by cell rendering, filtering, searching, and clipboard copy when provided.
    /// </summary>
    public Func<object, object?>? ValueGetter { get; set; }

    /// <summary>
    /// Optional AOT-safe fast value writer for programmatic or custom column updates.
    /// </summary>
    public Action<object, object?>? ValueSetter { get; set; }

    /// <summary>
    /// Enables OpenType tabular figures (<c>tnum</c>) so digits maintain fixed advance width while scrolling.
    /// Numeric and scrub-input columns enable this automatically.
    /// </summary>
    public bool IsTabularNumbers { get; set; }

    public bool IsFilterable { get; set; } = true;
    public bool IsFiltered => _activeFilterValues != null && _activeFilterValues.Count > 0;
    internal IReadOnlySet<string>? ActiveFilterValues => _activeFilterValues;
    private HashSet<string>? _activeFilterValues;

    public void SetFilter(HashSet<string> values)
    {
        _activeFilterValues = values;
        DataGridOwner?.OnFilterChanged(this);
    }

    public void ClearFilter()
    {
        if (_activeFilterValues == null)
            return;

        ResetFilterSilent();
        DataGridOwner?.OnFilterChanged(this);
    }

    internal void ResetFilterSilent()
    {
        _activeFilterValues = null;
    }

    internal void ClearFilterSilent() => ResetFilterSilent();

    public bool PassesFilter(object? dataItem)
    {
        if (_activeFilterValues == null || _activeFilterValues.Count == 0) return true;
        var value = GetFilterValue(dataItem);
        return _activeFilterValues.Contains(value);
    }

    internal string GetFilterValue(object? dataItem)
    {
        if (dataItem == null) return "";

        if (ValueGetter is { } getter)
            return getter(dataItem)?.ToString() ?? "";

        if (this is DataGridBoundColumn bound && !string.IsNullOrEmpty(bound.BindingPath))
        {
            if (DataGridBoundColumn.TryGetAnnotationValue(dataItem, bound.BindingPath, ignoreCase: false, out var value))
                return value?.ToString() ?? "";

            var prop = DataGridBoundColumn.GetItemProperty(dataItem, bound.BindingPath);
            if (prop != null)
            {
                var v = prop.GetValue(dataItem);
                return v?.ToString() ?? "";
            }
        }

        return dataItem.ToString() ?? "";
    }

    /// <summary>
    /// Generates the read-only display element for a cell.
    /// </summary>
    public abstract Control GenerateElement(DataGridCell cell, object? dataItem);

    /// <summary>
    /// Whether this column requires a hosted Avalonia control in display mode (placed in <see cref="DataGridTemplateLayer"/>)
    /// rather than self-drawn rendering in <see cref="DataGridCellsLayer"/>.
    /// </summary>
    internal virtual bool UsesHostedDisplay => CellTemplate != null;

    internal virtual bool TryUpdateHostedElement(Control element, object? dataItem)
    {
        if (dataItem == null)
            return false;

        element.DataContext = dataItem;
        return true;
    }

    internal virtual DataGridCellIconKind GetCellTrailingIcon(object? dataItem) => DataGridCellIconKind.None;

    internal virtual double GetCellLeftPadding() => 4d;

    internal virtual double GetCellFontSize() => 13d;

    internal virtual FontWeight GetCellFontWeight() => FontWeight.Normal;

    internal virtual IBrush GetCellForeground() => DefaultCellTextForeground;

    internal virtual TextTrimming GetCellTextTrimming() => TextTrimming.WordEllipsis;

    internal virtual bool UseTabularNumbers => false;

    internal bool EffectiveTabularNumbers => UseTabularNumbers || IsTabularNumbers;

    internal virtual bool ShowCellToolTip => false;

    internal virtual bool TryUpdateElement(DataGridCell cell, Control element, object? dataItem) => false;

    internal virtual bool CanEditItem(object? dataItem) => !IsReadOnly && dataItem != null;

    internal virtual bool ShouldBeginEditOnSingleClick(DataGridCell cell, PointerPressedEventArgs e) => false;

    internal virtual bool ShouldBeginEditOnSingleClick(object? dataItem, double localX, double cellWidth) => false;

    // Selection-only editors (such as check boxes and combo boxes) don't start on text input.
    internal virtual bool SupportsTextInput => false;

    internal virtual TextBox? GetTextInputEditor(Control editingElement) => null;

    /// <summary>
    /// Generates the editable element for a cell. Called when entering edit mode.
    /// </summary>
    public virtual Control? GenerateEditingElement(DataGridCell cell, object? dataItem)
    {
        return null;
    }

    /// <summary>
    /// Called when the cell enters editing mode. Returns the unedited value for undo support.
    /// </summary>
    public virtual object? PrepareCellForEdit(Control editingElement, RoutedEventArgs? editingEventArgs)
    {
        return null;
    }

    /// <summary>
    /// Called when the cell edit is cancelled. Reverts the editing element to its unedited value.
    /// </summary>
    public virtual void CancelCellEdit(Control editingElement, object? uneditedValue)
    {
    }

    /// <summary>
    /// Called to commit the cell edit. Reads the current value from the editing element.
    /// </summary>
    public virtual object? CommitCellEdit(Control editingElement)
    {
        return null;
    }

    /// <summary>
    /// Gets the effective width clamped between MinWidth and MaxWidth.
    /// Hidden columns contribute zero width so the layout collapses them.
    /// </summary>
    internal double GetEffectiveWidth()
    {
        if (!IsVisible) return 0;
        double minWidth = GetLayoutMinWidth();
        return Width.IsStar
            ? Math.Max(ActualWidth, minWidth)
            : Math.Clamp(Width.Value, minWidth, MaxWidth);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WidthProperty ||
            change.Property == MinWidthProperty ||
            change.Property == MaxWidthProperty ||
            change.Property == MinimumHeaderWidthProperty)
        {
            DataGridOwner?.OnColumnWidthChanged(this);
        }
        else if (change.Property == IsVisibleProperty)
        {
            DataGridOwner?.OnColumnVisibilityChanged(this);
        }
        else if (change.Property == HeaderProperty)
        {
            DataGridOwner?.OnColumnHeaderChanged(this);
        }
    }
}
