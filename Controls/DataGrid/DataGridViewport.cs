using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AtomEmpty = AtomUI.Desktop.Controls.Empty;

namespace PatChes.Controls.DataGrid;

internal readonly record struct DataGridBodyHit(
    int RowIndex,
    int ColumnIndex,
    bool IsDragHandle,
    bool IsValidationIndicator,
    double CellLocalX,
    double CellWidth);

/// <summary>
/// Arc-style <see cref="ILogicalScrollable"/> viewport hosted inside a <see cref="ScrollViewer"/>.
/// Keeps the virtualized header stuck to the top, draws body rows in three clipped self-drawn layers
/// (LeftPinned / Scrollable / RightPinned), hosts optional pooled template controls for CellTemplate columns,
/// hosts the single cell editor overlay, and routes pointer/keyboard/context-menu input.
/// </summary>
internal sealed class DataGridViewport : Control, ILogicalScrollable
{
    private const int OverscanLines = 4;
    private const double AutoScrollEdgeMargin = 8d;
    private static readonly TimeSpan AutoScrollInterval = TimeSpan.FromMilliseconds(16);

    private readonly DataGrid _grid;
    private readonly DataGridCellsLayer _scrollCells;
    private readonly DataGridCellsLayer _leftPinnedCells;
    private readonly DataGridCellsLayer _rightPinnedCells;
    private readonly DataGridTemplateLayer _templateLayer;
    private readonly DataGridFrozenEdgeOverlay _bodyFrozenEdgeOverlay;
    private readonly DataGridSelectionOverlay _selectionOverlay;
    private readonly DataGridEditorLayer _editorLayer;
    private readonly Panel _dragFeedbackHost;
    private readonly Border _hoverAnchor;
    private readonly Border _headerClipper;
    private readonly DataGridColumnHeadersPresenter _headersPresenter;
    private readonly AtomEmpty _emptyState;

    private EventHandler? _scrollInvalidated;
    private Vector _offset;
    private Size _extent;
    private Size _viewportSize;
    private int _hoverRow = -1;
    private int _hoverColumn = -1;
    private int _hoverDragHandleRow = -1;
    private Rect _hoverAnchorRect;
    private bool _hasHoverAnchor;
    private double _lastFrozenContentBottom = -1d;
    private bool _hadLeftPinned;
    private bool _hadRightPinned;
    private bool _hadFrozenOverlay;
    private DispatcherTimer? _autoScrollTimer;
    private Point _lastDragPointerPoint;

    private static Cursor? s_sizeAllCursor;

    public DataGridViewport(DataGrid grid, Border headerClipper, DataGridColumnHeadersPresenter headersPresenter, AtomEmpty emptyState)
    {
        _grid = grid;
        _headerClipper = headerClipper;
        _headersPresenter = headersPresenter;
        _emptyState = emptyState;

        Focusable = true;
        FocusAdorner = null;
        ClipToBounds = true;

        _scrollCells = new DataGridCellsLayer(grid, this, DataGridRegion.Scrollable);
        _leftPinnedCells = new DataGridCellsLayer(grid, this, DataGridRegion.LeftPinned);
        _rightPinnedCells = new DataGridCellsLayer(grid, this, DataGridRegion.RightPinned);
        _templateLayer = new DataGridTemplateLayer(grid, this);
        _bodyFrozenEdgeOverlay = new DataGridFrozenEdgeOverlay(() => grid, isHeader: false);
        _selectionOverlay = new DataGridSelectionOverlay(grid);
        _editorLayer = new DataGridEditorLayer(grid, this);
        _dragFeedbackHost = new Panel { IsHitTestVisible = false, ClipToBounds = true };
        _hoverAnchor = new Border { IsHitTestVisible = false, IsVisible = false };

        foreach (var child in new Control[]
        {
            _scrollCells,
            _leftPinnedCells,
            _rightPinnedCells,
            _templateLayer,
            _bodyFrozenEdgeOverlay,
            _editorLayer,
            _selectionOverlay,
            _dragFeedbackHost,
            _emptyState,
            _hoverAnchor,
            _headerClipper
        })
        {
            LogicalChildren.Add(child);
            VisualChildren.Add(child);
        }

        AddHandler(DoubleTappedEvent, OnBodyDoubleTapped);
        AddHandler(ContextRequestedEvent, OnBodyContextRequested);
    }

