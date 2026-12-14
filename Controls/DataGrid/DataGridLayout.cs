using System;
using System.Collections.Generic;
using Avalonia.Layout;

namespace PatChes.Controls.DataGrid;

internal static class DataGridRegion
{
    public const byte LeftPinned = 0;
    public const byte Scrollable = 1;
    public const byte RightPinned = 2;
}

/// <summary>
/// Immutable 3-region column geometry snapshot (LeftPinned / Scrollable / RightPinned)
/// computed once per width, column, freeze, drag-handle, or DPI change.
/// Drawing, hit-testing, header virtualization, selection overlay, and editor positioning all read this snapshot.
/// </summary>
internal sealed class DataGridLayout
{
    public static readonly DataGridLayout Empty = new(
        [], [], [], [], [], [], [], [],
        0, 0, 0, 0, 0, 0, 0, 0, 1.0);

    private DataGridLayout(
        double[] widths,
        double[] contentLefts,
        byte[] regions,
        int[] leftVisibleColumns,
        int[] scrollVisibleColumns,
        int[] rightVisibleColumns,
        double[] scrollLocalLefts,
        double[] scrollLocalRights,
        int leftFrozenCount,
        int rightFrozenStart,
        double dragHandleWidth,
        double leftFrozenWidth,
        double scrollableWidth,
        double rightFrozenWidth,
        double viewportWidth,
        double totalWidth,
        double layoutScale)
    {
        Widths = widths;
        ContentLefts = contentLefts;
        Regions = regions;
        LeftVisibleColumns = leftVisibleColumns;
        ScrollVisibleColumns = scrollVisibleColumns;
        RightVisibleColumns = rightVisibleColumns;
        ScrollLocalLefts = scrollLocalLefts;
        ScrollLocalRights = scrollLocalRights;
        LeftFrozenCount = leftFrozenCount;
        RightFrozenStart = rightFrozenStart;
        DragHandleWidth = dragHandleWidth;
        LeftFrozenWidth = leftFrozenWidth;
        ScrollableWidth = scrollableWidth;
        RightFrozenWidth = rightFrozenWidth;
        ViewportWidth = viewportWidth;
        TotalWidth = totalWidth;
        LayoutScale = layoutScale > 0 && double.IsFinite(layoutScale) ? layoutScale : 1.0;

        LeftPinEdge = leftFrozenCount > 0
            ? Snap(leftFrozenWidth + dragHandleWidth)
            : 0d;

        ScrollableVisibleWidth = Math.Max(0d, viewportWidth - leftFrozenWidth - rightFrozenWidth - dragHandleWidth);
        MaxHorizontalOffset = Math.Max(0d, scrollableWidth - ScrollableVisibleWidth);
    }

    public int ColumnCount => Widths.Length;
    public double[] Widths { get; }
    public double[] ContentLefts { get; }
    public byte[] Regions { get; }
    public int[] LeftVisibleColumns { get; }
    public int[] ScrollVisibleColumns { get; }
    public int[] RightVisibleColumns { get; }
    public double[] ScrollLocalLefts { get; }
    public double[] ScrollLocalRights { get; }

    public int LeftFrozenCount { get; }
    public int RightFrozenStart { get; }
    public int RightFrozenCount => ColumnCount - RightFrozenStart;
    public double DragHandleWidth { get; }
    public double LeftFrozenWidth { get; }
    public double ScrollableWidth { get; }
    public double RightFrozenWidth { get; }
    public double ViewportWidth { get; }
    public double TotalWidth { get; }
    public double LayoutScale { get; }
    public double LeftPinEdge { get; }
    public double ScrollableVisibleWidth { get; }
    public double MaxHorizontalOffset { get; }

    public double Snap(double value) => LayoutHelper.RoundLayoutValue(value, LayoutScale);

    public double GetDragHandleLeft(double horizontalOffset) =>
        LeftFrozenCount > 0 ? 0d : -horizontalOffset;

