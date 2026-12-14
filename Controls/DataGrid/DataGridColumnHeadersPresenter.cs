using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Arc-style virtualized column headers presenter backed by <see cref="DataGridLayout"/>.
/// Uses three region canvases (LeftPinned, Scrollable clipped with <see cref="TranslateTransform"/>, RightPinned):
/// horizontal scrolling within a 64px window step translates the scrolling canvas via transform with zero Arrange/Measure passes.
/// </summary>
public class DataGridColumnHeadersPresenter : Control
{
    private const double WindowMargin = 240d;
    private const double WindowStep = 64d;

    public DataGrid? OwningGrid { get; set; }
    internal double HorizontalOffset { get; set; }
    internal int ArrangeCount { get; private set; }
    internal double ScrollShiftX => _scrollShift.X;

    private readonly Dictionary<int, DataGridColumnHeader> _headers = new();
    private readonly Stack<DataGridColumnHeader> _pool = new();
    private readonly Canvas _scrollCanvas = new();
    private readonly TranslateTransform _scrollShift = new();
    private readonly Border _scrollClip;
    private readonly Canvas _leftCanvas = new() { ClipToBounds = true };
    private readonly Canvas _rightCanvas = new() { ClipToBounds = true };
    private Border? _dragHandleSlot;
    private DataGridFrozenEdgeOverlay? _frozenEdgeOverlay;
    private int _windowStep = int.MinValue;
    private int _layoutVersion = -1;
    private double _lastViewportWidth = -1;

    public DataGridColumnHeadersPresenter()
    {
        ClipToBounds = true;
        _scrollCanvas.ClipToBounds = false;
        _scrollCanvas.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        _scrollCanvas.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        _scrollCanvas.RenderTransform = _scrollShift;
        _scrollClip = new Border { ClipToBounds = true, Child = _scrollCanvas };

        AddChild(_scrollClip);
        AddChild(_leftCanvas);
        AddChild(_rightCanvas);
    }

    private void AddChild(Control child)
    {
        LogicalChildren.Add(child);
        VisualChildren.Add(child);
    }

    internal void RefreshHeaders()
    {
        _layoutVersion = -1;
        _windowStep = int.MinValue;
        InvalidateMeasure();
        InvalidateArrange();
    }

    internal void ClearHeaders()
    {
        foreach (var header in _headers.Values)
            RemoveFromHost(header);
        _headers.Clear();
        _pool.Clear();
        if (_dragHandleSlot is not null)
        {
            RemoveFromHost(_dragHandleSlot);
            _dragHandleSlot = null;
        }
        _layoutVersion = -1;
        _windowStep = int.MinValue;
    }

    /// <summary>
    /// Fast path for horizontal scrolling: updates the scrolling canvas <see cref="TranslateTransform"/>
    /// with zero Arrange passes unless the scroll offset crosses a 64px realization step boundary.
    /// </summary>
    internal void OnScrolled()
    {
        if (OwningGrid is null)
            return;

        var layout = OwningGrid.CurrentLayout;
        HorizontalOffset = OwningGrid.HorizontalOffset;
        _scrollShift.X = -layout.Snap(HorizontalOffset);

        var step = (int)Math.Floor(HorizontalOffset / WindowStep);
        if (step != _windowStep)
            InvalidateArrange();

        if (layout.LeftFrozenCount > 0 || layout.RightFrozenCount > 0)
            _frozenEdgeOverlay?.InvalidateVisual();
    }

    internal void SyncHeaderText(DataGridColumn column)
    {
        foreach (var header in _headers.Values)
        {
            if (ReferenceEquals(header.OwningColumn, column))
                header.SyncHeaderText();
        }
    }

    internal void SyncSeparators()
    {
        foreach (var header in _headers.Values)
            header.SyncSeparators();
    }

    internal void SyncFilterIcons()
    {
        foreach (var header in _headers.Values)
        {
            header.SyncFilterIcon();
            header.InvalidateArrange();
        }
    }