    internal DataGridCellsLayer LeftPinnedCells => _leftPinnedCells;
    internal DataGridCellsLayer ScrollCells => _scrollCells;
    internal DataGridCellsLayer RightPinnedCells => _rightPinnedCells;
    internal DataGridTemplateLayer TemplateLayer => _templateLayer;
    internal DataGridSelectionOverlay SelectionOverlay => _selectionOverlay;
    internal DataGridEditorLayer EditorLayer => _editorLayer;
    internal DataGridFrozenEdgeOverlay BodyFrozenEdgeOverlay => _bodyFrozenEdgeOverlay;
    internal Panel DragFeedbackHost => _dragFeedbackHost;
    internal Border HoverAnchor => _hoverAnchor;

    internal Vector Offset => _offset;
    internal int HoverRow => _hoverRow;
    internal (int Row, int Column) HoverCell => (_hoverRow, _hoverColumn);
    internal int HoverDragHandleRow => _hoverDragHandleRow;
    internal double HeaderHeight => _grid.ColumnHeaderHeight;
    internal double BodyTop => HeaderHeight;
    internal double BodyHeight => Math.Max(0d, (Bounds.Height > 0 ? Bounds.Height : _viewportSize.Height) - BodyTop);

    internal int TotalCachedTextCount =>
        _leftPinnedCells.CachedTextCount + _scrollCells.CachedTextCount + _rightPinnedCells.CachedTextCount;

    internal int LeftPinnedInvalidations { get; private set; }
    internal int ScrollCellsInvalidations { get; private set; }
    internal int RightPinnedInvalidations { get; private set; }
    internal int FrozenEdgeInvalidations { get; private set; }
    internal int SelectionOverlayInvalidations { get; private set; }
    internal bool IsAutoScrolling => _autoScrollTimer?.IsEnabled == true;

    #region ILogicalScrollable

    bool ILogicalScrollable.CanHorizontallyScroll { get; set; } = true;
    bool ILogicalScrollable.CanVerticallyScroll { get; set; } = true;
    bool ILogicalScrollable.IsLogicalScrollEnabled => true;

    Size ILogicalScrollable.ScrollSize => new(50, Math.Max(1d, _grid.RowHeight));

    Size ILogicalScrollable.PageScrollSize => new(
        Math.Max(50, _grid.CurrentLayout.ScrollableVisibleWidth),
        Math.Max(_grid.RowHeight, BodyHeight - _grid.RowHeight));

    Size IScrollable.Extent => _extent;
    Size IScrollable.Viewport => _viewportSize;
    bool IScrollable.CanHorizontallyScroll => ((ILogicalScrollable)this).CanHorizontallyScroll;
    bool IScrollable.CanVerticallyScroll => ((ILogicalScrollable)this).CanVerticallyScroll;

    Vector IScrollable.Offset
    {
        get => _offset;
        set => SetOffset(value);
    }

    event EventHandler? ILogicalScrollable.ScrollInvalidated
    {
        add => _scrollInvalidated += value;
        remove => _scrollInvalidated -= value;
    }

    bool ILogicalScrollable.BringIntoView(Control target, Rect targetRect) => false;
    Control? ILogicalScrollable.GetControlInDirection(NavigationDirection direction, Control? from) => null;
    void ILogicalScrollable.RaiseScrollInvalidated(EventArgs e) => _scrollInvalidated?.Invoke(this, e);

    private Vector ClampOffset(Vector value)
    {
        var maxX = Math.Max(0d, _extent.Width - _viewportSize.Width);
        var maxY = Math.Max(0d, _extent.Height - _viewportSize.Height);
        return new Vector(Math.Clamp(value.X, 0d, maxX), Math.Clamp(value.Y, 0d, maxY));
    }