    public double GetScrollableEnd(double horizontalOffset)
    {
        var scrollableEnd = LeftFrozenWidth + ScrollableWidth - horizontalOffset;
        var rightFrozenMaxX = Math.Max(0d, ViewportWidth - RightFrozenWidth - DragHandleWidth);
        return Math.Min(scrollableEnd, rightFrozenMaxX);
    }

    public double GetRightPinEdge(double horizontalOffset)
    {
        if (RightFrozenCount <= 0)
            return ViewportWidth;

        return Snap(GetScrollableEnd(horizontalOffset) + DragHandleWidth);
    }

    /// <summary>
    /// Computes the DPI-snapped viewport X coordinate, width, and region of a column.
    /// </summary>
    public (double Left, double Width, byte Region) GetColumnViewportRect(int columnIndex, double horizontalOffset)
    {
        if (columnIndex < 0 || columnIndex >= ColumnCount)
            return (0d, 0d, DataGridRegion.Scrollable);

        var width = Widths[columnIndex];
        var region = Regions[columnIndex];
        if (width <= 0)
            return (0d, 0d, region);

        double rawLeft;
        if (region == DataGridRegion.LeftPinned)
        {
            rawLeft = ContentLefts[columnIndex] + DragHandleWidth;
        }
        else if (region == DataGridRegion.RightPinned)
        {
            var offsetInsideRight = ContentLefts[columnIndex] - (LeftFrozenWidth + ScrollableWidth);
            rawLeft = GetScrollableEnd(horizontalOffset) + offsetInsideRight + DragHandleWidth;
        }
        else
        {
            rawLeft = ContentLefts[columnIndex] - horizontalOffset + DragHandleWidth;
        }

        var snappedLeft = Snap(rawLeft);
        var snappedRight = Snap(rawLeft + width);
        return (snappedLeft, Math.Max(0d, snappedRight - snappedLeft), region);
    }