    internal void UpdateBackground(IBrush background)
    {
        if (_dragHandleSlot is not null)
            _dragHandleSlot.Background = background;
        foreach (var header in _headers.Values)
            header.SetFrozenBackground(background);
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (OwningGrid is null || OwningGrid.Columns.Count == 0)
            return new Size(0, 0);

        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : OwningGrid.CurrentLayout.TotalWidth;
        var height = OwningGrid.ColumnHeaderHeight;
        var layout = OwningGrid.CurrentLayout;

        RealizeHeaders(layout, width, height);

        _leftCanvas.Measure(new Size(width, height));
        _scrollClip.Measure(new Size(width, height));
        _rightCanvas.Measure(new Size(width, height));
        _frozenEdgeOverlay?.Measure(new Size(width, height));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        ArrangeCount++;

        if (OwningGrid is null)
            return finalSize;

        var layout = OwningGrid.CurrentLayout;
        var height = finalSize.Height;
        var hOff = OwningGrid.HorizontalOffset;
        HorizontalOffset = hOff;

        var realizedChanged = RealizeHeaders(layout, finalSize.Width, height);

        var leftEdge = Math.Clamp(layout.LeftPinEdge, 0d, finalSize.Width);
        var rightEdge = layout.RightFrozenCount > 0
            ? Math.Clamp(layout.GetRightPinEdge(hOff), leftEdge, finalSize.Width)
            : finalSize.Width;

        _scrollShift.X = -layout.Snap(hOff);
        PositionDragHandle(layout, height);
        PositionRealizedHeaders(layout, hOff, leftEdge, rightEdge, height);

        if (realizedChanged)
        {
            _leftCanvas.Measure(new Size(leftEdge, height));
            _scrollClip.Measure(new Size(Math.Max(0, rightEdge - leftEdge), height));
            _rightCanvas.Measure(new Size(Math.Max(0, finalSize.Width - rightEdge), height));
        }

        _leftCanvas.Arrange(new Rect(0, 0, leftEdge, height));
        _scrollClip.Arrange(new Rect(leftEdge, 0, Math.Max(0, rightEdge - leftEdge), height));
        _rightCanvas.Arrange(new Rect(rightEdge, 0, Math.Max(0, finalSize.Width - rightEdge), height));

        EnsureFrozenEdgeOverlay();
        if (_frozenEdgeOverlay is not null)
        {
            _frozenEdgeOverlay.Arrange(new Rect(0, 0, finalSize.Width, height));
            if (layout.LeftFrozenCount > 0 || layout.RightFrozenCount > 0)
                _frozenEdgeOverlay.InvalidateVisual();
        }

        return finalSize;
    }

    private void PositionDragHandle(DataGridLayout layout, double height)
    {
        if (OwningGrid is null)
            return;

        if (layout.DragHandleWidth <= 0)
        {
            if (_dragHandleSlot is not null)
                _dragHandleSlot.IsVisible = false;
            return;
        }

        var headerBackground = OwningGrid.HeaderBackground ?? DataGridBrushes.Header;
        _dragHandleSlot ??= new Border { IsHitTestVisible = false };
        _dragHandleSlot.Width = layout.DragHandleWidth;
        _dragHandleSlot.Height = height;
        _dragHandleSlot.Background = headerBackground;
        _dragHandleSlot.IsVisible = true;

        var targetHost = layout.LeftFrozenCount > 0 ? _leftCanvas : _scrollCanvas;
        AttachToHost(_dragHandleSlot, targetHost);
        Canvas.SetLeft(_dragHandleSlot, 0d);
        Canvas.SetTop(_dragHandleSlot, 0d);
    }

    private void PositionRealizedHeaders(DataGridLayout layout, double hOff, double leftEdge, double rightEdge, double height)
    {
        if (OwningGrid is null)
            return;

        var headerBackground = OwningGrid.HeaderBackground ?? DataGridBrushes.Header;
        var hasFrozen = layout.LeftFrozenCount > 0 || layout.RightFrozenCount > 0;

        foreach (var (colIdx, header) in _headers)
        {
            if (colIdx < 0 || colIdx >= layout.ColumnCount)
                continue;

            var region = layout.Regions[colIdx];
            Canvas targetHost;
            double localLeft;
            double colWidth;

            if (region == DataGridRegion.LeftPinned)
            {
                targetHost = _leftCanvas;
                var (vpLeft, width, _) = layout.GetColumnViewportRect(colIdx, 0d);
                localLeft = vpLeft;
                colWidth = width;
            }
            else if (region == DataGridRegion.RightPinned)
            {
                targetHost = _rightCanvas;
                var (vpLeft, width, _) = layout.GetColumnViewportRect(colIdx, hOff);
                localLeft = vpLeft - rightEdge;
                colWidth = width;
            }
            else
            {
                targetHost = _scrollCanvas;
                // Position in unshifted scroll-canvas space; _scrollShift translates by -hOff.
                var (vpLeftAt0, width, _) = layout.GetColumnViewportRect(colIdx, 0d);
                localLeft = vpLeftAt0 - leftEdge;
                colWidth = width;
            }

            AttachToHost(header, targetHost);
            header.Width = colWidth;
            header.Height = height;
            Canvas.SetLeft(header, localLeft);
            Canvas.SetTop(header, 0d);
            header.SetFrozenBackground(!hasFrozen || region != DataGridRegion.Scrollable ? headerBackground : Brushes.Transparent);
        }
    }