    internal void SetOffset(Vector value)
    {
        var clamped = ClampOffset(value);
        var horizontal = Math.Abs(clamped.X - _offset.X) >= 0.001;
        var vertical = Math.Abs(clamped.Y - _offset.Y) >= 0.001;
        if (!horizontal && !vertical)
            return;

        _offset = clamped;
        OnScrolled(horizontal, vertical);
    }

    internal void SetHorizontalOffset(double x) => SetOffset(new Vector(x, _offset.Y));
    internal void SetVerticalOffset(double y) => SetOffset(new Vector(_offset.X, y));

    private double ComputeFrozenContentBottom()
    {
        var contentHeight = _grid.GetItemCount() * _grid.RowHeight;
        return Math.Min(BodyHeight, Math.Max(0d, contentHeight - _offset.Y));
    }

    private void OnScrolled(bool horizontal, bool vertical)
    {
        _grid.OnViewportScrolled(horizontal);

        // Vertical scroll never changes header positions or horizontal frozen shadows.
        if (horizontal)
            _headersPresenter.OnScrolled();

        var layout = _grid.CurrentLayout;
        var hasLeftPinned = layout.LeftFrozenCount > 0;
        var hasRightPinned = layout.RightFrozenCount > 0;

        if (vertical)
        {
            if (hasLeftPinned)
            {
                _leftPinnedCells.InvalidateVisual();
                LeftPinnedInvalidations++;
            }

            _scrollCells.InvalidateVisual();
            ScrollCellsInvalidations++;

            if (hasRightPinned)
            {
                _rightPinnedCells.InvalidateVisual();
                RightPinnedInvalidations++;
            }
        }
        else if (horizontal)
        {
            // Pure horizontal scroll leaves pinned columns fixed on screen with the same rows.
            _scrollCells.InvalidateVisual();
            ScrollCellsInvalidations++;
        }

        if (hasLeftPinned || hasRightPinned)
        {
            var contentBottom = ComputeFrozenContentBottom();
            if (horizontal || Math.Abs(contentBottom - _lastFrozenContentBottom) > 0.25)
            {
                _lastFrozenContentBottom = contentBottom;
                _bodyFrozenEdgeOverlay.InvalidateVisual();
                FrozenEdgeInvalidations++;
            }
        }

        if (_selectionOverlay.HasVisualOverlay)
        {
            _selectionOverlay.InvalidateVisual();
            SelectionOverlayInvalidations++;
        }

        if (_templateLayer.NeedsArrangeOnScroll)
            _templateLayer.InvalidateArrange();

        if (_editorLayer.IsEditing)
            _editorLayer.InvalidateArrange();

        if (vertical)
            SyncVisibleRows();

        _scrollInvalidated?.Invoke(this, EventArgs.Empty);
    }

    #endregion

    #region Layout & Rendering

    internal (int First, int Last) LineWindow()
    {
        var count = _grid.GetItemCount();
        var rowHeight = Math.Max(1d, _grid.RowHeight);
        if (count <= 0)
            return (0, -1);

        var bodyH = BodyHeight > 1 ? BodyHeight : 600d;
        var first = Math.Max(0, (int)Math.Floor(_offset.Y / rowHeight) - OverscanLines);
        var last = Math.Min(count - 1, (int)Math.Ceiling((_offset.Y + bodyH) / rowHeight) + OverscanLines);
        return (first, last);
    }

    internal void SyncVisibleRows()
    {
        var (first, last) = LineWindow();
        if (_grid.IsDataSourceMode)
        {
            _grid.RequestDataSourceRows(first, last);
            if (_grid.VisibleRowTracker.SyncVisibleWindow(_grid.GetRowItemAt, _grid.GetItemCount(), first, last))
                _grid.UpdateGridValidationState();
            return;
        }

        var items = _grid.GetItemsListInternal();
        if (_grid.VisibleRowTracker.SyncVisibleWindow(items, first, last))
            _grid.UpdateGridValidationState();
    }

