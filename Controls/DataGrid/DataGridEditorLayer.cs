using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Arc-style single-editor overlay hosted over the viewport body.
/// Keeps at most one editing cell active across the entire grid, tracks horizontal/vertical scrolling,
/// clips strictly to its frozen/scrollable region, and survives scrolling out of the viewport without canceling the edit.
/// </summary>
internal sealed class DataGridEditorLayer : Control
{
    private sealed class RegionClipHost : Panel
    {
        public RegionClipHost()
        {
            ClipToBounds = true;
            Background = null;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            for (var i = 0; i < Children.Count; i++)
                Children[i].Measure(availableSize);
            return availableSize;
        }

        protected override Size ArrangeOverride(Size finalSize) => finalSize;
    }

    private readonly DataGrid _grid;
    private readonly DataGridViewport _viewport;
    private readonly RegionClipHost _scrollHost = new();
    private readonly RegionClipHost _leftHost = new();
    private readonly RegionClipHost _rightHost = new();

    private DataGridCell? _editorCell;
    private DataGridRow? _stubRow;
    private int _rowIndex = -1;
    private int _columnIndex = -1;
    private byte _region = DataGridRegion.Scrollable;
    private object? _dataItem;

    public DataGridEditorLayer(DataGrid grid, DataGridViewport viewport)
    {
        _grid = grid;
        _viewport = viewport;
        ClipToBounds = true;

        foreach (var host in new Control[] { _scrollHost, _leftHost, _rightHost })
        {
            LogicalChildren.Add(host);
            VisualChildren.Add(host);
        }
    }

    public bool IsEditing => _editorCell is { IsEditing: true };
    public int EditingRowIndex => _rowIndex;
    public int EditingColumnIndex => _columnIndex;
    public object? EditingItem => _dataItem;
    public DataGridCell? ActiveEditorCell => IsEditing ? _editorCell : null;
    public Control? ActiveEditingElement => IsEditing ? _editorCell?.ContentControl : null;

    public bool IsEditingCell(int rowIndex, int columnIndex) =>
        IsEditing && _rowIndex == rowIndex && _columnIndex == columnIndex;

    public bool ContainsSource(object? source)
    {
        if (!IsEditing || _editorCell is null)
            return false;

        if (source is Visual visual)
        {
            for (var cur = visual; cur is not null; cur = cur.GetVisualParent())
            {
                if (ReferenceEquals(cur, _editorCell))
                    return true;
            }
        }

        if (source is ILogical logical)
        {
            for (var cur = logical; cur is not null; cur = cur.LogicalParent)
            {
                if (ReferenceEquals(cur, _editorCell))
                    return true;
            }
        }

        return false;
    }

    public DataGridCell? Open(
        int rowIndex,
        int columnIndex,
        DataGridColumn column,
        object item,
        RoutedEventArgs? editingEventArgs)
    {
        Close();

        var layout = _grid.CurrentLayout;
        var hOff = _viewport.Offset.X;
        var (_, colWidth, region) = layout.GetColumnViewportRect(columnIndex, hOff);
        if (colWidth <= 0)
            colWidth = column.GetEffectiveWidth();

        _stubRow ??= new DataGridRow();
        _stubRow.OwningGrid = _grid;
        _stubRow.Index = rowIndex;
        _stubRow.DataContext = item;
        _stubRow.Height = _grid.RowHeight;
        _stubRow.IsSelected = _grid.IsItemSelected(item);

        _editorCell ??= new DataGridCell();
        _editorCell.OwningRow = _stubRow;
        _editorCell.Column = column;
        _editorCell.DataItem = item;
        _editorCell.DataContext = item;
        _editorCell.Width = colWidth;
        _editorCell.Height = _grid.RowHeight;
        _editorCell.IsVisible = true;

        _rowIndex = rowIndex;
        _columnIndex = columnIndex;
        _region = region;
        _dataItem = item;

        AttachEditorCell(region);

        if (!_editorCell.BeginEditForOverlay(editingEventArgs))
        {
            Close();
            return null;
        }

        InvalidateMeasure();
        InvalidateArrange();
        ArrangeEditorCell();

        if (editingEventArgs is not TextInputEventArgs)
            _editorCell.FocusEditor();

        return _editorCell;
    }

    public object? CommitAndClose()
    {
        if (_editorCell is not { IsEditing: true } cell)
        {
            Close();
            return null;
        }

