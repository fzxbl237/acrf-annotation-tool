using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using PatChes.Controls.DataGrid.Searching;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Arc-style self-drawn body layer for one horizontal region (LeftPinned, Scrollable, or RightPinned).
/// Rows and cells are drawn directly via <see cref="DrawingContext"/> with cached <see cref="Avalonia.Media.TextFormatting.TextLayout"/>
/// instances instead of realizing per-row and per-cell Visual controls.
/// </summary>
internal sealed class DataGridCellsLayer : Control
{
    internal const double ValidationIndicatorColumnWidth = 24d;
    internal const double ValidationAccentBarWidth = 2d;
    private const double ValidationIconSize = 13d;
    private const double ValidationIconViewBox = 1024d;
    private const double TrailingIconSlotWidth = 22d;
    private const double CheckboxSize = 16d;

    // AntDesign Filled circular semantic icon geometries (1024x1024 viewBox)
    internal static readonly Geometry ErrorIconGeometry = Geometry.Parse(
        "M512 64C264.6 64 64 264.6 64 512s200.6 448 448 448 448-200.6 448-448S759.4 64 512 64zm165.4 618.2l-66-.3L512 563.4l-99.3 118.4-66.1.3c-4.4 0-8-3.5-8-8 0-1.9.7-3.7 1.9-5.2l130.1-155L340.5 359a8.32 8.32 0 0 1-1.9-5.2c0-4.4 3.6-8 8-8l66.1.3L512 464.6l99.3-118.4 66-.3c4.4 0 8 3.5 8 8 0 1.9-.7 3.7-1.9 5.2L553.5 514l130 155c1.2 1.5 1.9 3.3 1.9 5.2 0 4.4-3.6 8-8 8z");
    internal static readonly Geometry WarningIconGeometry = Geometry.Parse(
        "M512 64C264.6 64 64 264.6 64 512s200.6 448 448 448 448-200.6 448-448S759.4 64 512 64zm-32 232c0-4.4 3.6-8 8-8h48c4.4 0 8 3.6 8 8v272c0 4.4-3.6 8-8 8h-48c-4.4 0-8-3.6-8-8V296zm32 440a48.01 48.01 0 0 1 0-96 48.01 48.01 0 0 1 0 96z");
    internal static readonly Geometry InfoIconGeometry = Geometry.Parse(
        "M512 64C264.6 64 64 264.6 64 512s200.6 448 448 448 448-200.6 448-448S759.4 64 512 64zm32 664c0 4.4-3.6 8-8 8h-48c-4.4 0-8-3.6-8-8V456c0-4.4 3.6-8 8-8h48c4.4 0 8 3.6 8 8v272zm-32-344a48.01 48.01 0 0 1 0-96 48.01 48.01 0 0 1 0 96z");

    private static readonly Point[] CheckmarkPoints = [new(3.5, 8.2), new(6.5, 11.2), new(12.5, 5.0)];
    private static readonly IBrush SearchRunMatchBrush = new ImmutableSolidColorBrush(Color.FromArgb(102, 0xFF, 0xC1, 0x07));
    private static readonly IBrush SearchRunCurrentBrush = new ImmutableSolidColorBrush(Color.FromArgb(128, 0xFF, 0x98, 0x00));
    private static readonly IPen CheckGlyphPen = new ImmutablePen(Brushes.White, 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    private readonly DataGrid _grid;
    private readonly DataGridViewport _viewport;
    private readonly byte _region;
    private readonly DataGridTextCache _textCache = new();

    private IPen? _gridLinePen;
    private Color _cachedDividerColor;
    private double _cachedHairline;
    private IPen? _checkboxBorderPen;
    private Color _cachedCheckboxBorderColor;
    private IBrush? _skeletonBrush;
    private Color _cachedSkeletonColor;
    private readonly Dictionary<Color, IPen> _tagBorderPens = new(8);
    private readonly List<VisibleColumnSlot> _visibleColumnSlots = new(16);

    private FontFamily? _cachedFontFamily;
    private Typeface _regularTypeface;
    private Typeface _mediumTypeface;
    private Typeface _semiBoldTypeface;
    private Typeface _boldTypeface;
    private Dictionary<FontWeight, Typeface>? _extraTypefaces;

    private readonly struct VisibleColumnSlot
    {
        public readonly int ColumnIndex;
        public readonly DataGridColumn Column;
        public readonly string? BindingPath;
        public readonly double X;
        public readonly double Width;

        public VisibleColumnSlot(int columnIndex, DataGridColumn column, string? bindingPath, double x, double width)
        {
            ColumnIndex = columnIndex;
            Column = column;
            BindingPath = bindingPath;
            X = x;
            Width = width;
        }
    }

    private readonly record struct CellTextState(DataGrid Grid, DataGridColumn Column, object Item);

    private static readonly Func<CellTextState, string> ReadCellText =
        static state => state.Grid.GetCellDisplayText(state.Column, state.Item);

    public DataGridCellsLayer(DataGrid grid, DataGridViewport viewport, byte region)
    {
        _grid = grid;
        _viewport = viewport;
        _region = region;
        ClipToBounds = true;
        IsHitTestVisible = false;
    }

    internal int CachedTextCount => _textCache.Count;

    internal double RenderedGridLineThickness => _cachedHairline > 0 ? _cachedHairline : _grid.GridLineThickness;

    internal int LastRenderedVerticalLineCount { get; private set; }
    internal int LastRenderedHorizontalLineCount { get; private set; }
    internal int LastPushClipCount { get; private set; }
    internal int LastSkeletonRowCount { get; private set; }

    public void ClearText() => _textCache.Clear();

    public string? TryGetCachedText(object item, int columnIndex) =>
        _textCache.TryGetCachedText(item, columnIndex);

    public bool? TryGetCachedTabularNumbers(object item, int columnIndex) =>
        _textCache.TryGetCachedTabularNumbers(item, columnIndex);

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _textCache.Clear();
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0)
            return;