    internal void InvalidateCellLayers()
    {
        var layout = _grid.CurrentLayout;
        var hasLeftPinned = layout.LeftFrozenCount > 0;
        var hasRightPinned = layout.RightFrozenCount > 0;

        if (hasLeftPinned || _hadLeftPinned)
        {
            _leftPinnedCells.InvalidateVisual();
            LeftPinnedInvalidations++;
            _hadLeftPinned = hasLeftPinned;
        }

        _scrollCells.InvalidateVisual();
        ScrollCellsInvalidations++;

        if (hasRightPinned || _hadRightPinned)
        {
            _rightPinnedCells.InvalidateVisual();
            RightPinnedInvalidations++;
            _hadRightPinned = hasRightPinned;
        }
    }

    internal void InvalidateBodyLayers()
    {
        InvalidateCellLayers();

        var layout = _grid.CurrentLayout;
        var hasFrozen = layout.LeftFrozenCount > 0 || layout.RightFrozenCount > 0;
        if (hasFrozen || _hadFrozenOverlay)
        {
            _lastFrozenContentBottom = hasFrozen ? ComputeFrozenContentBottom() : -1d;
            _bodyFrozenEdgeOverlay.InvalidateVisual();
            FrozenEdgeInvalidations++;
            _hadFrozenOverlay = hasFrozen;
        }

        _selectionOverlay.InvalidateVisual();
        SelectionOverlayInvalidations++;
        _headersPresenter.UpdateFrozenShadowVisibility();
    }

    internal void InvalidateText()
    {
        _leftPinnedCells.ClearText();
        _scrollCells.ClearText();
        _rightPinnedCells.ClearText();
        InvalidateBodyLayers();
    }

    internal void RefreshLayoutMetrics()
    {
        InvalidateMeasure();
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : _grid.CurrentLayout.TotalWidth;
        var scale = LayoutHelper.GetLayoutScale(this);
        var layout = _grid.RebuildLayout(width, scale);

        var headerHeight = HeaderHeight;
        var contentHeight = headerHeight + _grid.GetItemCount() * _grid.RowHeight;
        var height = double.IsFinite(availableSize.Height) ? availableSize.Height : contentHeight;

        _headerClipper.Measure(new Size(width, headerHeight));
        var bodySize = new Size(width, Math.Max(0d, height - headerHeight));

        _scrollCells.Measure(bodySize);
        _leftPinnedCells.Measure(bodySize);
        _rightPinnedCells.Measure(bodySize);
        _templateLayer.Measure(bodySize);
        _bodyFrozenEdgeOverlay.Measure(bodySize);
        _selectionOverlay.Measure(bodySize);
        _editorLayer.Measure(bodySize);
        _dragFeedbackHost.Measure(bodySize);
        _emptyState.Measure(bodySize);

        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : layout.TotalWidth, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var scale = LayoutHelper.GetLayoutScale(this);
        var layout = _grid.RebuildLayout(finalSize.Width, scale);

        var headerHeight = HeaderHeight;
        var bodyTop = headerHeight;
        var bodyHeight = Math.Max(0d, finalSize.Height - bodyTop);
        var totalHeight = headerHeight + _grid.GetItemCount() * _grid.RowHeight;

        var extent = new Size(
            Math.Max(layout.TotalWidth, finalSize.Width),
            Math.Max(totalHeight, finalSize.Height));

        var changed = extent != _extent || finalSize != _viewportSize;
        _extent = extent;
        _viewportSize = finalSize;

        var clamped = ClampOffset(_offset);
        var moved = Math.Abs(clamped.X - _offset.X) >= 0.001 || Math.Abs(clamped.Y - _offset.Y) >= 0.001;
        _offset = clamped;

        var leftEdge = Math.Clamp(layout.LeftPinEdge, 0d, finalSize.Width);
        var rightEdge = layout.RightFrozenCount > 0
            ? Math.Clamp(layout.GetRightPinEdge(_offset.X), leftEdge, finalSize.Width)
            : finalSize.Width;

        _leftPinnedCells.Arrange(new Rect(0, bodyTop, leftEdge, bodyHeight));
        _scrollCells.Arrange(new Rect(leftEdge, bodyTop, Math.Max(0, rightEdge - leftEdge), bodyHeight));
        _rightPinnedCells.Arrange(new Rect(rightEdge, bodyTop, Math.Max(0, finalSize.Width - rightEdge), bodyHeight));

        var bodyRect = new Rect(0, bodyTop, finalSize.Width, bodyHeight);
        _templateLayer.Arrange(bodyRect);
        _bodyFrozenEdgeOverlay.Arrange(bodyRect);
        _selectionOverlay.Arrange(bodyRect);
        _editorLayer.Arrange(bodyRect);
        _dragFeedbackHost.Arrange(bodyRect);
        _emptyState.Arrange(bodyRect);

        _headerClipper.IsVisible = headerHeight > 0;
        _headerClipper.Arrange(new Rect(0, 0, finalSize.Width, headerHeight));
        _headersPresenter.OnScrolled();

        if (_hasHoverAnchor)
        {
            _hoverAnchor.IsVisible = true;
            _hoverAnchor.Arrange(_hoverAnchorRect);
        }

        SyncVisibleRows();
        InvalidateBodyLayers();

        if (changed || moved)
        {
            _scrollInvalidated?.Invoke(this, EventArgs.Empty);
            if (moved)
                _grid.OnViewportScrolled(horizontal: true);
        }

        return finalSize;
    }