        var value = cell.CommitEditForOverlay();
        Close();
        return value;
    }

    public void CancelAndClose()
    {
        if (_editorCell is { IsEditing: true } cell)
            cell.CancelEditForOverlay();
        Close();
    }

    public void Close()
    {
        if (_editorCell is not null)
        {
            _editorCell.ClearOverlayEdit();
            _editorCell.DataContext = null;
            _editorCell.DataItem = null;
            _editorCell.IsVisible = false;
            DetachEditorCell();
        }
        if (_stubRow is not null)
            _stubRow.DataContext = null;

        _rowIndex = -1;
        _columnIndex = -1;
        _dataItem = null;
    }

    public void UpdateRowIndex(int newRowIndex)
    {
        if (!IsEditing || _stubRow is null)
            return;

        _rowIndex = newRowIndex;
        _stubRow.Index = newRowIndex;
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _scrollHost.Measure(availableSize);
        _leftHost.Measure(availableSize);
        _rightHost.Measure(availableSize);
        return availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var layout = _grid.CurrentLayout;
        var hOff = _viewport.Offset.X;
        var leftEdge = Math.Clamp(layout.LeftPinEdge, 0d, finalSize.Width);
        var rightEdge = layout.RightFrozenCount > 0
            ? Math.Clamp(layout.GetRightPinEdge(hOff), leftEdge, finalSize.Width)
            : finalSize.Width;

        _leftHost.Arrange(new Rect(0, 0, leftEdge, finalSize.Height));
        _scrollHost.Arrange(new Rect(leftEdge, 0, Math.Max(0, rightEdge - leftEdge), finalSize.Height));
        _rightHost.Arrange(new Rect(rightEdge, 0, Math.Max(0, finalSize.Width - rightEdge), finalSize.Height));

        ArrangeEditorCell(leftEdge, rightEdge);
        return finalSize;
    }

    private void ArrangeEditorCell()
    {
        var layout = _grid.CurrentLayout;
        var hOff = _viewport.Offset.X;
        var width = Bounds.Width > 0 ? Bounds.Width : _viewport.Bounds.Width;
        var leftEdge = Math.Clamp(layout.LeftPinEdge, 0d, width);
        var rightEdge = layout.RightFrozenCount > 0
            ? Math.Clamp(layout.GetRightPinEdge(hOff), leftEdge, width)
            : width;
        ArrangeEditorCell(leftEdge, rightEdge);
    }

    private void ArrangeEditorCell(double leftEdge, double rightEdge)
    {
        if (!IsEditing || _editorCell is null || _columnIndex < 0 || _columnIndex >= _grid.Columns.Count)
            return;

        var layout = _grid.CurrentLayout;
        var hOff = _viewport.Offset.X;
        var vOff = _viewport.Offset.Y;
        var (vpLeft, colWidth, region) = layout.GetColumnViewportRect(_columnIndex, hOff);
        if (region != _region)
        {
            DetachEditorCell();
            _region = region;
            AttachEditorCell(region);
        }

        var paneOriginX = region switch
        {
            DataGridRegion.LeftPinned => 0d,
            DataGridRegion.RightPinned => rightEdge,
            _ => leftEdge,
        };

        var rowHeight = _grid.RowHeight;
        var y = _rowIndex * rowHeight - vOff;
        var x = vpLeft - paneOriginX;
        var w = Math.Max(1d, colWidth);
        var h = Math.Max(1d, rowHeight);

        _editorCell.Width = w;
        _editorCell.Height = h;
        _editorCell.Measure(new Size(w, h));
        _editorCell.Arrange(new Rect(x, y, w, h));
    }

    private RegionClipHost GetHost(byte region) => region switch
    {
        DataGridRegion.LeftPinned => _leftHost,
        DataGridRegion.RightPinned => _rightHost,
        _ => _scrollHost,
    };

    private void AttachEditorCell(byte region)
    {
        if (_editorCell is null)
            return;
        var host = GetHost(region);
        if (!host.Children.Contains(_editorCell))
            host.Children.Add(_editorCell);
    }

    private void DetachEditorCell()
    {
        if (_editorCell is null)
            return;
        _scrollHost.Children.Remove(_editorCell);
        _leftHost.Children.Remove(_editorCell);
        _rightHost.Children.Remove(_editorCell);
    }
}
