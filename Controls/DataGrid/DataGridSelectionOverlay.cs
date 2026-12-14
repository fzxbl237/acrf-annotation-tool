using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Renders cell-range selection fill/borders, active cell outline, optional spring selection animations
/// (<see cref="DataGrid.AreSelectionAnimationsEnabled"/>), and clipboard/history wash flashes directly over the body.
/// </summary>
internal sealed class DataGridSelectionOverlay : Control
{
    private const double FlashFadeInMilliseconds = 120d;
    internal const double FlashDurationMilliseconds = 900d;

    private static readonly IImmutableBrush Accent = new ImmutableSolidColorBrush(Color.Parse("#353535"));
    private static readonly IImmutableBrush SelectionFill = new ImmutableSolidColorBrush(Color.Parse("#17353535"));
    internal static readonly IImmutableBrush WashFill = new ImmutableSolidColorBrush(Color.Parse("#663A3A3A"));
    private static readonly IPen SelectionPen = new ImmutablePen(Accent, 1d);
    private static readonly IPen ActivePen = new ImmutablePen(Accent, 2d);
    private static readonly SplineEasing WashEasing = new(0, 0, 0.58, 1);

    private sealed class SelectionSpring
    {
        private const double Stiffness = 620d;
        private const double Damping = 44d;

        private readonly double[] _value = new double[4];
        private readonly double[] _target = new double[4];
        private readonly double[] _velocity = new double[4];
        private double _lastTime;

        public SelectionSpring(Rect initial, double now)
        {
            Set(_value, initial);
            Set(_target, initial);
            _lastTime = now;
        }

        public bool IsMoving { get; private set; }
        public Rect Value => new(_value[0], _value[1], Math.Max(0, _value[2]), Math.Max(0, _value[3]));

        public void Update(Rect target, double now)
        {
            Set(_target, target);
            var dt = Math.Clamp((now - _lastTime) / 1000d, 0, 0.05);
            _lastTime = now;
            if (dt <= 0)
                return;

            var moving = false;
            for (var i = 0; i < 4; i++)
            {
                var displacement = _value[i] - _target[i];
                var acceleration = -Stiffness * displacement - Damping * _velocity[i];
                _velocity[i] += acceleration * dt;
                _value[i] += _velocity[i] * dt;
                moving |= Math.Abs(displacement) > 0.005 || Math.Abs(_velocity[i]) > 0.01;
            }
            IsMoving = moving;
            if (!moving)
            {
                Array.Copy(_target, _value, 4);
                Array.Clear(_velocity);
            }
        }

        private static void Set(double[] array, Rect rect)
        {
            array[0] = rect.X;
            array[1] = rect.Y;
            array[2] = rect.Width;
            array[3] = rect.Height;
        }
    }

    private readonly DataGrid _grid;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<byte, SelectionSpring> _ranges = new();
    private SelectionSpring? _active;
    private byte _activeRegion;
    private HashSet<DataGridCellPosition> _flash = new();
    private double _flashStart = double.NegativeInfinity;

    private bool _selectionCacheDirty = true;
    private bool _selectionCacheInitialized;
    private bool _hasSelectedCells;
    private bool _selectionIsRectangular;
    private int _minSelectedRow;
    private int _maxSelectedRow;
    private int _minSelectedColumn;
    private int _maxSelectedColumn;

    internal bool HasVisualOverlay =>
        _flash.Count > 0 ||
        _ranges.Count > 0 ||
        _active is not null ||
        _grid.SelectedCells.Count > 0 ||
        _grid.GetActiveOutlinePosition() is not null;

    internal static double GetFlashWash(double elapsed) => elapsed < FlashFadeInMilliseconds
        ? WashEasing.Ease(Math.Clamp(elapsed / FlashFadeInMilliseconds, 0, 1))
        : 1 - WashEasing.Ease(Math.Clamp(
            (elapsed - FlashFadeInMilliseconds) / (FlashDurationMilliseconds - FlashFadeInMilliseconds), 0, 1));