        var layout = _grid.CurrentLayout;
        var isDataSource = _grid.IsDataSourceMode;
        var isInitialLoading = _grid.IsLoadingInitialData;
        var items = isDataSource ? null : _grid.GetItemsListInternal();
        var itemCount = isDataSource ? _grid.GetItemCount() : items!.Count;
        if ((!isInitialLoading && itemCount == 0) || layout.ColumnCount == 0)
        {
            _textCache.BeginFrame();
            LastRenderedVerticalLineCount = 0;
            LastRenderedHorizontalLineCount = 0;
            LastPushClipCount = 0;
            LastSkeletonRowCount = 0;
            return;
        }

        var rowHeight = _grid.RowHeight;
        if (rowHeight <= 0)
            return;

        var hairline = _grid.GridLineThickness;
        EnsurePens(hairline);

        var hOff = _viewport.Offset.X;
        var vOff = _viewport.Offset.Y;
        var layerOriginX = _region switch
        {
            DataGridRegion.LeftPinned => 0d,
            DataGridRegion.RightPinned => layout.GetRightPinEdge(hOff),
            _ => layout.LeftPinEdge,
        };

        var columns = GetColumnsForRegion(layout, hOff, size.Width);
        var hasDragHandle = layout.DragHandleWidth > 0 &&
            ((_region == DataGridRegion.LeftPinned && layout.LeftFrozenCount > 0) ||
             (_region == DataGridRegion.Scrollable && layout.LeftFrozenCount == 0));

        var dragWidth = layout.DragHandleWidth;
        var handleLeft = hasDragHandle ? layout.GetDragHandleLeft(hOff) - layerOriginX : 0d;
        var hasVisibleDragHandle = hasDragHandle && handleLeft + dragWidth > 0 && handleLeft < size.Width;

        _visibleColumnSlots.Clear();
        var rowBandLeft = double.PositiveInfinity;
        var rowBandRight = double.NegativeInfinity;
        for (var i = 0; i < columns.Length; i++)
        {
            var colIndex = columns[i];
            var (vpLeft, width, _) = layout.GetColumnViewportRect(colIndex, hOff);
            if (width <= 0)
                continue;

            var x = vpLeft - layerOriginX;
            if (x + width <= 0 || x >= size.Width)
                continue;

            var column = _grid.Columns[colIndex];
            _visibleColumnSlots.Add(new VisibleColumnSlot(colIndex, column, DataGrid.GetColumnBindingPath(column), x, width));
            if (x < rowBandLeft)
                rowBandLeft = x;
            if (x + width > rowBandRight)
                rowBandRight = x + width;
        }

        if (_visibleColumnSlots.Count > 0)
        {
            rowBandLeft = Math.Max(0d, rowBandLeft);
            rowBandRight = Math.Min(size.Width, rowBandRight);
        }
        else
        {
            rowBandLeft = 0d;
            rowBandRight = 0d;
        }

        if (_visibleColumnSlots.Count == 0 && !hasVisibleDragHandle)
        {
            _textCache.BeginFrame();
            LastRenderedVerticalLineCount = 0;
            LastRenderedHorizontalLineCount = 0;
            LastPushClipCount = 0;
            LastSkeletonRowCount = 0;
            return;
        }

        var showVertical = _grid.GridLinesVisibility is DataGridGridLinesVisibility.Vertical or DataGridGridLinesVisibility.Both;
        var showHorizontal = _grid.GridLinesVisibility is DataGridGridLinesVisibility.Horizontal or DataGridGridLinesVisibility.Both;
        var isFrozenRegion = _region != DataGridRegion.Scrollable;

        if (isInitialLoading)
        {
            _textCache.BeginFrame();
            var skeletonRows = Math.Min(8, Math.Max(1, (int)Math.Ceiling(size.Height / rowHeight)));
            var vLines = 0;
            var hLines = 0;
            try
            {
                for (var r = 0; r < skeletonRows; r++)
                {
                    var y = r * rowHeight;
                    if (y > size.Height)
                        break;
                    RenderSkeletonRow(
                        context,
                        r,
                        y,
                        rowHeight,
                        rowBandLeft,
                        rowBandRight,
                        isFrozenRegion,
                        showHorizontal,
                        hairline,
                        ref hLines);
                }

                if (showVertical && _visibleColumnSlots.Count > 0)
                {
                    var bottomY = Math.Min(size.Height, skeletonRows * rowHeight);
                    for (var i = 0; i < _visibleColumnSlots.Count; i++)
                    {
                        var slot = _visibleColumnSlots[i];
                        var lineX = slot.X + slot.Width - hairline * 0.5;
                        context.DrawLine(_gridLinePen!, new Point(lineX, 0d), new Point(lineX, bottomY));
                        vLines++;
                    }
                }
            }
            finally
            {
                LastRenderedVerticalLineCount = vLines;
                LastRenderedHorizontalLineCount = hLines;
                LastPushClipCount = 0;
                LastSkeletonRowCount = skeletonRows;
                _visibleColumnSlots.Clear();
            }
            return;
        }

