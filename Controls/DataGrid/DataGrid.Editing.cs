using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace PatChes.Controls.DataGrid;

public partial class DataGrid
{
    private List<(object Item, DataGridBoundColumn.ItemProperty Property, object? Before)>? _editingSnapshot;

    public bool IsEditing => _viewport?.EditorLayer.IsEditing == true;

    public Control? ActiveEditor => _viewport?.EditorLayer.ActiveEditingElement;

    public bool IsEditingCell(int rowIndex, int columnIndex) =>
        _viewport?.EditorLayer.IsEditingCell(rowIndex, columnIndex) == true;

    public bool BeginEdit(int rowIndex, int columnIndex) => BeginEdit(rowIndex, columnIndex, null);

    public bool BeginEdit(object item, DataGridColumn column)
    {
        var rowIndex = FindItemIndex(item);
        var colIndex = Columns.IndexOf(column);
        return rowIndex >= 0 && colIndex >= 0 && BeginEdit(rowIndex, colIndex, null);
    }

    public void BeginEdit(DataGridCell cell)
    {
        if (cell.Column is null)
            return;

        var colIndex = Columns.IndexOf(cell.Column);
        var rowIndex = cell.OwningRow?.Index ?? (cell.DataItem is not null ? FindItemIndex(cell.DataItem) : -1);
        if (rowIndex >= 0 && colIndex >= 0)
            BeginEdit(rowIndex, colIndex, null);
    }

    private bool BeginEdit(int rowIndex, int columnIndex, TextInputEventArgs? textInput)
    {
        if (IsReadOnly || IsEditing || _viewport is null)
            return false;
        if (columnIndex < 0 || columnIndex >= Columns.Count)
            return false;

        var items = GetItemsList();
        if (rowIndex < 0 || rowIndex >= items.Count || items[rowIndex] is not { } item)
            return false;

        var column = Columns[columnIndex];
        if (!column.CanEditItem(item))
            return false;

        _pendingClickEditPosition = null;
        _validationCard?.Dismiss();
        _floatingBarManager?.ForceClose();
        _tooltipManager?.Dismiss();

        _currentPosition = new DataGridCellPosition(rowIndex, columnIndex);
        _editingSnapshot = CaptureEditingSnapshot(item, column);

        var editorCell = _viewport.EditorLayer.Open(rowIndex, columnIndex, column, item, textInput);
        if (editorCell is null)
        {
            _editingSnapshot = null;
            return false;
        }

        if (editorCell.OwningRow is { } stubRow && editorCell.ContentControl is { } editingElement)
        {
            RaiseEvent(new DataGridPreparingCellForEditEventArgs(
                column,
                stubRow,
                textInput ?? new RoutedEventArgs(),
                editingElement)
            {
                RoutedEvent = PreparingCellForEditEvent,
                Source = this,
            });
        }

        if (textInput?.Text is { Length: > 0 } text)
            editorCell.ApplyInitialTextInput(text);

        _viewport.InvalidateBodyLayers();
        _viewport.TemplateLayer.InvalidateArrange();
        return true;
    }

    internal void EndEditBeforeLayoutChange()
    {
        if (IsEditing)
            CommitEdit();

        if (IsEditing)
            CancelEdit();
    }

    public void CommitEdit()
    {
        _pendingClickEditPosition = null;
        if (_viewport?.EditorLayer is not { IsEditing: true, ActiveEditorCell: { } cell } editorLayer)
            return;

        var rowIndex = editorLayer.EditingRowIndex;
        var colIndex = editorLayer.EditingColumnIndex;
        var item = editorLayer.EditingItem;
        var column = cell.Column;

        var args = new DataGridCellEditEndingEventArgs(cell, column, DataGridEditAction.Commit);
        CellEditEnding?.Invoke(this, args);
        if (args.Cancel)
            return;

        var value = editorLayer.CommitAndClose();
        if (item is not null && column is not null)
            CommitCellValue(item, column, value);

        if (_editingSnapshot is { } snapshot)
        {
            _editingSnapshot = null;
            using var history = BeginHistory();
            foreach (var (snapItem, property, before) in snapshot)
                RecordChange(snapItem, property, before);
        }

        if (item is not null)
            _visibleRowTracker.BumpItemVersion(item);

        if (SelectionUnit == DataGridSelectionUnit.Cell && rowIndex >= 0 && colIndex >= 0)
        {
            var pos = new DataGridCellPosition(rowIndex, colIndex);
            _currentPosition = pos;
            _cellSelectionAnchor = pos;
            ApplyCellSelectionRange(pos, pos, append: false);
        }

        _viewport.TemplateLayer.RefreshItems();
        _viewport.InvalidateBodyLayers();
        FocusGridSurface();
    }

    internal void OnComboBoxDropDownClosed()
    {
        if (IsEditing)
            CommitEdit();
    }

    public void CancelEdit()
    {
        _pendingClickEditPosition = null;
        if (_viewport?.EditorLayer is not { IsEditing: true, ActiveEditorCell: { } cell } editorLayer)
            return;

        var item = editorLayer.EditingItem;
        var args = new DataGridCellEditEndingEventArgs(cell, cell.Column, DataGridEditAction.Cancel);
        CellEditEnding?.Invoke(this, args);

        editorLayer.CancelAndClose();

        if (_editingSnapshot is { } snapshot)
        {
            _editingSnapshot = null;
            foreach (var (snapItem, property, before) in snapshot)
            {
                if (!Equals(property.GetValue(snapItem), before))
                    property.SetValue(snapItem, before);
            }
        }

        if (item is not null)
            _visibleRowTracker.BumpItemVersion(item);

        _viewport.TemplateLayer.RefreshItems();
        _viewport.InvalidateBodyLayers();
    }

