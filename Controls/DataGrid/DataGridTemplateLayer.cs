using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Hybrid hosted control layer for columns that explicitly require a real Avalonia control in display mode
/// (e.g., <see cref="DataGridTemplateColumn"/>, columns with <see cref="DataGridColumn.CellTemplate"/>,
/// or <see cref="DataGridPagesColumn"/>).
/// Only visible rows × hosted columns are realized, clipped per region (LeftPinned / Scrollable / RightPinned),
/// and recycled via per-column control pools. For standard grids without template columns, this layer creates zero controls.
/// </summary>
internal sealed class DataGridTemplateLayer : Control
{
    private readonly record struct HostKey(int RowIndex, int ColumnIndex);

    private sealed class HostedEntry
    {
        public required DataGridColumn Column;
        public required Control Control;
        public required object DataItem;
        public byte Region;
    }

    private sealed class RegionPane : Panel
    {
        public RegionPane()
        {
            ClipToBounds = true;
            Background = null;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            for (var i = 0; i < Children.Count; i++)
            {
                if (Children[i].IsVisible)
                    Children[i].Measure(availableSize);
            }
            return availableSize;
        }

        protected override Size ArrangeOverride(Size finalSize) => finalSize;
    }

    private const int MaxPoolPerColumn = 64;

    private readonly DataGrid _grid;
    private readonly DataGridViewport _viewport;
    private readonly RegionPane _scrollPane = new();
    private readonly RegionPane _leftPane = new();
    private readonly RegionPane _rightPane = new();
    private readonly Dictionary<HostKey, HostedEntry> _active = new();
    private readonly Dictionary<DataGridColumn, Stack<Control>> _pools = new();
    private readonly DataGridCell _stubCell = new();

    public DataGridTemplateLayer(DataGrid grid, DataGridViewport viewport)
    {
        _grid = grid;
        _viewport = viewport;
        ClipToBounds = true;

        foreach (var pane in new Control[] { _scrollPane, _leftPane, _rightPane })
        {
            LogicalChildren.Add(pane);
            VisualChildren.Add(pane);
        }
    }

    internal int ActiveControlCount => _active.Count;

    internal bool NeedsArrangeOnScroll => _active.Count > 0 || HasAnyHostedColumn();

    public void ClearAll()
    {
        foreach (var entry in _active.Values)
            RemoveFromPane(entry.Control, entry.Region);
        _active.Clear();
        _pools.Clear();
    }

    public void RefreshItems()
    {
        var itemCount = _grid.GetItemCount();
        var toRebuild = new List<HostKey>();
        foreach (var (key, entry) in _active)
        {
            if (key.RowIndex < 0 || key.RowIndex >= itemCount || _grid.GetRowItemAt(key.RowIndex) is not { } item)
            {
                toRebuild.Add(key);
                continue;
            }

            entry.DataItem = item;
            entry.Control.DataContext = item;
            if (!entry.Column.TryUpdateHostedElement(entry.Control, item))
                toRebuild.Add(key);
        }

        foreach (var key in toRebuild)
        {
            if (_active.Remove(key, out var stale))
                RemoveFromPane(stale.Control, stale.Region);
        }

        InvalidateArrange();
    }

    public bool TryGetHostedControl(int rowIndex, int columnIndex, out Control? control)
    {
        if (_active.TryGetValue(new HostKey(rowIndex, columnIndex), out var entry))
        {
            control = entry.Control;
            return true;
        }

        control = null;
        return false;
    }

    public bool TryFindCellForVisual(Visual? visual, out int rowIndex, out int columnIndex)
    {
        while (visual is not null && !ReferenceEquals(visual, this))
        {
            foreach (var (key, entry) in _active)
            {
                if (ReferenceEquals(entry.Control, visual))
                {
                    rowIndex = key.RowIndex;
                    columnIndex = key.ColumnIndex;
                    return true;
                }
            }
            visual = visual.GetVisualParent();
        }

        rowIndex = -1;
        columnIndex = -1;
        return false;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _scrollPane.Measure(availableSize);
        _leftPane.Measure(availableSize);
        _rightPane.Measure(availableSize);
        return availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var layout = _grid.CurrentLayout;
        var hOff = _viewport.Offset.X;
        var vOff = _viewport.Offset.Y;
        var leftEdge = Math.Clamp(layout.LeftPinEdge, 0d, finalSize.Width);
        var rightEdge = layout.RightFrozenCount > 0
            ? Math.Clamp(layout.GetRightPinEdge(hOff), leftEdge, finalSize.Width)
            : finalSize.Width;

        _leftPane.Arrange(new Rect(0, 0, leftEdge, finalSize.Height));
        _scrollPane.Arrange(new Rect(leftEdge, 0, Math.Max(0, rightEdge - leftEdge), finalSize.Height));
        _rightPane.Arrange(new Rect(rightEdge, 0, Math.Max(0, finalSize.Width - rightEdge), finalSize.Height));

        SyncAndArrangeEntries(layout, hOff, vOff, leftEdge, rightEdge, finalSize.Height);
        return finalSize;
    }

