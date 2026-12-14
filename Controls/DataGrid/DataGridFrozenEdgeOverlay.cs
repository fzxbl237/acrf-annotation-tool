using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace PatChes.Controls.DataGrid;

internal readonly record struct FrozenEdgeMetrics(
    bool HasLeftEdge,
    bool HasLeftShadow,
    double LeftEdgeX,
    double LeftShadowWidth,
    bool HasRightEdge,
    bool HasRightShadow,
    double RightEdgeX,
    double RightShadowWidth,
    double ContentBottom);

/// <summary>
/// Arc-style self-drawn frozen column boundary overlay.
/// </summary>
internal sealed class DataGridFrozenEdgeOverlay : Control
{
    internal const double ShadowWidth = 12.0;

    private readonly Func<Control, double, FrozenEdgeMetrics> _getMetrics;

    private IBrush? _leftShadowBrush;
    private IBrush? _rightShadowBrush;
    private Color _cachedShadowColor;
    private IPen? _rightEdgePen;
    private Color _cachedDividerColor;
    private double _cachedHairline;
    private TopLevel? _attachedTopLevel;

    public DataGridFrozenEdgeOverlay(Func<DataGrid?> gridProvider, bool isHeader)
        : this((overlay, scale) => gridProvider() is { } grid
            ? ComputeMetrics(grid, overlay.Bounds.Size, isHeader, scale) : default)
    {
    }

    internal DataGridFrozenEdgeOverlay(Func<Control, double, FrozenEdgeMetrics> getMetrics)
    {
        _getMetrics = getMetrics;
        IsHitTestVisible = false;
        ClipToBounds = true;
        ZIndex = 5;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        DataGridHairline.AttachScalingListener(this, ref _attachedTopLevel, OnScalingChanged);
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DataGridHairline.DetachScalingListener(ref _attachedTopLevel, OnScalingChanged);
        base.OnDetachedFromVisualTree(e);
    }

    private void OnScalingChanged(object? sender, EventArgs e) => InvalidateVisual();