    public DataGridSelectionOverlay(DataGrid grid)
    {
        _grid = grid;
        ClipToBounds = true;
        IsHitTestVisible = false;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) =>
        {
            InvalidateVisual();
            var flashExpired = _clock.Elapsed.TotalMilliseconds - _flashStart >= FlashDurationMilliseconds;
            if (flashExpired)
                _flash.Clear();
            if (flashExpired && !_ranges.Values.Any(r => r.IsMoving) && _active?.IsMoving != true)
                _timer.Stop();
        };
    }

    public void SelectionChanged()
    {
        _selectionCacheDirty = true;
        if (_grid.AreSelectionAnimationsEnabled && TopLevel.GetTopLevel(this) is not null)
            _timer.Start();
        InvalidateVisual();
    }

    internal void ResetSelectionMotion()
    {
        _ranges.Clear();
        _active = null;
        if (_flash.Count == 0)
            _timer.Stop();
        InvalidateVisual();
    }

    public void Flash(HashSet<DataGridCellPosition> cells)
    {
        _flash = cells;
        _flashStart = _clock.Elapsed.TotalMilliseconds;
        if (TopLevel.GetTopLevel(this) is not null)
            _timer.Start();
        InvalidateVisual();
    }

    public void Reset()
    {
        _timer.Stop();
        _flash.Clear();
        _ranges.Clear();
        _active = null;
        ClearSelectionCache();
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        _flash.Clear();
        _ranges.Clear();
        _active = null;
        ClearSelectionCache();
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateSelectionCache(IReadOnlyCollection<DataGridCellPosition> selected)
    {
        _selectionCacheDirty = false;
        _selectionCacheInitialized = true;
        _hasSelectedCells = selected.Count > 0;
        _selectionIsRectangular = false;
        if (!_hasSelectedCells)
        {
            _minSelectedRow = _maxSelectedRow = 0;
            _minSelectedColumn = _maxSelectedColumn = 0;
            return;
        }

        var first = true;
        foreach (var position in selected)
        {
            if (first)
            {
                _minSelectedRow = _maxSelectedRow = position.RowIndex;
                _minSelectedColumn = _maxSelectedColumn = position.ColumnIndex;
                first = false;
            }
            else
            {
                _minSelectedRow = Math.Min(_minSelectedRow, position.RowIndex);
                _maxSelectedRow = Math.Max(_maxSelectedRow, position.RowIndex);
                _minSelectedColumn = Math.Min(_minSelectedColumn, position.ColumnIndex);
                _maxSelectedColumn = Math.Max(_maxSelectedColumn, position.ColumnIndex);
            }
        }

        var rowCount = (long)_maxSelectedRow - _minSelectedRow + 1;
        var columnCount = (long)_maxSelectedColumn - _minSelectedColumn + 1;
        _selectionIsRectangular = rowCount <= selected.Count && columnCount <= selected.Count &&
            rowCount * columnCount == selected.Count;
    }

    private void ClearSelectionCache()
    {
        _selectionCacheDirty = false;
        _selectionCacheInitialized = false;
        _hasSelectedCells = false;
        _selectionIsRectangular = false;
        _minSelectedRow = _maxSelectedRow = 0;
        _minSelectedColumn = _maxSelectedColumn = 0;
    }

    public override void Render(DrawingContext context)
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        if (now - _flashStart >= FlashDurationMilliseconds)
            _flash.Clear();

        var layout = _grid.CurrentLayout;
        var itemCount = _grid.GetItemCount();
        var rowHeight = _grid.RowHeight;
        if (layout.ColumnCount == 0 || itemCount <= 0 || rowHeight <= 0)
            return;

        var hOff = _grid.HorizontalOffset;
        var vOff = _grid.VerticalOffset;
        var leftEdge = Math.Clamp(layout.LeftPinEdge, 0d, Bounds.Width);
        var rightEdge = layout.RightFrozenCount > 0
            ? Math.Clamp(layout.GetRightPinEdge(hOff), leftEdge, Bounds.Width)
            : Bounds.Width;

        Rect RegionClip(byte region) => region switch
        {
            DataGridRegion.LeftPinned => new Rect(0, 0, leftEdge, Bounds.Height),
            DataGridRegion.RightPinned => new Rect(rightEdge, 0, Math.Max(0, Bounds.Width - rightEdge), Bounds.Height),
            _ => new Rect(leftEdge, 0, Math.Max(0, rightEdge - leftEdge), Bounds.Height),
        };

        var firstVisibleRow = Math.Max(0, (int)Math.Floor(vOff / rowHeight));
        var lastVisibleRow = Math.Min(itemCount - 1, (int)Math.Ceiling((vOff + Bounds.Height) / rowHeight) - 1);

        // 1. Clipboard / undo-redo wash flash
        var wash = GetFlashWash(Math.Max(0, now - _flashStart));
        if (wash > 0 && _flash.Count > 0 && firstVisibleRow <= lastVisibleRow)
        {
            for (var row = firstVisibleRow; row <= lastVisibleRow; row++)
            {
                var y = row * rowHeight - vOff;
                var runCol = -1;
                var prevCol = -1;
                var runX = 0d;
                var runRight = 0d;
                byte runRegion = DataGridRegion.Scrollable;

                void FlushRun()
                {
                    if (runCol < 0)
                        return;
                    using (context.PushClip(RegionClip(runRegion)))
                    using (context.PushOpacity(wash))
                    {
                        context.FillRectangle(WashFill, new Rect(runX, y, runRight - runX, rowHeight));
                    }
                    runCol = -1;
                }

                for (var col = 0; col < layout.ColumnCount; col++)
                {
                    if (layout.Widths[col] <= 0 || !_flash.Contains(new DataGridCellPosition(row, col)))
                    {
                        FlushRun();
                        prevCol = -1;
                        continue;
                    }

                    var (cx, cw, reg) = layout.GetColumnViewportRect(col, hOff);
                    if (runCol < 0 || col != prevCol + 1 || reg != runRegion)
                    {
                        FlushRun();
                        runCol = col;
                        runX = cx;
                        runRegion = reg;
                    }
                    runRight = cx + cw;
                    prevCol = col;
                }
                FlushRun();
            }
        }

        // 2. Cell selection ranges & active outline
        if (_grid.SelectionUnit == DataGridSelectionUnit.Cell)
        {
            var selected = _grid.SelectedCells;
            if (_selectionCacheDirty || !_selectionCacheInitialized)
                UpdateSelectionCache(selected);

            if (!_hasSelectedCells && _ranges.Count == 0 && _active is null)
                return;

            var rectangles = new Dictionary<byte, Rect>();
            if (_hasSelectedCells && _selectionIsRectangular && _minSelectedRow < itemCount && _maxSelectedRow >= 0)
            {
                var rangeStartRow = Math.Max(0, _minSelectedRow);
                var rangeEndRow = Math.Min(itemCount - 1, _maxSelectedRow);
                var rangeY = rangeStartRow * rowHeight - vOff;
                var rangeHeight = ((double)rangeEndRow - rangeStartRow + 1) * rowHeight;
                var firstCol = Math.Max(0, _minSelectedColumn);
                var lastCol = Math.Min(layout.ColumnCount - 1, _maxSelectedColumn);

                for (var col = firstCol; col <= lastCol; col++)
                {
                    if (layout.Widths[col] <= 0)
                        continue;
                    var (cx, cw, reg) = layout.GetColumnViewportRect(col, hOff);
                    var rect = new Rect(cx, rangeY, cw, rangeHeight);
                    rectangles[reg] = rectangles.TryGetValue(reg, out var existing) ? existing.Union(rect) : rect;
                }
            }
            else if (_hasSelectedCells && firstVisibleRow <= lastVisibleRow)
            {
                var firstCol = Math.Max(0, _minSelectedColumn);
                var lastCol = Math.Min(layout.ColumnCount - 1, _maxSelectedColumn);
                for (var row = firstVisibleRow; row <= lastVisibleRow; row++)
                {
                    var y = row * rowHeight - vOff;
                    for (var col = firstCol; col <= lastCol; col++)
                    {
                        if (layout.Widths[col] <= 0 || !selected.Contains(new DataGridCellPosition(row, col)))
                            continue;
                        var (cx, cw, reg) = layout.GetColumnViewportRect(col, hOff);
                        using (context.PushClip(RegionClip(reg)))
                        {
                            context.DrawRectangle(_grid.IsEditing ? null : SelectionFill, SelectionPen,
                                new Rect(cx, y, cw, rowHeight).Deflate(0.5), 2, 2);
                        }
                    }
                }
            }

            var animate = _grid.AreSelectionAnimationsEnabled;
            if (animate)
            {
                foreach (var reg in _ranges.Keys.Where(r => !rectangles.ContainsKey(r)).ToArray())
                    _ranges.Remove(reg);
            }

            foreach (var (reg, target) in rectangles)
            {
                var rect = target;
                if (animate)
                {
                    var content = ToContent(target, reg, hOff, vOff);
                    if (!_ranges.TryGetValue(reg, out var motion))
                        _ranges[reg] = motion = new SelectionSpring(content, now);
                    motion.Update(content, now);
                    rect = ToBody(motion.Value, reg, hOff, vOff);
                }

                using (context.PushClip(RegionClip(reg)))
                {
                    if (rect.Width > 1 && rect.Height > 1)
                        context.DrawRectangle(_grid.IsEditing ? null : SelectionFill, SelectionPen,
                            rect.Deflate(0.5), 2, 2);
                }
            }
        }

        // 3. Active cell focus outline
        var activePos = _grid.GetActiveOutlinePosition();
        if (activePos is { } active &&
            active.RowIndex >= 0 && active.RowIndex < itemCount &&
            active.ColumnIndex >= 0 && active.ColumnIndex < layout.ColumnCount &&
            layout.Widths[active.ColumnIndex] > 0)
        {
            var (ax, aw, reg) = layout.GetColumnViewportRect(active.ColumnIndex, hOff);
            var activeRect = new Rect(ax, active.RowIndex * rowHeight - vOff, aw, rowHeight);
            if (activeRect.Width > 2 && activeRect.Height > 2)
            {
                if (_grid.AreSelectionAnimationsEnabled)
                {
                    var content = ToContent(activeRect, reg, hOff, vOff);
                    if (_active is null || _activeRegion != reg)
                        _active = new SelectionSpring(content, now);
                    _activeRegion = reg;
                    _active.Update(content, now);
                    activeRect = ToBody(_active.Value, reg, hOff, vOff);
                }

                using (context.PushClip(RegionClip(reg)))
                {
                    context.DrawRectangle(null, ActivePen, activeRect.Deflate(1), 2, 2);
                }
            }
        }
        else
        {
            _active = null;
        }

        if (_ranges.Values.Any(r => r.IsMoving) || _active?.IsMoving == true)
            _timer.Start();
    }

    private Rect ToContent(Rect rect, byte region, double hOff, double vOff) => new(
        rect.X + (region == DataGridRegion.Scrollable ? hOff : region == DataGridRegion.RightPinned ? -Bounds.Width : 0),
        rect.Y + vOff,
        rect.Width,
        rect.Height);

    private Rect ToBody(Rect rect, byte region, double hOff, double vOff) => new(
        rect.X - (region == DataGridRegion.Scrollable ? hOff : region == DataGridRegion.RightPinned ? -Bounds.Width : 0),
        rect.Y - vOff,
        rect.Width,
        rect.Height);
}