    public override void Render(DrawingContext context)
    {
        // Fill transparent so empty space to the right/bottom of columns remains hit-testable for wheel & outside clicks.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
    }

    #endregion

    #region Geometry & Anchors

    /// <summary>Returns the cell rectangle in body-local coordinates (relative to BodyTop).</summary>
    internal Rect GetCellBodyRect(int rowIndex, int columnIndex)
    {
        var layout = _grid.CurrentLayout;
        if (columnIndex < 0 || columnIndex >= layout.ColumnCount || rowIndex < 0)
            return default;

        var (left, width, _) = layout.GetColumnViewportRect(columnIndex, _offset.X);
        var rowHeight = _grid.RowHeight;
        return new Rect(left, rowIndex * rowHeight - _offset.Y, width, rowHeight);
    }

    /// <summary>Returns the cell rectangle in viewport coordinates (including HeaderHeight).</summary>
    internal Rect GetCellViewportRect(int rowIndex, int columnIndex)
    {
        var body = GetCellBodyRect(rowIndex, columnIndex);
        return body.Width <= 0 && body.Height <= 0
            ? default
            : new Rect(body.X, body.Y + BodyTop, body.Width, body.Height);
    }

    /// <summary>Positions the invisible anchor Border at a cell's viewport rectangle for Popups/Tooltips.</summary>
    internal Border PositionAnchorAtCell(int rowIndex, int columnIndex)
    {
        var rect = GetCellViewportRect(rowIndex, columnIndex);
        _hoverAnchorRect = rect;
        _hasHoverAnchor = true;
        _hoverAnchor.IsVisible = true;
        _hoverAnchor.Width = Math.Max(1d, rect.Width);
        _hoverAnchor.Height = Math.Max(1d, rect.Height);
        _hoverAnchor.Measure(rect.Size);
        _hoverAnchor.Arrange(rect);
        return _hoverAnchor;
    }

    internal void HideAnchor()
    {
        _hasHoverAnchor = false;
        _hoverAnchor.IsVisible = false;
    }

