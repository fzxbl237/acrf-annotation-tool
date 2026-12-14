using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Singleton hover tooltip manager for self-drawn cells whose column sets <c>ShowToolTip="True"</c>.
/// </summary>
internal sealed class DataGridCellTooltipManager
{
    private readonly DataGrid _grid;
    private DispatcherTimer? _openTimer;
    private Popup? _popup;
    private TextBlock? _textBlock;
    private int _pendingRow = -1;
    private int _pendingCol = -1;
    private int _shownRow = -1;
    private int _shownCol = -1;

    public DataGridCellTooltipManager(DataGrid grid)
    {
        _grid = grid;
    }

    public void OnHoverChanged(int rowIndex, int columnIndex)
    {
        if (_grid.IsEditing || rowIndex < 0 || columnIndex < 0 || columnIndex >= _grid.Columns.Count)
        {
            Dismiss();
            return;
        }

        var column = _grid.Columns[columnIndex];
        if (!column.ShowCellToolTip || column.UsesHostedDisplay)
        {
            Dismiss();
            return;
        }

        if (_shownRow == rowIndex && _shownCol == columnIndex)
            return;

        if (_pendingRow == rowIndex && _pendingCol == columnIndex)
            return;

        Dismiss();
        _pendingRow = rowIndex;
        _pendingCol = columnIndex;
        _openTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Input, OnOpenTick);
        _openTimer.Stop();
        _openTimer.Start();
    }

    public void Dismiss()
    {
        _openTimer?.Stop();
        _pendingRow = -1;
        _pendingCol = -1;
        _shownRow = -1;
        _shownCol = -1;

        if (_popup is { IsOpen: true })
        {
            _popup.IsOpen = false;
            _popup.PlacementTarget = null;
            ((ISetLogicalParent)_popup).SetParent(null);
        }
    }

    private void OnOpenTick(object? sender, EventArgs e)
    {
        _openTimer?.Stop();
        var row = _pendingRow;
        var col = _pendingCol;
        _pendingRow = -1;
        _pendingCol = -1;

        if (_grid.IsEditing || _grid.Viewport is not { } viewport ||
            viewport.HoverCell != (row, col) ||
            col < 0 || col >= _grid.Columns.Count)
            return;

        var item = _grid.GetRowItemAt(row);
        if (item is null)
            return;

        var text = _grid.GetCellDisplayText(_grid.Columns[col], item);
        if (string.IsNullOrWhiteSpace(text))
            return;

        _textBlock ??= new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = DataGridBrushes.TooltipForeground,
            FontSize = 13,
            MaxWidth = 360,
        };
        _textBlock.Text = text;

        if (_popup is null)
        {
            var surface = new Border
            {
                Background = DataGridBrushes.TooltipBackground,
                BorderBrush = DataGridBrushes.TooltipBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 6),
                MaxWidth = 380,
                IsHitTestVisible = false,
                Child = _textBlock,
            };
            _popup = new Popup
            {
                Child = surface,
                Placement = PlacementMode.Top,
                VerticalOffset = -4,
                IsLightDismissEnabled = false,
                ShouldUseOverlayLayer = true,
            };
        }

        _popup.PlacementTarget = viewport.PositionAnchorAtCell(row, col);
        if (_popup.Parent is null)
            ((ISetLogicalParent)_popup).SetParent(_grid);
        _popup.IsOpen = true;
        _shownRow = row;
        _shownCol = col;
    }
}