        var (firstRow, lastRow) = _viewport.LineWindow();
        if (firstRow > lastRow)
        {
            _textCache.BeginFrame();
            _visibleColumnSlots.Clear();
            LastRenderedVerticalLineCount = 0;
            LastRenderedHorizontalLineCount = 0;
            LastPushClipCount = 0;
            LastSkeletonRowCount = 0;
            return;
        }

        _textCache.BeginFrame();
        var verticalLineCount = 0;
        var horizontalLineCount = 0;
        var pushClipCount = 0;
        var skeletonRowCount = 0;
        try
        {
            var isDragging = _grid.IsRowDragging;
            var draggedRowIndex = _grid.DraggedRowIndex;
            var searchHighlightMode = _grid.EffectiveSearchHighlightMode;
            var checkSearchCell = searchHighlightMode is SearchHighlightMode.Cell or SearchHighlightMode.TextAndCell;
            var checkSearchText = searchHighlightMode == SearchHighlightMode.TextAndCell;
            var hasSearchResults = _grid.HasActiveSearchResults;
            var isCellUnitSelection = _grid.SelectionUnit == DataGridSelectionUnit.Cell;
            var perRowVerticalLines = isDragging && showVertical;

            var anyRenderedRow = false;
            var firstRenderedTop = 0d;
            var lastRenderedBottom = 0d;

            for (var rowIndex = firstRow; rowIndex <= lastRow; rowIndex++)
            {
                if (rowIndex >= itemCount)
                    break;
                if (isDragging && rowIndex == draggedRowIndex)
                    continue;

                var item = isDataSource ? _grid.GetDataSourceItemAt(rowIndex) : items![rowIndex];
                var y = rowIndex * rowHeight - vOff + _grid.GetRowDragVisualOffset(rowIndex);
                if (y + rowHeight < 0 || y > size.Height)
                    continue;

                if (item is null)
                {
                    if (!isDataSource)
                        continue;

                    if (!anyRenderedRow)
                    {
                        firstRenderedTop = y;
                        anyRenderedRow = true;
                    }
                    lastRenderedBottom = y + rowHeight;

                    RenderSkeletonRow(
                        context,
                        rowIndex,
                        y,
                        rowHeight,
                        rowBandLeft,
                        rowBandRight,
                        isFrozenRegion,
                        showHorizontal,
                        hairline,
                        ref horizontalLineCount);
                    skeletonRowCount++;
                    continue;
                }

                if (!anyRenderedRow)
                {
                    firstRenderedTop = y;
                    anyRenderedRow = true;
                }
                lastRenderedBottom = y + rowHeight;

                RenderRow(
                    context,
                    rowIndex,
                    item,
                    isDataSource ? _grid.GetDataSourceItemVersion(rowIndex, item) : _grid.VisibleRowTracker.GetItemVersion(item),
                    y,
                    rowHeight,
                    rowBandLeft,
                    rowBandRight,
                    hasVisibleDragHandle,
                    handleLeft,
                    dragWidth,
                    isFrozenRegion,
                    isDragPreview: false,
                    perRowVerticalLines,
                    showVertical,
                    showHorizontal,
                    hairline,
                    isCellUnitSelection,
                    hasSearchResults,
                    checkSearchCell,
                    checkSearchText,
                    ref verticalLineCount,
                    ref horizontalLineCount,
                    ref pushClipCount);
            }

            // Batch vertical gridlines: one continuous hairline per visible column across all rendered rows
            // instead of R * C per-cell DrawLine calls.
            if (!isDragging && showVertical && anyRenderedRow && _visibleColumnSlots.Count > 0)
            {
                var topY = Math.Max(0d, firstRenderedTop);
                var bottomY = Math.Min(size.Height, lastRenderedBottom);
                if (bottomY > topY)
                {
                    for (var i = 0; i < _visibleColumnSlots.Count; i++)
                    {
                        var slot = _visibleColumnSlots[i];
                        var lineX = slot.X + slot.Width - hairline * 0.5;
                        context.DrawLine(_gridLinePen!, new Point(lineX, topY), new Point(lineX, bottomY));
                        verticalLineCount++;
                    }
                }
            }

            if (isDragging && draggedRowIndex >= 0 && draggedRowIndex < itemCount &&
                (isDataSource ? _grid.GetDataSourceItemAt(draggedRowIndex) : items![draggedRowIndex]) is { } draggedItem)
            {
                var previewY = _grid.GetDragPreviewVisualY(vOff);
                if (previewY + rowHeight >= 0 && previewY <= size.Height)
                {
                    using (context.PushOpacity(0.98))
                    {
                        RenderRow(
                            context,
                            draggedRowIndex,
                            draggedItem,
                            isDataSource ? _grid.GetDataSourceItemVersion(draggedRowIndex, draggedItem) : _grid.VisibleRowTracker.GetItemVersion(draggedItem),
                            previewY,
                            rowHeight,
                            rowBandLeft,
                            rowBandRight,
                            hasVisibleDragHandle,
                            handleLeft,
                            dragWidth,
                            isFrozenRegion,
                            isDragPreview: true,
                            perRowVerticalLines: showVertical,
                            showVertical,
                            showHorizontal,
                            hairline,
                            isCellUnitSelection,
                            hasSearchResults,
                            checkSearchCell,
                            checkSearchText,
                            ref verticalLineCount,
                            ref horizontalLineCount,
                            ref pushClipCount);
                    }
                }
            }
        }
        finally
        {
            LastRenderedVerticalLineCount = verticalLineCount;
            LastRenderedHorizontalLineCount = horizontalLineCount;
            LastPushClipCount = pushClipCount;
            LastSkeletonRowCount = skeletonRowCount;
            _visibleColumnSlots.Clear();
            _grid.ValueAccessor.ReleaseAll();
        }
    }

    private ReadOnlySpan<int> GetColumnsForRegion(DataGridLayout layout, double hOff, double layerWidth)
    {
        if (_region == DataGridRegion.LeftPinned)
            return layout.LeftVisibleColumns;

        if (_region == DataGridRegion.RightPinned)
            return layout.RightVisibleColumns;

        var (first, last) = layout.GetVisibleScrollColumnRange(hOff, _viewport.Bounds.Width, margin: 0d);
        if (first > last)
            return ReadOnlySpan<int>.Empty;

        return layout.ScrollVisibleColumns.AsSpan(first, last - first + 1);
    }

    private void RenderSkeletonRow(
        DrawingContext context,
        int rowIndex,
        double y,
        double rowHeight,
        double rowBandLeft,
        double rowBandRight,
        bool isFrozenRegion,
        bool showHorizontal,
        double hairline,
        ref int horizontalLineCount)
    {
        if (isFrozenRegion && rowBandRight > rowBandLeft)
        {
            var frozenBg = _grid.RowBackground ?? DataGridBrushes.Surface;
            context.FillRectangle(frozenBg, new Rect(rowBandLeft, y, rowBandRight - rowBandLeft, rowHeight));
        }

        const double barHeight = 10d;
        var barY = Math.Round(y + (rowHeight - barHeight) * 0.5);
        for (var i = 0; i < _visibleColumnSlots.Count; i++)
        {
            var slot = _visibleColumnSlots[i];
            var usable = slot.Width - 16d;
            if (usable < 8d)
                continue;

            var share = 0.4 + ((7 * rowIndex + (int)slot.Width) % 45) / 100.0;
            var barWidth = Math.Max(8d, Math.Min(usable, usable * share));
            context.DrawRectangle(
                _skeletonBrush!,
                null,
                new Rect(slot.X + 8d, barY, barWidth, barHeight),
                5d,
                5d);
        }

        if (showHorizontal && rowBandRight > rowBandLeft)
        {
            var lineY = Math.Max(y, y + rowHeight - hairline * 0.5);
            context.DrawLine(_gridLinePen!, new Point(rowBandLeft, lineY), new Point(rowBandRight, lineY));
            horizontalLineCount++;
        }
    }

    private void RenderRow(
        DrawingContext context,
        int rowIndex,
        object item,
        int itemVersion,
        double y,
        double rowHeight,
        double rowBandLeft,
        double rowBandRight,
        bool hasVisibleDragHandle,
        double handleLeft,
        double dragWidth,
        bool isFrozenRegion,
        bool isDragPreview,
        bool perRowVerticalLines,
        bool showVertical,
        bool showHorizontal,
        double hairline,
        bool isCellUnitSelection,
        bool hasSearchResults,
        bool checkSearchCell,
        bool checkSearchText,
        ref int verticalLineCount,
        ref int horizontalLineCount,
        ref int pushClipCount)
    {
        var isRowSelected = _grid.IsItemSelected(item);
        var isRowHovered = !isDragPreview && _viewport.HoverRow == rowIndex;

        if (hasVisibleDragHandle)
        {
            var handleRect = new Rect(handleLeft, y, dragWidth, rowHeight);
            if (isRowSelected || isRowHovered || isFrozenRegion || isDragPreview)
            {
                context.FillRectangle(
                    _grid.GetRowSurfaceBrush(isRowSelected, isRowHovered || isDragPreview),
                    handleRect);
            }

            var isHandleHovered = !isDragPreview && _viewport.HoverDragHandleRow == rowIndex;
            if (isHandleHovered)
            {
                var pill = new Rect(handleLeft + 6, y + Math.Max(4, (rowHeight - 24) / 2), 24, 24);
                context.DrawRectangle(DataGridBrushes.Subtle, null, pill, 4, 4);
            }

            var dotBrush = isDragPreview ? DataGridBrushes.Link : DataGridBrushes.MutedText;
            var centerX = handleLeft + 18d;
            var centerY = y + rowHeight * 0.5;
            for (var dr = -1; dr <= 1; dr++)
            {
                for (var dc = -1; dc <= 0; dc++)
                    context.DrawEllipse(dotBrush, null, new Point(centerX + dc * 5, centerY + dr * 5), 1.1, 1.1);
            }
        }

        var slotCount = _visibleColumnSlots.Count;
        if (slotCount == 0)
        {
            if (showHorizontal && hasVisibleDragHandle)
            {
                var lineY = Math.Max(y, y + rowHeight - hairline * 0.5);
                context.DrawLine(_gridLinePen!, new Point(handleLeft, lineY), new Point(handleLeft + dragWidth, lineY));
                horizontalLineCount++;
            }
            return;
        }

        // 1. Row-wide base background fill (one FillRectangle per row instead of per cell)
        var rowBaseBrush = ResolveRowBaseBackground(isRowSelected, isRowHovered || isDragPreview, isFrozenRegion);
        if (rowBaseBrush is not null && rowBandRight > rowBandLeft)
            context.FillRectangle(rowBaseBrush, new Rect(rowBandLeft, y, rowBandRight - rowBandLeft, rowHeight));

        var contentHeight = Math.Max(0d, rowHeight - (showHorizontal ? hairline : 0d));

        for (var i = 0; i < slotCount; i++)
        {
            var slot = _visibleColumnSlots[i];
            var colIndex = slot.ColumnIndex;
            var column = slot.Column;
            var x = slot.X;
            var width = slot.Width;

            var isEditing = !isDragPreview && _grid.IsEditingCell(rowIndex, colIndex);
            var isCellSelected = !isDragPreview && isCellUnitSelection && _grid.IsCellSelected(rowIndex, colIndex);

            var validation = _grid.VisibleRowTracker.GetCellValidation(item, slot.BindingPath);
            var severity = validation.MaxSeverity;

            IReadOnlyList<SearchMatch>? searchMatches = null;
            var isCurrentSearchMatch = false;
            if (hasSearchResults && (checkSearchCell || checkSearchText))
                searchMatches = _grid.GetCellSearchMatches(item, colIndex, out isCurrentSearchMatch);

            // 2. Per-cell background override (only when this cell differs from row base background)
            var overrideBg = ResolveCellOverrideBackground(
                isEditing,
                isCellSelected,
                isRowSelected,
                isRowHovered || isDragPreview,
                severity,
                checkSearchCell && searchMatches is { Count: > 0 },
                isCurrentSearchMatch);

            if (overrideBg is not null &&
                !ReferenceEquals(overrideBg, Brushes.Transparent) &&
                !ReferenceEquals(overrideBg, rowBaseBrush))
            {
                context.FillRectangle(overrideBg, new Rect(x, y, width, rowHeight));
            }

            if (perRowVerticalLines)
            {
                var lineX = x + width - hairline * 0.5;
                context.DrawLine(_gridLinePen!, new Point(lineX, y), new Point(lineX, y + rowHeight));
                verticalLineCount++;
            }

            if (isEditing)
                continue;

            var contentLeft = x;
            var contentRight = x + width - (showVertical ? hairline : 0d);

            // 3. Validation left accent bar + semantic icon
            if (validation.HasIssues && contentRight - contentLeft >= ValidationAccentBarWidth)
            {
                var (accentBrush, iconGeometry) = ResolveSeverityIcon(severity);
                context.FillRectangle(accentBrush, new Rect(contentLeft, y, ValidationAccentBarWidth, contentHeight));

                if (contentRight - contentLeft >= ValidationIndicatorColumnWidth)
                {
                    var iconBox = new Rect(
                        contentLeft + ValidationAccentBarWidth + 2,
                        y,
                        ValidationIndicatorColumnWidth - ValidationAccentBarWidth - 2,
                        contentHeight);
                    DrawSemanticIcon(context, iconGeometry, iconBox, accentBrush);
                }

                contentLeft += ValidationIndicatorColumnWidth;
            }

            // 4. Hosted template columns leave content drawing to DataGridTemplateLayer
            if (column.UsesHostedDisplay)
                continue;

            var contentWidth = contentRight - contentLeft;
            if (contentWidth <= 1d || contentHeight <= 1d)
                continue;

            var contentBounds = new Rect(contentLeft, y, contentWidth, contentHeight);

            // 5. Self-drawn cell content (clip pushed only when content can actually overflow bounds)
            if (column is DataGridCheckBoxColumn checkBoxColumn)
            {
                if (checkBoxColumn.ShowCheckBox)
                {
                    var isChecked = checkBoxColumn.Binding is not null || checkBoxColumn.ValueGetter is not null
                        ? _grid.ValueAccessor.ReadValue(checkBoxColumn, item) is true
                        : isRowSelected;

                    if (contentWidth < CheckboxSize + 1d || contentHeight < CheckboxSize + 1d)
                    {
                        pushClipCount++;
                        using (context.PushClip(contentBounds))
                            RenderCheckBox(context, contentBounds, isChecked);
                    }
                    else
                    {
                        RenderCheckBox(context, contentBounds, isChecked);
                    }
                }
            }
            else if (column is DataGridTagColumn tagColumn)
            {
                RenderTag(context, tagColumn, colIndex, item, itemVersion, contentBounds, ref pushClipCount);
            }
            else
            {
                RenderTextAndIcon(
                    context,
                    column,
                    colIndex,
                    item,
                    itemVersion,
                    contentBounds,
                    checkSearchText ? searchMatches : null,
                    isCurrentSearchMatch,
                    ref pushClipCount);
            }
        }

        // 6. Single batched horizontal gridline across the entire visible row band (drawn after fills, below contentHeight)
        if (showHorizontal)
        {
            var lineY = Math.Max(y, y + rowHeight - hairline * 0.5);
            var lineLeft = hasVisibleDragHandle ? Math.Min(Math.Max(0d, handleLeft), rowBandLeft) : rowBandLeft;
            var lineRight = hasVisibleDragHandle ? Math.Max(Math.Min(Bounds.Width, handleLeft + dragWidth), rowBandRight) : rowBandRight;
            if (lineRight > lineLeft)
            {
                context.DrawLine(_gridLinePen!, new Point(lineLeft, lineY), new Point(lineRight, lineY));
                horizontalLineCount++;
            }
        }
    }

    private IBrush? ResolveRowBaseBackground(bool isRowSelected, bool isRowHovered, bool isFrozen)
    {
        if (isRowSelected)
            return _grid.GetRowSurfaceBrush(true, false);

        if (isRowHovered)
        {
            var hover = _grid.RowHoverBackground;
            return hover is not null && !ReferenceEquals(hover, Brushes.Transparent) ? hover : null;
        }

        if (isFrozen)
            return _grid.RowBackground ?? DataGridBrushes.Surface;

        return null;
    }

    private IBrush? ResolveCellOverrideBackground(
        bool isEditing,
        bool isCellSelected,
        bool isRowSelected,
        bool isRowHovered,
        DataGridValidationSeverity severity,
        bool hasSearchCellHighlight,
        bool isCurrentSearch)
    {
        if (hasSearchCellHighlight && !isEditing)
            return isCurrentSearch ? DataGridBrushes.CurrentSearchFill : DataGridBrushes.SearchFill;

        if (isEditing)
            return _grid.GetRowSurfaceBrush(isRowSelected, isRowHovered);

        if (severity is DataGridValidationSeverity.InValid or DataGridValidationSeverity.Error)
            return DataGridBrushes.ErrorFill;
        if (severity == DataGridValidationSeverity.Warning)
            return DataGridBrushes.WarningFill;
        if (severity == DataGridValidationSeverity.Info)
            return DataGridBrushes.InfoFill;

        if (isCellSelected)
            return _grid.GetRowSurfaceBrush(isRowSelected, isRowHovered);

        return null;
    }

    private void RenderCheckBox(DrawingContext context, Rect bounds, bool isChecked)
    {
        var box = new Rect(
            Math.Round(bounds.X + (bounds.Width - CheckboxSize) * 0.5),
            Math.Round(bounds.Y + (bounds.Height - CheckboxSize) * 0.5),
            CheckboxSize,
            CheckboxSize);

        if (!isChecked)
        {
            context.DrawRectangle(DataGridBrushes.Surface, _checkboxBorderPen, box.Deflate(0.5), 4, 4);
            return;
        }

        context.DrawRectangle(DataGridBrushes.Link, null, box, 4, 4);
        var origin = box.TopLeft;
        context.DrawLine(CheckGlyphPen, CheckmarkPoints[0] + origin, CheckmarkPoints[1] + origin);
        context.DrawLine(CheckGlyphPen, CheckmarkPoints[1] + origin, CheckmarkPoints[2] + origin);
    }

    private void RenderTag(
        DrawingContext context,
        DataGridTagColumn column,
        int colIndex,
        object item,
        int itemVersion,
        Rect bounds,
        ref int pushClipCount)
    {
        var rawValue = _grid.ValueAccessor.ReadValue(column, item);
        var text = rawValue?.ToString();
        if (string.IsNullOrEmpty(text))
            return;

        var colorKey = column.ResolveTagColorKey(rawValue);
        var (fill, border, foreground) = ResolveTagBrushes(colorKey);
        var typeface = GetCachedTypeface(FontWeight.Normal);
        var maxTextWidth = Math.Max(1d, bounds.Width - 24d);
        var layout = _textCache.Get(
            item,
            colIndex,
            slot: 1,
            itemVersion,
            colorKey?.GetHashCode(StringComparison.OrdinalIgnoreCase) ?? 0,
            text,
            static s => s,
            typeface,
            12d,
            foreground,
            maxTextWidth,
            TextTrimming.CharacterEllipsis);
        if (layout is null)
            return;

        const double hPad = 7d;
        const double pillHeight = 20d;
        var pillWidth = Math.Min(bounds.Width - 8d, Math.Ceiling(layout.WidthIncludingTrailingWhitespace) + hPad * 2d);
        var pillRect = new Rect(
            Math.Round(bounds.X + 4d),
            Math.Round(bounds.Y + (bounds.Height - pillHeight) * 0.5),
            Math.Max(16d, pillWidth),
            pillHeight);

        var borderPen = GetTagBorderPen(border);
        var textOrigin = new Point(
            pillRect.X + hPad,
            Math.Round(pillRect.Y + (pillRect.Height - layout.Height) * 0.5));

        var needsClip = bounds.Width < 24d ||
            bounds.Height < pillHeight + 1d ||
            layout.WidthIncludingTrailingWhitespace > maxTextWidth + 0.5;

        if (needsClip)
        {
            pushClipCount++;
            using (context.PushClip(bounds))
            {
                context.DrawRectangle(fill, borderPen, pillRect.Deflate(0.5), 4, 4);
                layout.Draw(context, textOrigin);
            }
        }
        else
        {
            context.DrawRectangle(fill, borderPen, pillRect.Deflate(0.5), 4, 4);
            layout.Draw(context, textOrigin);
        }
    }

    private void RenderTextAndIcon(
        DrawingContext context,
        DataGridColumn column,
        int colIndex,
        object item,
        int itemVersion,
        Rect bounds,
        IReadOnlyList<SearchMatch>? searchMatches,
        bool isCurrentSearch,
        ref int pushClipCount)
    {
        var iconKind = column.GetCellTrailingIcon(item);
        var leftMargin = column.GetCellLeftPadding();
        var rightReserve = iconKind != DataGridCellIconKind.None ? TrailingIconSlotWidth : 4d;
        var maxTextWidth = bounds.Width - leftMargin - rightReserve;

        if (maxTextWidth > 1d)
        {
            var fontWeight = column.GetCellFontWeight();
            var fontSize = column.GetCellFontSize();
            var foreground = column.GetCellForeground();
            var trimming = column.GetCellTextTrimming();
            var tabular = column.EffectiveTabularNumbers;
            var typeface = GetCachedTypeface(fontWeight);
            var styleHash = HashCode.Combine(fontWeight, fontSize, trimming, tabular);

            var layout = _textCache.Get(
                item,
                colIndex,
                slot: 0,
                itemVersion,
                styleHash,
                new CellTextState(_grid, column, item),
                ReadCellText,
                typeface,
                fontSize,
                foreground,
                maxTextWidth,
                trimming,
                tabular);

            if (layout is not null)
            {
                var origin = new Point(
                    bounds.X + leftMargin,
                    Math.Round(bounds.Y + (bounds.Height - layout.Height) * 0.5));

                var needsClip = layout.WidthIncludingTrailingWhitespace > maxTextWidth + 0.5 ||
                    layout.Height > bounds.Height + 0.5 ||
                    trimming == TextTrimming.None;

                if (needsClip)
                {
                    pushClipCount++;
                    using (context.PushClip(bounds))
                        DrawTextAndMatches(context, layout, origin, bounds, maxTextWidth, searchMatches, isCurrentSearch);
                }
                else
                {
                    DrawTextAndMatches(context, layout, origin, bounds, maxTextWidth, searchMatches, isCurrentSearch);
                }
            }
        }

        if (iconKind != DataGridCellIconKind.None && bounds.Width >= 16d)
        {
            var iconRect = new Rect(
                bounds.Right - TrailingIconSlotWidth,
                bounds.Y,
                18d,
                bounds.Height);
            if (bounds.Width < TrailingIconSlotWidth + 2d)
            {
                pushClipCount++;
                using (context.PushClip(bounds))
                    DataGridCellIcon.DrawGlyph(context, iconKind, iconRect, DataGridBrushes.MutedText);
            }
            else
            {
                DataGridCellIcon.DrawGlyph(context, iconKind, iconRect, DataGridBrushes.MutedText);
            }
        }
    }

    private static void DrawTextAndMatches(
        DrawingContext context,
        Avalonia.Media.TextFormatting.TextLayout layout,
        Point origin,
        Rect bounds,
        double maxTextWidth,
        IReadOnlyList<SearchMatch>? searchMatches,
        bool isCurrentSearch)
    {
        if (searchMatches is { Count: > 0 })
        {
            var runBrush = isCurrentSearch ? SearchRunCurrentBrush : SearchRunMatchBrush;
            var maxRight = origin.X + maxTextWidth;
            for (var m = 0; m < searchMatches.Count; m++)
            {
                var match = searchMatches[m];
                if (match.Length <= 0)
                    continue;
                foreach (var hitRect in layout.HitTestTextRange(match.Start, match.Length))
                {
                    var rx = Math.Max(origin.X, origin.X + hitRect.X);
                    var rRight = Math.Min(maxRight, origin.X + hitRect.X + hitRect.Width);
                    if (rRight <= rx)
                        continue;
                    var ry = Math.Max(bounds.Y, origin.Y + hitRect.Y);
                    var rBottom = Math.Min(bounds.Bottom, origin.Y + hitRect.Y + hitRect.Height);
                    if (rBottom <= ry)
                        continue;
                    context.FillRectangle(runBrush, new Rect(rx, ry, rRight - rx, rBottom - ry));
                }
            }
        }

        layout.Draw(context, origin);
    }

    internal static (IBrush AccentBrush, Geometry IconGeometry) ResolveSeverityIcon(DataGridValidationSeverity severity) =>
        severity switch
        {
            DataGridValidationSeverity.InValid or DataGridValidationSeverity.Error =>
                (DataGridBrushes.ErrorAccent, ErrorIconGeometry),
            DataGridValidationSeverity.Warning =>
                (DataGridBrushes.WarningAccent, WarningIconGeometry),
            DataGridValidationSeverity.Info =>
                (DataGridBrushes.InfoAccent, InfoIconGeometry),
            _ => (Brushes.Transparent, ErrorIconGeometry),
        };

    private static (IBrush Fill, IBrush Border, IBrush Foreground) ResolveTagBrushes(string? colorKey)
    {
        if (string.IsNullOrWhiteSpace(colorKey))
            return (DataGridBrushes.Subtle, DataGridBrushes.Border, DataGridBrushes.Text);

        var span = colorKey.AsSpan().Trim();
        if (span.Equals("error", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("red", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("volcano", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("magenta", StringComparison.OrdinalIgnoreCase))
            return (DataGridBrushes.ErrorFill, DataGridBrushes.ErrorBorder, DataGridBrushes.ErrorText);

        if (span.Equals("warning", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("orange", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("gold", StringComparison.OrdinalIgnoreCase))
            return (DataGridBrushes.WarningFill, DataGridBrushes.WarningBorder, DataGridBrushes.WarningText);

        if (span.Equals("processing", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("blue", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("geekblue", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("cyan", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("info", StringComparison.OrdinalIgnoreCase))
            return (DataGridBrushes.InfoFill, DataGridBrushes.InfoBorder, DataGridBrushes.InfoText);

        if (span.Equals("success", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("green", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("lime", StringComparison.OrdinalIgnoreCase))
            return (DataGridBrushes.SuccessFill, DataGridBrushes.SuccessBorder, DataGridBrushes.SuccessText);

        return (DataGridBrushes.Subtle, DataGridBrushes.Border, DataGridBrushes.Text);
    }

    private Typeface GetCachedTypeface(FontWeight weight)
    {
        var family = _grid.FontFamily;
        if (!ReferenceEquals(family, _cachedFontFamily) && !Equals(family, _cachedFontFamily))
        {
            _cachedFontFamily = family;
            _regularTypeface = new Typeface(family, FontStyle.Normal, FontWeight.Normal);
            _mediumTypeface = new Typeface(family, FontStyle.Normal, FontWeight.Medium);
            _semiBoldTypeface = new Typeface(family, FontStyle.Normal, FontWeight.SemiBold);
            _boldTypeface = new Typeface(family, FontStyle.Normal, FontWeight.Bold);
            _extraTypefaces?.Clear();
        }

        return weight switch
        {
            FontWeight.Normal => _regularTypeface,
            FontWeight.Medium => _mediumTypeface,
            FontWeight.SemiBold => _semiBoldTypeface,
            FontWeight.Bold => _boldTypeface,
            _ => GetExtraTypeface(family, weight),
        };
    }

    private Typeface GetExtraTypeface(FontFamily family, FontWeight weight)
    {
        _extraTypefaces ??= new Dictionary<FontWeight, Typeface>();
        if (!_extraTypefaces.TryGetValue(weight, out var tf))
        {
            tf = new Typeface(family, FontStyle.Normal, weight);
            _extraTypefaces[weight] = tf;
        }
        return tf;
    }

    private IPen GetTagBorderPen(IBrush border)
    {
        if (border is ISolidColorBrush solid)
        {
            var color = solid.Color;
            if (_tagBorderPens.TryGetValue(color, out var pen))
                return pen;
            if (_tagBorderPens.Count >= 24)
                _tagBorderPens.Clear();
            pen = new ImmutablePen(new ImmutableSolidColorBrush(color), 1d);
            _tagBorderPens[color] = pen;
            return pen;
        }

        if (border is IImmutableBrush immutable)
            return new ImmutablePen(immutable, 1d);

        return new Pen(border, 1d);
    }

    private static void DrawSemanticIcon(DrawingContext context, Geometry geometry, Rect box, IBrush brush)
    {
        var size = Math.Min(ValidationIconSize, Math.Min(box.Width, box.Height));
        if (size <= 0)
            return;

        var scale = size / ValidationIconViewBox;
        var offsetX = box.X + (box.Width - size) * 0.5;
        var offsetY = box.Y + (box.Height - size) * 0.5;

        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY)))
        {
            context.DrawGeometry(brush, null, geometry);
        }
    }

    private void EnsurePens(double hairline)
    {
        var dividerColor = DataGridBrushes.Divider.Color;
        if (_gridLinePen is null || _cachedDividerColor != dividerColor || Math.Abs(_cachedHairline - hairline) > 1e-6)
        {
            _cachedDividerColor = dividerColor;
            _cachedHairline = hairline;
            _gridLinePen = new ImmutablePen(new ImmutableSolidColorBrush(dividerColor), hairline);
        }

        var borderColor = DataGridBrushes.Border.Color;
        if (_checkboxBorderPen is null || _cachedCheckboxBorderColor != borderColor)
        {
            _cachedCheckboxBorderColor = borderColor;
            _checkboxBorderPen = new ImmutablePen(new ImmutableSolidColorBrush(borderColor), 1d);
        }

        var skeletonColor = Color.FromArgb(
            (byte)Math.Clamp(dividerColor.A * 2 / 3, 28, 160),
            dividerColor.R,
            dividerColor.G,
            dividerColor.B);
        if (_skeletonBrush is null || _cachedSkeletonColor != skeletonColor)
        {
            _cachedSkeletonColor = skeletonColor;
            _skeletonBrush = new ImmutableSolidColorBrush(skeletonColor);
        }
    }
}
