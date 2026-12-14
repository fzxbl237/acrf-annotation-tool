using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PatChes.Controls.DataGrid;

public partial class DataGrid
{
    private readonly HashSet<object> _selectedItems = new(ReferenceEqualityComparer.Instance);
    private readonly ObservableCollection<object> _selectedItemsCollection = new();
    private readonly ReadOnlyObservableCollection<object> _selectedItemsView;
    private readonly HashSet<DataGridCellPosition> _selectedCells = new();

    private DataGridCellPosition? _currentPosition;
    private DataGridCellPosition? _cellSelectionAnchor;
    private HashSet<DataGridCellPosition>? _dragSelectionBase;
    private int _selectionAnchorIndex = -1;
    private bool _isCellSelectionDragging;
    private bool _cellSelectionDidDrag;
    private bool _cellSelectionAppend;
    private Point _cellSelectionStartPoint;
    private IPointer? _cellSelectionPointer;
    private DataGridCellPosition? _pendingClickEditPosition;

    public IReadOnlyList<object> SelectedItems => _selectedItemsView;
    public IReadOnlyCollection<DataGridCellPosition> SelectedCells => _selectedCells;
    public DataGridCellPosition? CurrentCellPosition => _currentPosition;
    public DataGridCell? CurrentCell => _viewport?.EditorLayer.ActiveEditorCell;
    internal DataGridCellPosition? ActiveSelectionCell => _cellSelectionAnchor;
    internal bool IsCellSelectionDragging => _isCellSelectionDragging;

    internal bool IsItemSelected(object? item)
    {
        if (item is null)
            return false;
        if (DataGridBoundColumn.TryGetAnnotationValue(item, "IsSelected", ignoreCase: false, out var val) && val is bool isSelected)
            return isSelected;
        return _selectedItems.Contains(item);
    }

    private static void SetItemSelectedProperty(object? item, bool selected)
    {
        if (item is null)
            return;
        var prop = DataGridBoundColumn.GetItemProperty(item, "IsSelected");
        if (prop?.CanWrite == true && prop.PropertyType == typeof(bool))
            prop.SetValue(item, selected);
    }

    internal bool IsCellSelected(int rowIndex, int columnIndex) =>
        _selectedCells.Contains(new DataGridCellPosition(rowIndex, columnIndex));

    internal DataGridCellPosition? GetActiveOutlinePosition()
    {
        if (_viewport?.EditorLayer is { IsEditing: true } editor)
            return new DataGridCellPosition(editor.EditingRowIndex, editor.EditingColumnIndex);

        if (SelectionUnit == DataGridSelectionUnit.Cell)
        {
            if (_cellSelectionAnchor is { } anchor && _selectedCells.Contains(anchor))
                return anchor;
            return null;
        }

        if (_currentPosition is { } pos)
        {
            if (pos.RowIndex >= 0 && pos.RowIndex < GetItemCount() && IsItemSelected(GetRowItemAt(pos.RowIndex)))
                return pos;
        }

        return null;
    }

    public IReadOnlyList<object?> GetSelectedRowItems()
    {
        if (_selectedCells.Count == 0)
            return Array.Empty<object?>();

        var items = GetItemsList();
        return _selectedCells
            .Select(position => position.RowIndex)
            .Distinct()
            .OrderBy(index => index)
            .Where(index => index >= 0 && index < items.Count)
            .Select(index => items[index])
            .ToList();
    }

    private void SyncSelectedItemsCollection()
    {
        for (var index = _selectedItemsCollection.Count - 1; index >= 0; index--)
        {
            if (!_selectedItems.Contains(_selectedItemsCollection[index]))
                _selectedItemsCollection.RemoveAt(index);
        }

        foreach (var item in ItemsSource?.Cast<object>() ?? Enumerable.Empty<object>())
        {
            if (_selectedItems.Contains(item) && !_selectedItemsCollection.Contains(item))
                _selectedItemsCollection.Add(item);
        }
    }