    private bool RealizeHeaders(DataGridLayout layout, double viewportWidth, double height)
    {
        if (OwningGrid is null)
            return false;

        var hOff = OwningGrid.HorizontalOffset;
        var step = (int)Math.Floor(hOff / WindowStep);
        var version = OwningGrid.LayoutVersion;
        if (step == _windowStep && version == _layoutVersion && Math.Abs(viewportWidth - _lastViewportWidth) < 0.5)
            return false;

        _windowStep = step;
        _layoutVersion = version;
        _lastViewportWidth = viewportWidth;

        var wanted = new HashSet<int>();
        for (var i = 0; i < layout.LeftVisibleColumns.Length; i++)
            wanted.Add(layout.LeftVisibleColumns[i]);

        var (scrollFirst, scrollLast) = layout.GetVisibleScrollColumnRange(
            step * WindowStep,
            viewportWidth + WindowStep,
            WindowMargin);
        for (var i = scrollFirst; i <= scrollLast; i++)
            wanted.Add(layout.ScrollVisibleColumns[i]);

        for (var i = 0; i < layout.RightVisibleColumns.Length; i++)
            wanted.Add(layout.RightVisibleColumns[i]);

        List<int>? stale = null;
        foreach (var (colIdx, header) in _headers)
        {
            if (!wanted.Contains(colIdx)
                || colIdx >= OwningGrid.Columns.Count
                || !ReferenceEquals(header.OwningColumn, OwningGrid.Columns[colIdx]))
            {
                stale ??= new List<int>();
                stale.Add(colIdx);
            }
        }

        if (stale is not null)
        {
            for (var i = 0; i < stale.Count; i++)
            {
                var idx = stale[i];
                var header = _headers[idx];
                _headers.Remove(idx);
                RemoveFromHost(header);
                _pool.Push(header);
            }
        }

        foreach (var colIdx in wanted)
        {
            if (colIdx < 0 || colIdx >= OwningGrid.Columns.Count)
                continue;

            var column = OwningGrid.Columns[colIdx];
            if (!_headers.TryGetValue(colIdx, out var header))
            {
                if (_pool.Count > 0)
                {
                    header = _pool.Pop();
                    header.Height = height;
                    header.BindColumn(column);
                }
                else
                {
                    header = new DataGridColumnHeader { OwningColumn = column, Height = height };
                }

                _headers[colIdx] = header;
            }
        }

        return true;
    }

    private static void AttachToHost(Control control, Canvas target)
    {
        if (ReferenceEquals(control.Parent, target))
            return;
        RemoveFromHost(control);
        target.Children.Add(control);
    }

    private static void RemoveFromHost(Control control)
    {
        if (control.Parent is Panel parent)
            parent.Children.Remove(control);
    }

    internal void EnsureFrozenEdgeOverlay()
    {
        if (_frozenEdgeOverlay is not null)
            return;

        _frozenEdgeOverlay = new DataGridFrozenEdgeOverlay(() => OwningGrid, isHeader: true);
        AddChild(_frozenEdgeOverlay);
    }

    internal void UpdateFrozenShadowVisibility()
    {
        if (OwningGrid is null)
            return;
        EnsureFrozenEdgeOverlay();
        var layout = OwningGrid.CurrentLayout;
        if (layout.LeftFrozenCount > 0 || layout.RightFrozenCount > 0)
            _frozenEdgeOverlay?.InvalidateVisual();
    }
}