    internal DataGridBodyHit? HitTestBody(Point viewportPoint, bool clamp = false)
    {
        var layout = _grid.CurrentLayout;
        var itemCount = _grid.GetItemCount();
        var rowHeight = _grid.RowHeight;
        if (itemCount <= 0 || layout.ColumnCount == 0 || rowHeight <= 0)
            return null;

        var bodyTop = BodyTop;
        var bodyBottom = bodyTop + BodyHeight;
        if (!clamp && (viewportPoint.Y < bodyTop || viewportPoint.Y >= bodyBottom || viewportPoint.X < 0 || viewportPoint.X >= Bounds.Width))
            return null;

        var bodyY = Math.Clamp(viewportPoint.Y, bodyTop, Math.Max(bodyTop, bodyBottom - 0.01)) - bodyTop;
        var rowIndex = (int)Math.Floor((bodyY + _offset.Y) / rowHeight);
        if (!clamp && (rowIndex < 0 || rowIndex >= itemCount))
            return null;
        rowIndex = Math.Clamp(rowIndex, 0, itemCount - 1);

        if (!clamp && layout.IsOverDragHandle(viewportPoint.X, _offset.X))
            return new DataGridBodyHit(rowIndex, -1, IsDragHandle: true, IsValidationIndicator: false, 0, layout.DragHandleWidth);

        var colIndex = layout.ColumnAtViewportX(viewportPoint.X, _offset.X, clamp);
        if (colIndex < 0)
            return null;

        var (cellLeft, cellWidth, _) = layout.GetColumnViewportRect(colIndex, _offset.X);
        var localX = viewportPoint.X - cellLeft;

        var isValidationIndicator = false;
        if (!clamp && !_editorLayer.IsEditingCell(rowIndex, colIndex) && localX >= 0 && localX < DataGridCellsLayer.ValidationIndicatorColumnWidth)
        {
            if (_grid.GetRowItemAt(rowIndex) is { } item)
            {
                var path = DataGrid.GetColumnBindingPath(_grid.Columns[colIndex]);
                if (_grid.VisibleRowTracker.GetCellValidation(item, path).HasIssues)
                    isValidationIndicator = true;
            }
        }

        return new DataGridBodyHit(rowIndex, colIndex, IsDragHandle: false, isValidationIndicator, localX, cellWidth);
    }

    internal void EnsureRowVisible(int rowIndex)
    {
        var bodyH = BodyHeight;
        var rowHeight = _grid.RowHeight;
        if (bodyH <= 0 || rowHeight <= 0)
            return;

        var rowTop = rowIndex * rowHeight;
        var rowBottom = rowTop + rowHeight;
        var y = _offset.Y;
        if (rowTop < y)
            y = rowTop;
        else if (rowBottom > y + bodyH)
            y = rowBottom - bodyH;

        SetVerticalOffset(y);
    }

    internal void EnsureColumnVisible(int columnIndex)
    {
        var layout = _grid.CurrentLayout;
        if (columnIndex < 0 || columnIndex >= layout.ColumnCount)
            return;
        if (layout.Regions[columnIndex] != DataGridRegion.Scrollable)
            return;

        var bandLeft = layout.LeftFrozenCount > 0 ? layout.LeftFrozenWidth + layout.DragHandleWidth : 0d;
        var bandRight = layout.ViewportWidth - layout.RightFrozenWidth;
        if (bandRight <= bandLeft)
            return;

        var colContentLeft = layout.ContentLefts[columnIndex] + layout.DragHandleWidth;
        var colWidth = layout.Widths[columnIndex];
        var visibleLeft = colContentLeft - _offset.X;
        var nextX = _offset.X;

        if (visibleLeft < bandLeft || colWidth > bandRight - bandLeft)
            nextX = Math.Max(0d, colContentLeft - bandLeft);
        else if (visibleLeft + colWidth > bandRight)
            nextX = Math.Max(0d, colContentLeft + colWidth - bandRight);

        SetHorizontalOffset(nextX);
    }

    #endregion