    private void PruneSelectedItems()
    {
        var sourceItems = ItemsSource?.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance)
            ?? new HashSet<object>(ReferenceEqualityComparer.Instance);
        _selectedItems.RemoveWhere(item => !sourceItems.Contains(item));
        SyncSelectedItemsCollection();
    }

    private void SetRowSelection(object? item, bool clearOthers, bool selected = true)
    {
        if (clearOthers)
        {
            foreach (var existing in _selectedItems)
                SetItemSelectedProperty(existing, false);
            _selectedItems.Clear();

            var items = GetItemsList();
            for (var i = 0; i < items.Count; i++)
            {
                if (!ReferenceEquals(items[i], item))
                    SetItemSelectedProperty(items[i], false);
            }
        }

        if (item is not null)
        {
            if (selected)
                _selectedItems.Add(item);
            else
                _selectedItems.Remove(item);
            SetItemSelectedProperty(item, selected);
        }

        SyncSelectedItemsCollection();
        _viewport?.InvalidateBodyLayers();
    }

    private void SelectItem(object item)
    {
        var index = FindItemIndex(item);
        SetRowSelection(item, clearOthers: true, selected: true);
        SelectedItem = item;
        if (index >= 0)
        {
            SelectedIndex = index;
            _selectionAnchorIndex = index;
            var firstVisibleCol = GetFirstVisibleColumnIndex();
            if (firstVisibleCol >= 0)
                _currentPosition = new DataGridCellPosition(index, firstVisibleCol);
        }
        _viewport?.InvalidateBodyLayers();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SelectRowRange(int firstIndex, int lastIndex)
    {
        var items = GetItemsList();
        if (items.Count == 0)
            return;

        var start = Math.Clamp(Math.Min(firstIndex, lastIndex), 0, items.Count - 1);
        var end = Math.Clamp(Math.Max(firstIndex, lastIndex), 0, items.Count - 1);

        _selectedItems.Clear();
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is not { } item)
                continue;
            var inRange = i >= start && i <= end;
            if (inRange)
                _selectedItems.Add(item);
            SetItemSelectedProperty(item, inRange);
        }

        SyncSelectedItemsCollection();
        _viewport?.InvalidateBodyLayers();
    }

    internal void HandleViewportPointerPressed(DataGridBodyHit hit, PointerPressedEventArgs e)
    {
        var itemCount = GetItemCount();
        if (hit.RowIndex < 0 || hit.RowIndex >= itemCount || hit.ColumnIndex < 0 || hit.ColumnIndex >= Columns.Count)
            return;

        var item = GetRowItemAt(hit.RowIndex);
        if (item is null)
            return;
        var column = Columns[hit.ColumnIndex];

        if (IsEditing)
            CommitEdit();

        if (hit.IsValidationIndicator)
            ShowValidationCard(hit.RowIndex, hit.ColumnIndex, immediate: true);
        else
            _validationCard?.Dismiss();

        if (column is DataGridCheckBoxColumn checkBoxColumn)
        {
            HandleCheckBoxColumnPressed(hit, item, checkBoxColumn, e);
            return;
        }

        if (SelectionUnit == DataGridSelectionUnit.Cell)
        {
            HandleCellPointerSelection(hit, item, column, e);
            e.Handled = true;
            return;
        }

        // FullRow selection mode
        var modifiers = e.KeyModifiers;
        if (SelectionMode == DataGridSelectionMode.Extended && modifiers.HasFlag(KeyModifiers.Shift) && _selectionAnchorIndex >= 0)
        {
            SelectRowRange(_selectionAnchorIndex, hit.RowIndex);
        }
        else if (SelectionMode == DataGridSelectionMode.Extended && modifiers.HasFlag(KeyModifiers.Control))
        {
            SetRowSelection(item, clearOthers: false, selected: !IsItemSelected(item));
            _selectionAnchorIndex = hit.RowIndex;
        }
        else
        {
            SetRowSelection(item, clearOthers: true, selected: true);
            _selectionAnchorIndex = hit.RowIndex;
        }

        SelectedIndex = hit.RowIndex;
        SelectedItem = item;
        _currentPosition = new DataGridCellPosition(hit.RowIndex, hit.ColumnIndex);
        InvalidateCellOutline();
        SelectionChanged?.Invoke(this, EventArgs.Empty);

        if (!hit.IsValidationIndicator &&
            e.ClickCount == 1 && !modifiers.HasFlag(KeyModifiers.Control) && !modifiers.HasFlag(KeyModifiers.Shift) &&
            column.ShouldBeginEditOnSingleClick(item, hit.CellLocalX, hit.CellWidth))
        {
            BeginEdit(hit.RowIndex, hit.ColumnIndex);
        }
        else
        {
            FocusGridSurface();
        }

        e.Handled = true;
    }

    private void HandleCheckBoxColumnPressed(
        DataGridBodyHit hit,
        object item,
        DataGridCheckBoxColumn checkBoxColumn,
        PointerPressedEventArgs e)
    {
        var isDataBound = checkBoxColumn.Binding is not null || checkBoxColumn.ValueGetter is not null;
        if (!isDataBound)
        {
            var nextSelected = !IsItemSelected(item);
            SetRowSelection(item, clearOthers: false, selected: nextSelected);
            SelectedIndex = hit.RowIndex;
            SelectedItem = item;
            _selectionAnchorIndex = hit.RowIndex;
            _currentPosition = new DataGridCellPosition(hit.RowIndex, hit.ColumnIndex);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            FocusGridSurface();
            e.Handled = true;
            return;
        }

        var modifiers = e.KeyModifiers;
        var isExtended = SelectionMode == DataGridSelectionMode.Extended;
        var isCtrl = isExtended && modifiers.HasFlag(KeyModifiers.Control);
        var isShift = isExtended && modifiers.HasFlag(KeyModifiers.Shift);

        if (SelectionUnit == DataGridSelectionUnit.Cell)
        {
            HandleCellPointerSelection(hit, item, checkBoxColumn, e);
        }
        else
        {
            SetRowSelection(item, clearOthers: true, selected: true);
            _selectionAnchorIndex = hit.RowIndex;
            SelectedIndex = hit.RowIndex;
            SelectedItem = item;
            _currentPosition = new DataGridCellPosition(hit.RowIndex, hit.ColumnIndex);
            InvalidateCellOutline();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            FocusGridSurface();
        }

        // Plain left click toggles the bound boolean property directly; modifier clicks only select.
        if (!isCtrl && !isShift && !IsReadOnly && !checkBoxColumn.IsReadOnly && checkBoxColumn.ShowCheckBox)
        {
            var currentChecked = _valueAccessor.ReadValue(checkBoxColumn, item) is true;
            var nextChecked = !currentChecked;
            if (!string.IsNullOrWhiteSpace(checkBoxColumn.BindingPath) &&
                DataGridBoundColumn.GetItemProperty(item, checkBoxColumn.BindingPath) is { CanWrite: true } property)
            {
                WriteValue(item, property, nextChecked);
            }
            else if (checkBoxColumn.ValueSetter is { } setter)
            {
                setter(item, nextChecked);
            }

            _visibleRowTracker.BumpItemVersion(item);
            _viewport?.InvalidateBodyLayers();
        }

        e.Handled = true;
    }

    private void HandleCellPointerSelection(
        DataGridBodyHit hit,
        object? item,
        DataGridColumn column,
        PointerPressedEventArgs e)
    {
        var position = new DataGridCellPosition(hit.RowIndex, hit.ColumnIndex);
        var modifiers = e.KeyModifiers;
        var isExtended = SelectionMode == DataGridSelectionMode.Extended;
        var isCtrl = isExtended && modifiers.HasFlag(KeyModifiers.Control);
        var isShift = isExtended && modifiers.HasFlag(KeyModifiers.Shift);
        var anchor = _cellSelectionAnchor ?? position;
        _dragSelectionBase = isCtrl ? new HashSet<DataGridCellPosition>(_selectedCells) : null;

        var wasSingleSelectedCurrentCell = !isCtrl && !isShift &&
            e.ClickCount == 1 &&
            _currentPosition == position &&
            _selectedCells.Count == 1 &&
            _selectedCells.Contains(position);

        var shouldSingleClickEdit = !isCtrl && !isShift &&
            e.ClickCount == 1 &&
            column.ShouldBeginEditOnSingleClick(item, hit.CellLocalX, hit.CellWidth);

        _pendingClickEditPosition = !hit.IsValidationIndicator && column is not DataGridCheckBoxColumn &&
            (wasSingleSelectedCurrentCell || shouldSingleClickEdit)
            ? position
            : null;

        if (isShift)
        {
            ApplyCellSelectionRange(anchor, position, append: isCtrl);
        }
        else if (isCtrl)
        {
            ToggleCellSelection(position);
            _cellSelectionAnchor = position;
        }
        else
        {
            ApplyCellSelectionRange(position, position, append: false);
            _cellSelectionAnchor = position;
        }

        SelectedIndex = hit.RowIndex;
        SelectedItem = item;
        _currentPosition = position;
        InvalidateCellOutline();
        _viewport?.InvalidateBodyLayers();
        SelectionChanged?.Invoke(this, EventArgs.Empty);

        FocusGridSurface();
        if (_viewport is not null)
        {
            _isCellSelectionDragging = true;
            _cellSelectionDidDrag = false;
            _cellSelectionAppend = isCtrl;
            _cellSelectionStartPoint = e.GetPosition(_viewport);
            _cellSelectionPointer = e.Pointer;
        }
    }

    internal void UpdateCellSelectionDragFromViewport(PointerEventArgs e)
    {
        if (!_isCellSelectionDragging || !ReferenceEquals(e.Pointer, _cellSelectionPointer) || _viewport is null)
            return;
        if (!e.GetCurrentPoint(_viewport).Properties.IsLeftButtonPressed)
            return;

        var point = e.GetPosition(_viewport);
        if (Math.Abs(point.X - _cellSelectionStartPoint.X) < 3 &&
            Math.Abs(point.Y - _cellSelectionStartPoint.Y) < 3)
            return;

        _cellSelectionDidDrag = true;
        e.Pointer.Capture(_viewport);
        UpdateCellSelectionDragAtPoint(point);
        e.Handled = true;
    }

    internal void UpdateCellSelectionDragAtPoint(Point point)
    {
        if (!_isCellSelectionDragging || _viewport is null)
            return;

        if (_viewport.HitTestBody(point, clamp: true) is not { IsDragHandle: false } hit)
            return;

        var targetPos = new DataGridCellPosition(hit.RowIndex, hit.ColumnIndex);
        ApplyCellSelectionRange(_cellSelectionAnchor ?? targetPos, targetPos, append: _cellSelectionAppend);

        SelectedIndex = targetPos.RowIndex;
        SelectedItem = GetRowItemAt(targetPos.RowIndex);
        _currentPosition = targetPos;
        _viewport.InvalidateBodyLayers();
    }

    internal void CompleteCellSelectionDragFromViewport(PointerReleasedEventArgs e)
    {
        if (!_isCellSelectionDragging || !ReferenceEquals(e.Pointer, _cellSelectionPointer) || _viewport is null)
            return;

        var hit = _viewport.HitTestBody(e.GetPosition(_viewport), clamp: false);
        if (_cellSelectionDidDrag && hit is { IsDragHandle: false } draggedHit)
        {
            var targetPos = new DataGridCellPosition(draggedHit.RowIndex, draggedHit.ColumnIndex);
            ApplyCellSelectionRange(_cellSelectionAnchor ?? targetPos, targetPos, append: _cellSelectionAppend);
        }

        var didDrag = _cellSelectionDidDrag;
        var pendingEdit = _pendingClickEditPosition;
        _pendingClickEditPosition = null;
        if (ReferenceEquals(e.Pointer.Captured, _viewport))
            e.Pointer.Capture(null);
        _viewport.StopDragAutoScroll();
        _cellSelectionPointer = null;
        _cellSelectionAppend = false;
        _dragSelectionBase = null;
        _isCellSelectionDragging = false;
        _cellSelectionDidDrag = false;

        if (didDrag)
        {
            e.Handled = true;
            return;
        }

        if (!IsEditing &&
            e.InitialPressMouseButton == MouseButton.Left &&
            pendingEdit is { } editPos &&
            hit is { IsDragHandle: false } releaseHit &&
            releaseHit.RowIndex == editPos.RowIndex &&
            releaseHit.ColumnIndex == editPos.ColumnIndex &&
            _currentPosition == editPos &&
            editPos.ColumnIndex >= 0 && editPos.ColumnIndex < Columns.Count &&
            Columns[editPos.ColumnIndex] is not DataGridCheckBoxColumn)
        {
            var items = GetItemsList();
            if (editPos.RowIndex >= 0 && editPos.RowIndex < items.Count &&
                Columns[editPos.ColumnIndex].CanEditItem(items[editPos.RowIndex]))
            {
                BeginEdit(editPos.RowIndex, editPos.ColumnIndex);
            }
        }
    }

    internal void CancelCellSelectionDragFromViewport(IPointer pointer)
    {
        if (!ReferenceEquals(pointer, _cellSelectionPointer))
            return;

        _viewport?.StopDragAutoScroll();
        _cellSelectionPointer = null;
        _pendingClickEditPosition = null;
        _cellSelectionAppend = false;
        _dragSelectionBase = null;
        _isCellSelectionDragging = false;
        _cellSelectionDidDrag = false;
    }

    internal void HandleViewportDoubleTapped(DataGridBodyHit hit, TappedEventArgs e)
    {
        if (IsEditing || hit.ColumnIndex < 0 || hit.ColumnIndex >= Columns.Count)
            return;

        var column = Columns[hit.ColumnIndex];
        if (column is DataGridCheckBoxColumn)
            return;

        var items = GetItemsList();
        if (hit.RowIndex < 0 || hit.RowIndex >= items.Count)
            return;

        if (column.CanEditItem(items[hit.RowIndex]))
        {
            BeginEdit(hit.RowIndex, hit.ColumnIndex);
            e.Handled = true;
        }
    }

    public void SelectCells(DataGridCellPosition anchor, DataGridCellPosition target, bool append = false)
    {
        ApplyCellSelectionRange(anchor, target, append);
        _cellSelectionAnchor = anchor;
        _currentPosition = anchor;
        _viewport?.SelectionOverlay.SelectionChanged();
    }

    public void ClearSelectedCells()
    {
        if (_selectedCells.Count == 0)
            return;
        _selectedCells.Clear();
        _viewport?.SelectionOverlay.SelectionChanged();
        _viewport?.InvalidateBodyLayers();
        SelectedCellsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ToggleCellSelection(DataGridCellPosition position)
    {
        var next = new HashSet<DataGridCellPosition>(_selectedCells);
        if (!next.Add(position))
            next.Remove(position);
        ReplaceCellSelection(next);
    }

    private void ApplyCellSelectionRange(DataGridCellPosition anchor, DataGridCellPosition target, bool append)
    {
        var minRow = Math.Min(anchor.RowIndex, target.RowIndex);
        var maxRow = Math.Max(anchor.RowIndex, target.RowIndex);
        var minColumn = Math.Min(anchor.ColumnIndex, target.ColumnIndex);
        var maxColumn = Math.Max(anchor.ColumnIndex, target.ColumnIndex);
        var next = append
            ? new HashSet<DataGridCellPosition>(_isCellSelectionDragging && _dragSelectionBase is not null ? _dragSelectionBase : _selectedCells)
            : new HashSet<DataGridCellPosition>();

        for (var row = minRow; row <= maxRow; row++)
        {
            for (var column = minColumn; column <= maxColumn; column++)
                next.Add(new DataGridCellPosition(row, column));
        }

        ReplaceCellSelection(next);
    }

    private void ReplaceCellSelection(HashSet<DataGridCellPosition> next)
    {
        if (_selectedCells.SetEquals(next))
            return;
        _selectedCells.Clear();
        _selectedCells.UnionWith(next);
        _viewport?.SelectionOverlay.SelectionChanged();
        _viewport?.InvalidateBodyLayers();
        SelectedCellsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void FocusCell(int rowIndex, int columnIndex)
    {
        var items = GetItemsList();
        if (rowIndex < 0 || rowIndex >= items.Count || columnIndex < 0 || columnIndex >= Columns.Count)
            return;

        var pos = new DataGridCellPosition(rowIndex, columnIndex);
        _currentPosition = pos;
        SelectedIndex = rowIndex;
        SelectedItem = items[rowIndex];

        if (SelectionUnit == DataGridSelectionUnit.Cell)
        {
            ApplyCellSelectionRange(pos, pos, append: false);
            _cellSelectionAnchor = pos;
        }
        else
        {
            SetRowSelection(items[rowIndex], clearOthers: true, selected: true);
        }

        _viewport?.EnsureRowVisible(rowIndex);
        _viewport?.EnsureColumnVisible(columnIndex);
        InvalidateCellOutline();
        _viewport?.InvalidateBodyLayers();
        FocusGridSurface();
    }

    private void Navigate(int colDelta, int rowDelta)
    {
        var items = GetItemsList();
        if (items.Count == 0 || Columns.Count == 0)
            return;

        var currentRow = _currentPosition?.RowIndex ?? (SelectedIndex >= 0 ? SelectedIndex : 0);
        var currentCol = _currentPosition?.ColumnIndex ?? Math.Max(0, GetFirstVisibleColumnIndex());

        var newRow = Math.Clamp(currentRow + rowDelta, 0, items.Count - 1);
        var newCol = StepVisibleColumn(currentCol, colDelta);

        FocusCell(newRow, newCol);
    }

    private int GetFirstVisibleColumnIndex()
    {
        for (var i = 0; i < Columns.Count; i++)
        {
            if (Columns[i].IsVisible)
                return i;
        }
        return -1;
    }

    private int StepVisibleColumn(int startCol, int delta)
    {
        if (Columns.Count == 0)
            return 0;

        var col = Math.Clamp(startCol, 0, Columns.Count - 1);
        if (delta == 0)
            return col;

        var step = delta > 0 ? 1 : -1;
        var remaining = Math.Abs(delta);
        var candidate = col;
        while (remaining > 0)
        {
            var next = candidate + step;
            while (next >= 0 && next < Columns.Count && !Columns[next].IsVisible)
                next += step;
            if (next < 0 || next >= Columns.Count)
                break;
            candidate = next;
            remaining--;
        }
        return candidate;
    }

    private void EnsureRowVisible(int rowIndex) => _viewport?.EnsureRowVisible(rowIndex);

    private void EnsureHistoryColumnVisible(int columnIndex) => _viewport?.EnsureColumnVisible(columnIndex);

    public bool ScrollIntoView(object? rowModel)
    {
        if (rowModel is null)
            return false;

        var rowIndex = FindItemIndex(rowModel);
        if (rowIndex < 0)
            return false;

        void Scroll()
        {
            var currentIndex = FindItemIndex(rowModel);
            if (currentIndex < 0)
                return;

            _viewport?.EnsureRowVisible(currentIndex);
            _viewport?.SyncVisibleRows();
            if (SelectScrollIntoViewItem)
                SelectItem(rowModel);
        }

        Scroll();
        Dispatcher.UIThread.Post(Scroll, DispatcherPriority.Render);
        return true;
    }

    private void ScrollToFirstSelectedItem(IEnumerable<object>? candidates)
    {
        var item = candidates?.FirstOrDefault(IsItemSelected)
            ?? (candidates is null ? GetItemsList().Cast<object>().FirstOrDefault(IsItemSelected) : null);
        if (item is not null)
            ScrollIntoView(item);
    }

    private bool IsGridClipboardSource(object? source)
    {
        if (ReferenceEquals(source, this) || ReferenceEquals(source, _viewport))
            return true;

        if (source is Visual visual)
        {
            if (_searchBarBorder is not null && _searchBarBorder.IsVisualAncestorOf(visual))
                return false;
            if (_headerClipper is not null && _headerClipper.IsVisualAncestorOf(visual))
                return false;
            if (IsValidationCardSource(visual) || FloatingBar.IsPopupSource(visual))
                return false;
            if (_viewport is not null && _viewport.IsVisualAncestorOf(visual))
                return true;
        }

        return false;
    }

    private bool IsEditorOrSearchSource(object? source) =>
        (_viewport?.EditorLayer.ContainsSource(source) == true)
        || (_searchBarBorder is not null && source is Visual v && (_searchBarBorder == v || _searchBarBorder.IsVisualAncestorOf(v)));

    private void OnKeyDownRouted(object? sender, KeyEventArgs e)
    {
        if (e.Handled || IsEditing || IsValidationCardSource(e.Source) || !IsGridClipboardSource(e.Source))
            return;

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control))
            return;

        if (e.Key is Key.Z or Key.Y)
        {
            if (e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                Redo();
            else
                Undo();
            e.Handled = true;
        }
    }

    internal void HandleGridKeyDown(KeyEventArgs e)
    {
        if (e.Handled || IsValidationCardSource(e.Source))
            return;

        if (IsEditing)
        {
            var editingColumn = _viewport?.EditorLayer.EditingColumnIndex is { } editCol && editCol >= 0 && editCol < Columns.Count
                ? Columns[editCol]
                : null;
            if (editingColumn is DataGridPopupColumn)
                return;

            if (e.Key == Key.Escape)
            {
                CancelEdit();
                FocusGridSurface();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                CommitEdit();
                Navigate(0, 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Tab)
            {
                CommitEdit();
                Navigate(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1, 0);
                e.Handled = true;
            }
            return;
        }

        var isSearchInputFocused = _searchTextBox?.IsKeyboardFocusWithin == true;
        if (!isSearchInputFocused && IsKeyboardFocusWithin &&
            e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.Z or Key.Y)
        {
            if (e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                Redo();
            else
                Undo();
            e.Handled = true;
            return;
        }

        if (isSearchInputFocused)
            return;

        switch (e.Key)
        {
            case Key.C when IsGridClipboardSource(e.Source) && e.KeyModifiers.HasFlag(KeyModifiers.Control)
                && SelectionUnit == DataGridSelectionUnit.Cell && _selectedCells.Count > 0:
                _ = CopySelectedCellsAsync();
                e.Handled = true;
                break;
            case Key.V when IsGridClipboardSource(e.Source) && e.KeyModifiers.HasFlag(KeyModifiers.Control)
                && SelectionUnit == DataGridSelectionUnit.Cell && !IsReadOnly:
                _ = PasteSelectedCellsAsync();
                e.Handled = true;
                break;
            case Key.Delete when SelectionUnit == DataGridSelectionUnit.Cell && _selectedCells.Count > 0:
                ClearSelectedCellValues();
                e.Handled = true;
                break;
            case Key.F2:
            case Key.Enter:
                if (_currentPosition is { } pos)
                {
                    var items = GetItemsList();
                    if (pos.RowIndex >= 0 && pos.RowIndex < items.Count &&
                        pos.ColumnIndex >= 0 && pos.ColumnIndex < Columns.Count &&
                        Columns[pos.ColumnIndex].CanEditItem(items[pos.RowIndex]))
                    {
                        BeginEdit(pos.RowIndex, pos.ColumnIndex);
                        e.Handled = true;
                    }
                }
                break;
            case Key.F when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                OpenFindBar(false);
                e.Handled = true;
                break;
            case Key.H when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                OpenReplaceDialog();
                e.Handled = true;
                break;
            case Key.Escape when IsSearchBarVisible:
                CloseFindBar();
                e.Handled = true;
                break;
            case Key.Up:
                Navigate(0, -1);
                e.Handled = true;
                break;
            case Key.Down:
                Navigate(0, 1);
                e.Handled = true;
                break;
            case Key.Left:
                Navigate(-1, 0);
                e.Handled = true;
                break;
            case Key.Right:
                Navigate(1, 0);
                e.Handled = true;
                break;
            case Key.PageDown:
                Navigate(0, Math.Max(1, (int)((_viewport?.BodyHeight ?? Bounds.Height) / Math.Max(1d, RowHeight))));
                e.Handled = true;
                break;
            case Key.PageUp:
                Navigate(0, -Math.Max(1, (int)((_viewport?.BodyHeight ?? Bounds.Height) / Math.Max(1d, RowHeight))));
                e.Handled = true;
                break;
        }
    }
}