    internal static FrozenEdgeMetrics ComputeMetrics(
        DataGrid grid,
        Size bounds,
        bool isHeader,
        double layoutScale = 1.0)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || grid.Columns.Count == 0)
            return default;

        var columns = grid.Columns;
        int totalCount = columns.Count;
        int leftFrozen = Math.Min(grid.LeftFrozenColumnCount, totalCount);
        int rightFrozen = Math.Min(grid.RightFrozenColumnCount, Math.Max(0, totalCount - leftFrozen));
        if (leftFrozen <= 0 && rightFrozen <= 0)
            return default;

        double contentBottom = isHeader
            ? bounds.Height
            : Math.Min(bounds.Height, Math.Max(0, grid.GetItemCount() * grid.RowHeight - grid.VerticalOffset));
        if (contentBottom <= 0)
            return default;

        double dragOffset = grid.RowDragHandleOffset;
        double leftFrozenW = 0;
        for (int i = 0; i < leftFrozen; i++)
            leftFrozenW += columns[i].GetEffectiveWidth();

        double rightFrozenW = 0;
        for (int i = totalCount - rightFrozen; i < totalCount; i++)
            rightFrozenW += columns[i].GetEffectiveWidth();

        double totalW = 0;
        for (int i = 0; i < totalCount; i++)
            totalW += columns[i].GetEffectiveWidth();

        double scrollableW = Math.Max(0, totalW - leftFrozenW - rightFrozenW);
        double scrollableVisible = Math.Max(0, bounds.Width - leftFrozenW - rightFrozenW - dragOffset);
        double maxHOff = Math.Max(0, scrollableW - scrollableVisible);
        double hOff = Math.Clamp(grid.HorizontalOffset, 0, maxHOff);

        double rawLeftEdge = leftFrozenW + dragOffset;
        double leftEdge = LayoutHelper.RoundLayoutValue(rawLeftEdge, layoutScale);

        double scrollableEnd = leftFrozenW + scrollableW - hOff;
        double rightFrozenMaxX = Math.Max(0, bounds.Width - rightFrozenW - dragOffset);
        scrollableEnd = Math.Min(scrollableEnd, rightFrozenMaxX);
        double rightEdge = LayoutHelper.RoundLayoutValue(scrollableEnd + dragOffset, layoutScale);

        bool canScrollHorizontally = scrollableW > scrollableVisible + 0.5;
        bool hasLeftEdge = leftFrozen > 0 && leftEdge > 0 && leftEdge < bounds.Width;
        bool hasLeftShadow = hasLeftEdge && canScrollHorizontally && hOff > 0.5;

        bool hasRightEdge = rightFrozen > 0 && rightEdge > 0 && rightEdge <= bounds.Width;
        bool hasRightShadow = hasRightEdge && canScrollHorizontally && hOff < maxHOff - 0.5;

        double scrollRegionRight = hasRightEdge ? rightEdge : bounds.Width;
        double leftShadowW = hasLeftShadow
            ? Math.Min(ShadowWidth, Math.Max(0, scrollRegionRight - leftEdge))
            : 0;

        double scrollRegionLeft = hasLeftEdge ? leftEdge : 0;
        double rightShadowW = hasRightShadow
            ? Math.Min(ShadowWidth, Math.Max(0, rightEdge - scrollRegionLeft))
            : 0;

        return new FrozenEdgeMetrics(
            hasLeftEdge,
            hasLeftShadow && leftShadowW > 0,
            leftEdge,
            leftShadowW,
            hasRightEdge,
            hasRightShadow && rightShadowW > 0,
            rightEdge,
            rightShadowW,
            contentBottom);
    }

    internal FrozenEdgeMetrics GetMetrics() => _getMetrics(this, LayoutHelper.GetLayoutScale(this));

    public override void Render(DrawingContext context)
    {
        var scale = LayoutHelper.GetLayoutScale(this);
        var metrics = _getMetrics(this, scale);
        if (metrics.ContentBottom <= 0 || (!metrics.HasLeftEdge && !metrics.HasRightEdge))
            return;

        var hairline = DataGridHairline.GetThickness(scale);
        EnsureBrushes(hairline);

        if (metrics.HasLeftShadow)
        {
            context.FillRectangle(
                _leftShadowBrush!,
                new Rect(metrics.LeftEdgeX, 0, metrics.LeftShadowWidth, metrics.ContentBottom));
        }

        if (metrics.HasRightEdge)
        {
            var penX = metrics.RightEdgeX + hairline * 0.5;
            context.DrawLine(
                _rightEdgePen!,
                new Point(penX, 0),
                new Point(penX, metrics.ContentBottom));

            if (metrics.HasRightShadow)
            {
                context.FillRectangle(
                    _rightShadowBrush!,
                    new Rect(metrics.RightEdgeX - metrics.RightShadowWidth, 0, metrics.RightShadowWidth, metrics.ContentBottom));
            }
        }
    }

    private void EnsureBrushes(double hairline)
    {
        var dividerColor = DataGridBrushes.Divider.Color;
        if (_rightEdgePen == null || dividerColor != _cachedDividerColor || Math.Abs(hairline - _cachedHairline) > 1e-6)
        {
            _cachedDividerColor = dividerColor;
            _cachedHairline = hairline;
            _rightEdgePen = new ImmutablePen(new ImmutableSolidColorBrush(dividerColor), hairline);
        }

        var shadowColor = DataGridBrushes.FrozenEdgeShadow.Color;
        if (_leftShadowBrush == null || _rightShadowBrush == null || shadowColor != _cachedShadowColor)
        {
            _cachedShadowColor = shadowColor;
            var midStrong = Color.FromArgb((byte)Math.Round(shadowColor.A * 0.48), shadowColor.R, shadowColor.G, shadowColor.B);
            var midSoft = Color.FromArgb((byte)Math.Round(shadowColor.A * 0.15), shadowColor.R, shadowColor.G, shadowColor.B);
            var start = new RelativePoint(0, 0, RelativeUnit.Relative);
            var end = new RelativePoint(1, 0, RelativeUnit.Relative);
            _leftShadowBrush = new ImmutableLinearGradientBrush(
                [
                    new ImmutableGradientStop(0.0, shadowColor),
                    new ImmutableGradientStop(0.30, midStrong),
                    new ImmutableGradientStop(0.65, midSoft),
                    new ImmutableGradientStop(1.0, Colors.Transparent)
                ],
                startPoint: start,
                endPoint: end);
            _rightShadowBrush = new ImmutableLinearGradientBrush(
                [
                    new ImmutableGradientStop(0.0, Colors.Transparent),
                    new ImmutableGradientStop(0.35, midSoft),
                    new ImmutableGradientStop(0.70, midStrong),
                    new ImmutableGradientStop(1.0, shadowColor)
                ],
                startPoint: start,
                endPoint: end);
        }
    }
}