    internal void HandleGridTextInput(TextInputEventArgs e)
    {
        if (e.Handled || IsEditing || IsReadOnly || string.IsNullOrEmpty(e.Text) || e.Text.Any(char.IsControl))
            return;
        if (!IsGridClipboardSource(e.Source) || _searchTextBox?.IsKeyboardFocusWithin == true)
            return;
        if (_currentPosition is not { } pos)
            return;

        var items = GetItemsList();
        if (pos.RowIndex < 0 || pos.RowIndex >= items.Count ||
            pos.ColumnIndex < 0 || pos.ColumnIndex >= Columns.Count)
            return;

        var item = items[pos.RowIndex];
        var column = Columns[pos.ColumnIndex];
        if (!column.IsVisible || column.IsReadOnly || !column.SupportsTextInput || !column.CanEditItem(item))
            return;

        var isSelected = SelectionUnit == DataGridSelectionUnit.Cell
            ? _selectedCells.Contains(pos)
            : IsItemSelected(item);
        if (isSelected && BeginEdit(pos.RowIndex, pos.ColumnIndex, e))
            e.Handled = true;
    }

    private List<(object Item, DataGridBoundColumn.ItemProperty Property, object? Before)>? CaptureEditingSnapshot(
        object dataItem, DataGridColumn primaryColumn)
    {
        var list = new List<(object Item, DataGridBoundColumn.ItemProperty Property, object? Before)>();
        var seen = new HashSet<DataGridBoundColumn.ItemProperty>(ReferenceEqualityComparer.Instance);

        if (primaryColumn is DataGridBoundColumn primary && !string.IsNullOrWhiteSpace(primary.BindingPath) &&
            DataGridBoundColumn.GetItemProperty(dataItem, primary.BindingPath) is { CanRead: true, CanWrite: true } primaryProp &&
            seen.Add(primaryProp))
        {
            list.Add((dataItem, primaryProp, primaryProp.GetValue(dataItem)));
        }

        foreach (var column in Columns)
        {
            if (column is not DataGridBoundColumn bound || string.IsNullOrWhiteSpace(bound.BindingPath))
                continue;
            if (DataGridBoundColumn.GetItemProperty(dataItem, bound.BindingPath) is { CanRead: true, CanWrite: true } prop &&
                seen.Add(prop))
            {
                list.Add((dataItem, prop, prop.GetValue(dataItem)));
            }
        }

        return list.Count > 0 ? list : null;
    }

    private static void CommitCellValue(object dataItem, DataGridColumn column, object? value)
    {
        if (column is not DataGridBoundColumn boundColumn || string.IsNullOrWhiteSpace(boundColumn.BindingPath))
            return;

        var property = DataGridBoundColumn.GetItemProperty(dataItem, boundColumn.BindingPath);
        if (property?.CanWrite != true)
            return;

        var targetType = property.PropertyType;
        var convertedValue = ConvertCellValue(value, targetType);
        if (convertedValue is null && targetType.IsValueType && Nullable.GetUnderlyingType(targetType) is null)
            return;
        if (value is not null && convertedValue is null)
            return;

        var currentValue = property.GetValue(dataItem);
        if (Equals(currentValue, convertedValue) ||
            (targetType == typeof(string) &&
             string.IsNullOrEmpty(currentValue as string) &&
             string.IsNullOrEmpty(convertedValue as string)))
        {
            return;
        }

        property.SetValue(dataItem, convertedValue);
    }

    private void ClearSelectedCellValues()
    {
        if (IsReadOnly)
            return;

        using var history = BeginHistory();
        var items = GetItemsList();
        var anyChanged = false;

        foreach (var position in _selectedCells)
        {
            if (position.RowIndex < 0 || position.RowIndex >= items.Count ||
                position.ColumnIndex < 0 || position.ColumnIndex >= Columns.Count)
                continue;

            var item = items[position.RowIndex];
            var column = Columns[position.ColumnIndex];
            if (item is null || !column.CanEditItem(item) ||
                column is not DataGridBoundColumn boundColumn ||
                string.IsNullOrWhiteSpace(boundColumn.BindingPath))
                continue;

            var property = DataGridBoundColumn.GetItemProperty(item, boundColumn.BindingPath);
            if (property?.CanWrite != true)
                continue;

            var clearedValue = GetClearedCellValue(property.PropertyType);
            if (Equals(property.GetValue(item), clearedValue))
                continue;

            WriteValue(item, property, clearedValue);
            _visibleRowTracker.BumpItemVersion(item);
            anyChanged = true;
        }

        if (anyChanged)
        {
            _viewport?.TemplateLayer.RefreshItems();
            _viewport?.InvalidateBodyLayers();
        }
    }

    private static object? GetClearedCellValue(Type targetType)
    {
        if (targetType == typeof(string))
            return string.Empty;
        if (!targetType.IsValueType || Nullable.GetUnderlyingType(targetType) is not null)
            return null;
        if (targetType == typeof(int)) return 0;
        if (targetType == typeof(long)) return 0L;
        if (targetType == typeof(double)) return 0d;
        if (targetType == typeof(float)) return 0f;
        if (targetType == typeof(decimal)) return 0m;
        if (targetType == typeof(bool)) return false;
        if (targetType == typeof(short)) return (short)0;
        if (targetType == typeof(byte)) return (byte)0;
        return null;
    }

    private static object? ConvertCellValue(object? value, Type targetType)
    {
        if (value is null)
            return null;

        var valueType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (valueType.IsInstanceOfType(value))
            return value;

        try
        {
            return Convert.ChangeType(value, valueType);
        }
        catch (InvalidCastException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }
}