    private void SyncAndArrangeEntries(
        DataGridLayout layout,
        double hOff,
        double vOff,
        double leftEdge,
        double rightEdge,
        double bodyHeight)
    {
        var itemCount = _grid.GetItemCount();
        var rowHeight = _grid.RowHeight;
        if (itemCount == 0 || layout.ColumnCount == 0 || rowHeight <= 0 || !HasAnyHostedColumn())
        {
            if (_active.Count > 0)
                ReleaseAllActive();
            return;
        }

        var (firstRow, lastRow) = _viewport.LineWindow();
        if (firstRow > lastRow)
        {
            if (_active.Count > 0)
                ReleaseAllActive();
            return;
        }

        var visibleHostedCols = new List<int>();
        CollectHostedColumns(layout.LeftVisibleColumns, visibleHostedCols);
        var (scrollFirst, scrollLast) = layout.GetVisibleScrollColumnRange(hOff, _viewport.Bounds.Width, margin: 0d);
        if (scrollFirst <= scrollLast)
        {
            for (var i = scrollFirst; i <= scrollLast; i++)
            {
                var colIdx = layout.ScrollVisibleColumns[i];
                if (_grid.Columns[colIdx].UsesHostedDisplay)
                    visibleHostedCols.Add(colIdx);
            }
        }
        CollectHostedColumns(layout.RightVisibleColumns, visibleHostedCols);

        if (visibleHostedCols.Count == 0)
        {
            if (_active.Count > 0)
                ReleaseAllActive();
            return;
        }

        var wanted = new HashSet<HostKey>();
        for (var r = firstRow; r <= lastRow; r++)
        {
            if (r >= itemCount || _grid.GetRowItemAt(r) is null)
                continue;
            for (var c = 0; c < visibleHostedCols.Count; c++)
                wanted.Add(new HostKey(r, visibleHostedCols[c]));
        }

        // Recycle out-of-window entries back into per-column pool
        List<HostKey>? stale = null;
        foreach (var (key, entry) in _active)
        {
            if (!wanted.Contains(key) || key.ColumnIndex >= _grid.Columns.Count || !ReferenceEquals(entry.Column, _grid.Columns[key.ColumnIndex]))
            {
                stale ??= new List<HostKey>();
                stale.Add(key);
            }
        }

        if (stale is not null)
        {
            for (var i = 0; i < stale.Count; i++)
            {
                var key = stale[i];
                var entry = _active[key];
                _active.Remove(key);
                RecycleEntry(entry);
            }
        }

        var hairline = _grid.GridLineThickness;
        var showVertical = _grid.GridLinesVisibility is DataGridGridLinesVisibility.Vertical or DataGridGridLinesVisibility.Both;
        var showHorizontal = _grid.GridLinesVisibility is DataGridGridLinesVisibility.Horizontal or DataGridGridLinesVisibility.Both;
        var isDragging = _grid.IsRowDragging;
        var draggedRowIndex = _grid.DraggedRowIndex;

        for (var r = firstRow; r <= lastRow; r++)
        {
            if (r >= itemCount || _grid.GetRowItemAt(r) is not { } item)
                continue;

            var y = r * rowHeight - vOff + _grid.GetRowDragVisualOffset(r);
            var isDraggedSource = isDragging && r == draggedRowIndex;

            for (var ci = 0; ci < visibleHostedCols.Count; ci++)
            {
                var colIndex = visibleHostedCols[ci];
                var column = _grid.Columns[colIndex];
                var (vpLeft, width, region) = layout.GetColumnViewportRect(colIndex, hOff);
                var key = new HostKey(r, colIndex);

                if (!_active.TryGetValue(key, out var entry))
                {
                    var control = AcquireControl(column, item);
                    entry = new HostedEntry
                    {
                        Column = column,
                        Control = control,
                        DataItem = item,
                        Region = region,
                    };
                    _active[key] = entry;
                    AttachToPane(control, region);
                }
                else
                {
                    if (entry.Region != region)
                    {
                        RemoveFromPane(entry.Control, entry.Region);
                        entry.Region = region;
                        AttachToPane(entry.Control, region);
                    }

                    if (!ReferenceEquals(entry.DataItem, item))
                    {
                        entry.DataItem = item;
                        entry.Control.DataContext = item;
                        if (!column.TryUpdateHostedElement(entry.Control, item))
                        {
                            RemoveFromPane(entry.Control, entry.Region);
                            entry.Control = CreateControl(column, item);
                            AttachToPane(entry.Control, entry.Region);
                        }
                    }
                }

                var isEditing = _grid.IsEditingCell(r, colIndex);
                if (isEditing || isDraggedSource || y + rowHeight < 0 || y > bodyHeight || width <= 0)
                {
                    entry.Control.IsVisible = false;
                    continue;
                }

                var paneOriginX = region switch
                {
                    DataGridRegion.LeftPinned => 0d,
                    DataGridRegion.RightPinned => rightEdge,
                    _ => leftEdge,
                };

                var bindingPath = DataGrid.GetColumnBindingPath(column);
                var validation = _grid.VisibleRowTracker.GetCellValidation(item, bindingPath);
                var leftInset = validation.HasIssues ? DataGridCellsLayer.ValidationIndicatorColumnWidth : 0d;
                var cellX = vpLeft - paneOriginX + leftInset;
                var cellW = Math.Max(0d, width - leftInset - (showVertical ? hairline : 0d));
                var cellH = Math.Max(0d, rowHeight - (showHorizontal ? hairline : 0d));

                entry.Control.IsVisible = cellW > 0 && cellH > 0;
                if (entry.Control.IsVisible)
                {
                    entry.Control.Measure(new Size(cellW, cellH));
                    entry.Control.Arrange(new Rect(cellX, y, cellW, cellH));
                }
            }
        }
    }