    /// <summary>
    /// Returns the inclusive start/end indices into <see cref="ScrollVisibleColumns"/> whose columns intersect
    /// the visible scrolling band expanded by <paramref name="margin"/>.
    /// Returns (0, -1) when no scrolling columns are visible.
    /// </summary>
    public (int First, int Last) GetVisibleScrollColumnRange(double horizontalOffset, double viewportWidth, double margin = 0d)
    {
        var count = ScrollVisibleColumns.Length;
        if (count == 0)
            return (0, -1);

        var rightEdge = RightFrozenCount > 0 ? GetRightPinEdge(horizontalOffset) : viewportWidth;
        var visibleBandLeft = Math.Max(0d, LeftPinEdge);
        var visibleBandRight = Math.Max(visibleBandLeft, rightEdge);

        // Convert viewport band [visibleBandLeft, visibleBandRight] into scroll-local coordinates
        // where scroll-local 0 = LeftFrozenWidth + DragHandleWidth - horizontalOffset.
        var originX = LeftFrozenWidth + DragHandleWidth - horizontalOffset;
        var localLeft = visibleBandLeft - originX - margin;
        var localRight = visibleBandRight - originX + margin;

        // Binary search for first column whose right edge > localLeft
        var lo = 0;
        var hi = count;
        while (lo < hi)
        {
            var mid = (lo + hi) >> 1;
            if (ScrollLocalRights[mid] <= localLeft)
                lo = mid + 1;
            else
                hi = mid;
        }
        var first = lo;
        if (first >= count || ScrollLocalLefts[first] >= localRight)
            return (0, -1);

        // Binary search for last column whose left edge < localRight
        lo = first;
        hi = count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) >> 1;
            if (ScrollLocalLefts[mid] < localRight)
                lo = mid;
            else
                hi = mid - 1;
        }
        return (first, lo);
    }

    public bool IsOverDragHandle(double x, double horizontalOffset)
    {
        if (DragHandleWidth <= 0)
            return false;

        var left = GetDragHandleLeft(horizontalOffset);
        return x >= left && x < left + DragHandleWidth;
    }

    /// <summary>
    /// Finds the column index at viewport coordinate <paramref name="x"/> using O(log C) binary search.
    /// Returns -1 when outside all columns (e.g., drag handle or blank space past the last column).
    /// </summary>
    public int ColumnAtViewportX(double x, double horizontalOffset, bool clamp = false)
    {
        if (ColumnCount == 0)
            return -1;

        if (!clamp && IsOverDragHandle(x, horizontalOffset))
            return -1;

        var rightPinEdge = RightFrozenCount > 0 ? GetRightPinEdge(horizontalOffset) : double.PositiveInfinity;

        // Check right-pinned region first when right frozen columns exist
        if (RightVisibleColumns.Length > 0 && x >= rightPinEdge)
        {
            var hit = BinarySearchColumns(RightVisibleColumns, x, horizontalOffset, clamp);
            if (hit >= 0)
                return hit;
            return clamp ? RightVisibleColumns[^1] : -1;
        }

        // Check left-pinned region
        if (LeftVisibleColumns.Length > 0 && x < LeftPinEdge)
        {
            var hit = BinarySearchColumns(LeftVisibleColumns, x, horizontalOffset, clamp);
            if (hit >= 0)
                return hit;
            return clamp ? LeftVisibleColumns[0] : -1;
        }

        // Check scrollable region
        if (ScrollVisibleColumns.Length > 0)
        {
            var originX = LeftFrozenWidth + DragHandleWidth - horizontalOffset;
            var localX = x - originX;
            if (!clamp && (localX < ScrollLocalLefts[0] || localX >= ScrollLocalRights[^1]))
                return -1;

            var lo = 0;
            var hi = ScrollVisibleColumns.Length - 1;
            while (lo < hi)
            {
                var mid = (lo + hi) >> 1;
                if (localX < ScrollLocalRights[mid])
                    hi = mid;
                else
                    lo = mid + 1;
            }
            return ScrollVisibleColumns[lo];
        }

        if (!clamp)
            return -1;

        if (LeftVisibleColumns.Length > 0)
            return LeftVisibleColumns[^1];
        if (RightVisibleColumns.Length > 0)
            return RightVisibleColumns[0];
        return -1;
    }

    private int BinarySearchColumns(int[] columns, double x, double horizontalOffset, bool clamp)
    {
        var lo = 0;
        var hi = columns.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var (left, width, _) = GetColumnViewportRect(columns[mid], horizontalOffset);
            var right = left + width;
            if (x < left)
                hi = mid - 1;
            else if (x >= right)
                lo = mid + 1;
            else
                return columns[mid];
        }

        if (!clamp)
            return -1;

        return columns[Math.Clamp(lo, 0, columns.Length - 1)];
    }

    /// <summary>
    /// Updates star column actual widths for <paramref name="viewportWidth"/> and builds the immutable geometry snapshot.
    /// </summary>
    public static DataGridLayout Compute(
        IReadOnlyList<DataGridColumn> columns,
        int leftFrozenColumnCount,
        int rightFrozenColumnCount,
        double dragHandleWidth,
        double viewportWidth,
        double layoutScale)
    {
        var count = columns.Count;
        if (count == 0)
            return Empty;

        var safeViewport = viewportWidth > 0 && double.IsFinite(viewportWidth) ? viewportWidth : 0d;
        UpdateStarWidths(columns, safeViewport, dragHandleWidth);

        var leftFrozen = Math.Clamp(leftFrozenColumnCount, 0, count);
        var rightFrozen = Math.Clamp(rightFrozenColumnCount, 0, Math.Max(0, count - leftFrozen));
        var rightStart = count - rightFrozen;

        var widths = new double[count];
        var contentLefts = new double[count];
        var regions = new byte[count];
        var leftVisible = new List<int>(leftFrozen);
        var scrollVisible = new List<int>(Math.Max(0, count - leftFrozen - rightFrozen));
        var rightVisible = new List<int>(rightFrozen);

        var x = 0d;
        var leftFrozenW = 0d;
        var scrollableW = 0d;
        var rightFrozenW = 0d;

        for (var i = 0; i < count; i++)
        {
            var col = columns[i];
            var w = col.GetEffectiveWidth();
            widths[i] = w;
            contentLefts[i] = x;

            byte region;
            if (i < leftFrozen)
            {
                region = DataGridRegion.LeftPinned;
                leftFrozenW += w;
                if (col.IsVisible && w > 0)
                    leftVisible.Add(i);
            }
            else if (i >= rightStart)
            {
                region = DataGridRegion.RightPinned;
                rightFrozenW += w;
                if (col.IsVisible && w > 0)
                    rightVisible.Add(i);
            }
            else
            {
                region = DataGridRegion.Scrollable;
                scrollableW += w;
                if (col.IsVisible && w > 0)
                    scrollVisible.Add(i);
            }

            regions[i] = region;
            x += w;
        }

        var scrollLocalLefts = new double[scrollVisible.Count];
        var scrollLocalRights = new double[scrollVisible.Count];
        for (var i = 0; i < scrollVisible.Count; i++)
        {
            var colIdx = scrollVisible[i];
            var localLeft = contentLefts[colIdx] - leftFrozenW;
            scrollLocalLefts[i] = localLeft;
            scrollLocalRights[i] = localLeft + widths[colIdx];
        }

        return new DataGridLayout(
            widths,
            contentLefts,
            regions,
            leftVisible.ToArray(),
            scrollVisible.ToArray(),
            rightVisible.ToArray(),
            scrollLocalLefts,
            scrollLocalRights,
            leftFrozen,
            rightStart,
            dragHandleWidth,
            leftFrozenW,
            scrollableW,
            rightFrozenW,
            safeViewport,
            x + dragHandleWidth,
            layoutScale);
    }

    private static void UpdateStarWidths(IReadOnlyList<DataGridColumn> columns, double viewportWidth, double dragHandleWidth)
    {
        List<DataGridColumn>? stars = null;
        var fixedWidth = dragHandleWidth;

        for (var i = 0; i < columns.Count; i++)
        {
            var col = columns[i];
            if (!col.IsVisible)
                continue;
            if (col.Width.IsStar)
            {
                stars ??= new List<DataGridColumn>();
                stars.Add(col);
            }
            else
            {
                fixedWidth += col.GetEffectiveWidth();
            }
        }

        if (stars is null || stars.Count == 0 || viewportWidth <= 0)
            return;

        var remainingWidth = Math.Max(0d, viewportWidth - fixedWidth);
        var unresolved = new List<DataGridColumn>(stars);

        while (unresolved.Count > 0)
        {
            var totalWeight = 0d;
            for (var i = 0; i < unresolved.Count; i++)
                totalWeight += unresolved[i].Width.Value;

            var constrained = false;
            for (var i = unresolved.Count - 1; i >= 0; i--)
            {
                var column = unresolved[i];
                var targetWidth = totalWeight > 0 ? remainingWidth * column.Width.Value / totalWeight : 0d;
                var constrainedWidth = Math.Clamp(targetWidth, column.GetLayoutMinWidth(), column.MaxWidth);
                if (Math.Abs(constrainedWidth - targetWidth) < 0.01)
                    continue;

                column.SetActualWidth(constrainedWidth);
                remainingWidth = Math.Max(0d, remainingWidth - constrainedWidth);
                unresolved.RemoveAt(i);
                constrained = true;
            }

            if (constrained)
                continue;

            for (var i = 0; i < unresolved.Count; i++)
            {
                var column = unresolved[i];
                var width = totalWeight > 0 ? remainingWidth * column.Width.Value / totalWeight : 0d;
                column.SetActualWidth(width);
            }
            break;
        }
    }
}