    #region Input Routing

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopDragAutoScroll();
        base.OnDetachedFromVisualTree(e);
    }

    internal void UpdateDragAutoScroll(Point viewportPoint)
    {
        _lastDragPointerPoint = viewportPoint;
        if (!_grid.IsCellSelectionDragging && !_grid.IsRowDragging)
        {
            StopDragAutoScroll();
            return;
        }

        var (dx, dy) = ComputeAutoScrollDelta(viewportPoint, allowHorizontal: _grid.IsCellSelectionDragging);
        if (Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01)
        {
            StopDragAutoScroll();
            return;
        }

        if (_autoScrollTimer is null)
        {
            _autoScrollTimer = new DispatcherTimer { Interval = AutoScrollInterval };
            _autoScrollTimer.Tick += (_, _) => StepDragAutoScroll();
        }

        if (!_autoScrollTimer.IsEnabled)
            _autoScrollTimer.Start();
    }

    internal void StopDragAutoScroll()
    {
        _autoScrollTimer?.Stop();
    }

    internal bool StepDragAutoScroll(Point? overridePoint = null)
    {
        if (!_grid.IsCellSelectionDragging && !_grid.IsRowDragging)
        {
            StopDragAutoScroll();
            return false;
        }

        var point = overridePoint ?? _lastDragPointerPoint;
        var (dx, dy) = ComputeAutoScrollDelta(point, allowHorizontal: _grid.IsCellSelectionDragging);
        if (Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01)
        {
            StopDragAutoScroll();
            return false;
        }

        var prev = _offset;
        SetOffset(new Vector(_offset.X + dx, _offset.Y + dy));
        if (Math.Abs(_offset.X - prev.X) < 0.001 && Math.Abs(_offset.Y - prev.Y) < 0.001)
        {
            StopDragAutoScroll();
            return false;
        }

        if (_grid.IsCellSelectionDragging)
            _grid.UpdateCellSelectionDragAtPoint(point);
        else if (_grid.IsRowDragging)
            _grid.UpdateRowDragAtPoint(point);

        return true;
    }

    private (double Dx, double Dy) ComputeAutoScrollDelta(Point point, bool allowHorizontal)
    {
        static double Speed(double overflow) =>
            Math.Sign(overflow) * Math.Min(28d, Math.Max(4d, 0.35 * Math.Abs(overflow)));

        var bodyTop = BodyTop;
        var bodyBottom = bodyTop + BodyHeight;
        var dy = 0d;
        if (point.Y > bodyBottom - AutoScrollEdgeMargin)
        {
            var maxY = Math.Max(0d, _extent.Height - _viewportSize.Height);
            if (_offset.Y < maxY - 0.5)
                dy = Speed(point.Y - (bodyBottom - AutoScrollEdgeMargin));
        }
        else if (point.Y < bodyTop + AutoScrollEdgeMargin && _offset.Y > 0.5)
        {
            var overflow = point.Y < bodyTop ? point.Y - bodyTop : point.Y - (bodyTop + AutoScrollEdgeMargin);
            dy = Speed(overflow);
        }

        var dx = 0d;
        if (allowHorizontal)
        {
            var layout = _grid.CurrentLayout;
            var leftEdge = layout.LeftPinEdge;
            var rightEdge = layout.RightFrozenCount > 0 ? layout.GetRightPinEdge(_offset.X) : Bounds.Width;
            if (point.X > rightEdge - AutoScrollEdgeMargin)
            {
                var maxX = Math.Max(0d, _extent.Width - _viewportSize.Width);
                if (_offset.X < maxX - 0.5)
                    dx = Speed(point.X - (rightEdge - AutoScrollEdgeMargin));
            }
            else if (point.X < leftEdge + AutoScrollEdgeMargin && _offset.X > 0.5)
            {
                var overflow = point.X < leftEdge ? point.X - leftEdge : point.X - (leftEdge + AutoScrollEdgeMargin);
                dx = Speed(overflow);
            }
        }

        return (dx, dy);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var point = e.GetPosition(this);
        if (_grid.IsRowDragActive)
        {
            _grid.UpdateRowDragFromViewport(e);
            UpdateDragAutoScroll(point);
            return;
        }

        if (_grid.IsCellSelectionDragging)
        {
            _grid.UpdateCellSelectionDragFromViewport(e);
            UpdateDragAutoScroll(point);
            return;
        }

        if (e.Pointer.Type == PointerType.Touch)
            return;

        var hit = HitTestBody(point, clamp: false);
        var nextRow = hit?.RowIndex ?? -1;
        var nextCol = hit is { IsDragHandle: false } h ? h.ColumnIndex : -1;
        var nextHandleRow = hit is { IsDragHandle: true } ? hit.Value.RowIndex : -1;

        UpdateHover(nextRow, nextCol, nextHandleRow, e);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!_grid.IsRowDragActive)
            UpdateHover(-1, -1, -1, e);
    }

    private void UpdateHover(int nextRow, int nextCol, int nextHandleRow, PointerEventArgs e)
    {
        var prevRow = _hoverRow;
        var prevCol = _hoverColumn;
        var prevHandle = _hoverDragHandleRow;

        _hoverRow = nextRow;
        _hoverColumn = nextCol;
        _hoverDragHandleRow = nextHandleRow;

        if (nextHandleRow != prevHandle)
        {
            Cursor = nextHandleRow >= 0
                ? (s_sizeAllCursor ??= new Cursor(StandardCursorType.SizeAll))
                : null;
        }

        if (prevRow != nextRow || prevHandle != nextHandleRow)
            InvalidateCellLayers();

        _grid.OnViewportHoverChanged(prevRow, prevCol, nextRow, nextCol, e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled)
            return;

        if (FloatingBar.IsPopupSource(e.Source) || _grid.IsValidationCardSource(e.Source) || _editorLayer.ContainsSource(e.Source))
            return;

        if (IsHeaderSource(e.Source))
            return;

        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
            return;

        if (point.Position.Y < BodyTop || point.Position.Y >= BodyTop + BodyHeight)
            return;

        if (HitTestBody(point.Position, clamp: false) is not { } hit)
            return;

        if (hit.IsDragHandle)
        {
            if (_grid.TryBeginRowDragFromViewport(hit.RowIndex, e))
            {
                e.Pointer.Capture(this);
                e.Handled = true;
            }
            return;
        }

        _grid.HandleViewportPointerPressed(hit, e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        StopDragAutoScroll();
        if (_grid.IsRowDragActive)
        {
            _grid.CompleteRowDragFromViewport(e);
            if (ReferenceEquals(e.Pointer.Captured, this))
                e.Pointer.Capture(null);
            return;
        }

        if (_grid.IsCellSelectionDragging)
        {
            _grid.CompleteCellSelectionDragFromViewport(e);
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        StopDragAutoScroll();
        _grid.CancelRowDragFromViewport(e.Pointer);
        _grid.CancelCellSelectionDragFromViewport(e.Pointer);
    }

    private void OnBodyDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Handled || IsHeaderSource(e.Source) || _editorLayer.ContainsSource(e.Source) ||
            FloatingBar.IsPopupSource(e.Source) || _grid.IsValidationCardSource(e.Source))
            return;

        var point = e.GetPosition(this);
        if (HitTestBody(point, clamp: false) is not { IsDragHandle: false, IsValidationIndicator: false } hit)
            return;

        _grid.HandleViewportDoubleTapped(hit, e);
    }

    private void OnBodyContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || IsHeaderSource(e.Source) || _editorLayer.ContainsSource(e.Source))
            return;

        int rowIndex;
        if (e.TryGetPosition(this, out var pos))
        {
            if (pos.Y < BodyTop || pos.Y >= BodyTop + BodyHeight)
                return;
            var hit = HitTestBody(pos, clamp: false);
            if (hit is null)
                return;
            rowIndex = hit.Value.RowIndex;
        }
        else
        {
            rowIndex = _grid.SelectedIndex;
        }

        _grid.HandleRowContextRequested(rowIndex, e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled)
            _grid.HandleGridKeyDown(e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (!e.Handled)
            _grid.HandleGridTextInput(e);
    }

    private bool IsHeaderSource(object? source)
    {
        for (var v = source as Visual; v is not null && !ReferenceEquals(v, this); v = v.GetVisualParent())
        {
            if (ReferenceEquals(v, _headerClipper))
                return true;
        }
        return false;
    }

    #endregion
}