    private bool HasAnyHostedColumn()
    {
        for (var i = 0; i < _grid.Columns.Count; i++)
        {
            if (_grid.Columns[i].IsVisible && _grid.Columns[i].UsesHostedDisplay)
                return true;
        }
        return false;
    }

    private void CollectHostedColumns(int[] regionColumns, List<int> target)
    {
        for (var i = 0; i < regionColumns.Length; i++)
        {
            var colIdx = regionColumns[i];
            if (_grid.Columns[colIdx].UsesHostedDisplay)
                target.Add(colIdx);
        }
    }

    private Control AcquireControl(DataGridColumn column, object item)
    {
        if (_pools.TryGetValue(column, out var pool) && pool.Count > 0)
        {
            var recycled = pool.Pop();
            recycled.DataContext = item;
            if (column.TryUpdateHostedElement(recycled, item))
                return recycled;
        }

        return CreateControl(column, item);
    }

    private Control CreateControl(DataGridColumn column, object item)
    {
        _stubCell.Column = column;
        _stubCell.DataItem = item;
        var control = column.GenerateElement(_stubCell, item);
        control.DataContext = item;
        _stubCell.Column = null;
        _stubCell.DataItem = null;
        return control;
    }

    private void RecycleEntry(HostedEntry entry)
    {
        entry.Control.IsVisible = false;
        RemoveFromPane(entry.Control, entry.Region);

        if (!_pools.TryGetValue(entry.Column, out var pool))
        {
            pool = new Stack<Control>();
            _pools[entry.Column] = pool;
        }

        if (pool.Count < MaxPoolPerColumn)
            pool.Push(entry.Control);
    }

    private void ReleaseAllActive()
    {
        foreach (var entry in _active.Values)
            RecycleEntry(entry);
        _active.Clear();
    }

    private RegionPane GetPane(byte region) => region switch
    {
        DataGridRegion.LeftPinned => _leftPane,
        DataGridRegion.RightPinned => _rightPane,
        _ => _scrollPane,
    };

    private void AttachToPane(Control control, byte region)
    {
        var pane = GetPane(region);
        if (!pane.Children.Contains(control))
            pane.Children.Add(control);
    }

    private void RemoveFromPane(Control control, byte region)
    {
        GetPane(region).Children.Remove(control);
    }
}
