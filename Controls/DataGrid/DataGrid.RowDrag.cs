using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace PatChes.Controls.DataGrid;

public partial class DataGrid
{
    private static readonly TimeSpan RowDragAnimationDuration = TimeSpan.FromMilliseconds(360);
    private static readonly TimeSpan RowDragAnimationInterval = TimeSpan.FromMilliseconds(16);

    private sealed class RowSlideAnimation
    {
        public double StartOffset { get; init; }
        public double TargetOffset { get; init; }
        public DateTime StartTime { get; init; }
    }

    private readonly Dictionary<int, RowSlideAnimation> _rowSlideAnimations = new();
    private readonly Dictionary<int, double> _rowSlideCurrent = new();
    private DispatcherTimer? _rowDragAnimationTimer;
    private RowSlideAnimation? _dragPreviewAnimation;
    private double? _dragPreviewVisualY;
    private Control? _rowDragFeedback;
    private Point _rowDragStartPosition;
    private Point _rowDragPosition;
    private int _draggedRowIndex = -1;
    private object? _draggedRowItem;
    private bool _isRowDragging;
    private int _rowDropIndex = -1;

    internal bool IsRowDragActive => _draggedRowIndex >= 0;
    internal bool IsRowDragging => _isRowDragging;
    internal int DraggedRowIndex => _draggedRowIndex;

    internal double GetRowDragVisualOffset(int rowIndex)
    {
        if (!_isRowDragging)
            return 0d;

        return _rowSlideCurrent.TryGetValue(rowIndex, out var offset) ? offset : 0d;
    }

    internal double GetDragPreviewVisualY(double verticalOffset)
    {
        if (!_isRowDragging || _rowDropIndex < 0)
            return 0d;

        var targetY = _rowDropIndex * RowHeight - verticalOffset;
        return _dragPreviewVisualY ?? targetY;
    }

    internal bool TryBeginRowDragFromViewport(int rowIndex, PointerPressedEventArgs e)
    {
        if (!CanUserReorderRows
            || IsReadOnly
            || IsEditing
            || _showErrorsOnly
            || _viewport is null
            || !e.GetCurrentPoint(_viewport).Properties.IsLeftButtonPressed
            || Columns.Any(column => column.IsFiltered)
            || (_searchModel?.Results.Count ?? 0) != 0)
        {
            return false;
        }

        var items = GetItemsList();
        if (rowIndex < 0 || rowIndex >= items.Count || items[rowIndex] is not { } item)
            return false;

        _draggedRowIndex = rowIndex;
        _draggedRowItem = item;
        _rowDragStartPosition = e.GetPosition(_viewport);
        _rowDragPosition = _rowDragStartPosition;
        _rowDropIndex = rowIndex;
        return true;
    }

    internal void UpdateRowDragFromViewport(PointerEventArgs e)
    {
        if (_draggedRowIndex < 0 || _viewport is null)
            return;

        var position = e.GetPosition(_viewport);
        _rowDragPosition = position;

        if (!_isRowDragging)
        {
            if (!e.GetCurrentPoint(_viewport).Properties.IsLeftButtonPressed
                || Math.Abs(position.Y - _rowDragStartPosition.Y) < 4)
            {
                return;
            }

            _isRowDragging = true;
            _dragPreviewVisualY = _draggedRowIndex * RowHeight - _viewport.Offset.Y;
            CreateRowDragFeedback();
        }

        UpdateRowDragAtPoint(position);
        e.Handled = true;
    }

    internal void UpdateRowDragAtPoint(Point position)
    {
        if (!_isRowDragging || _viewport is null)
            return;

        _rowDragPosition = position;
        UpdateRowDropIndex(position);
        ArrangeRowDragFeedback();
        _viewport.InvalidateBodyLayers();
        _viewport.TemplateLayer.InvalidateArrange();
    }

    internal void CompleteRowDragFromViewport(PointerReleasedEventArgs e)
    {
        if (_draggedRowIndex < 0)
            return;

        if (_isRowDragging)
        {
            CompleteRowDrag();
            e.Handled = true;
        }

        ResetRowDrag(e.Pointer);
    }

    internal void CancelRowDragFromViewport(IPointer pointer)
    {
        if (_draggedRowIndex >= 0)
            ResetRowDrag(pointer);
    }

    private void CreateRowDragFeedback()
    {
        if (_viewport is null || _draggedRowItem is null || RowDragFeedbackTemplate is null || _rowDragFeedback is not null)
            return;

        if (RowDragFeedbackTemplate.Build(_draggedRowItem) is not Control content)
            return;

        content.DataContext = _draggedRowItem;
        content.IsHitTestVisible = false;
        content.Opacity = 0.98;
        _rowDragFeedback = content;
        _viewport.DragFeedbackHost.Children.Add(content);
        content.Measure(new Size(Math.Min(420, Math.Max(0, _viewport.Bounds.Width)), 120));
    }

    private void ArrangeRowDragFeedback()
    {
        if (_rowDragFeedback is null || !_isRowDragging || _viewport is null)
            return;

        var bodyWidth = _viewport.Bounds.Width;
        var bodyHeight = _viewport.BodyHeight;
        var pointerX = _rowDragPosition.X;
        var pointerY = _rowDragPosition.Y - _viewport.BodyTop;
        var desired = _rowDragFeedback.DesiredSize;
        var x = Math.Clamp(pointerX + 18, 0, Math.Max(0, bodyWidth - desired.Width));
        var y = pointerY - desired.Height - 10;
        if (y < 4)
            y = Math.Min(bodyHeight - desired.Height - 4, pointerY + 10);
        y = Math.Clamp(y, 4, Math.Max(4, bodyHeight - desired.Height - 4));
        _rowDragFeedback.Arrange(new Rect(x, y, desired.Width, desired.Height));
    }

    private void UpdateRowDropIndex(Point viewportPosition)
    {
        if (_viewport is null || _draggedRowIndex < 0)
            return;

        var itemCount = GetItemCount();
        if (itemCount == 0 || RowHeight <= 0)
            return;

        var bodyY = viewportPosition.Y - _viewport.BodyTop;
        var nextDrop = Math.Clamp((int)Math.Floor((bodyY + _viewport.Offset.Y) / RowHeight), 0, itemCount - 1);
        if (nextDrop == _rowDropIndex)
            return;

        _rowDropIndex = nextDrop;
        var now = DateTime.UtcNow;

        var targetPreviewY = _rowDropIndex * RowHeight - _viewport.Offset.Y;
        var currentPreviewY = _dragPreviewVisualY ?? targetPreviewY;
        _dragPreviewAnimation = new RowSlideAnimation
        {
            StartOffset = currentPreviewY,
            TargetOffset = targetPreviewY,
            StartTime = now,
        };

        var (first, last) = _viewport.LineWindow();
        for (var rowIdx = first; rowIdx <= last; rowIdx++)
        {
            if (rowIdx == _draggedRowIndex)
                continue;

            var targetOffset = 0d;
            if (_draggedRowIndex < _rowDropIndex && rowIdx > _draggedRowIndex && rowIdx <= _rowDropIndex)
                targetOffset = -RowHeight;
            else if (_draggedRowIndex > _rowDropIndex && rowIdx >= _rowDropIndex && rowIdx < _draggedRowIndex)
                targetOffset = RowHeight;

            var current = _rowSlideCurrent.TryGetValue(rowIdx, out var cur) ? cur : 0d;
            if (Math.Abs(current - targetOffset) < 0.01)
                continue;

            _rowSlideAnimations[rowIdx] = new RowSlideAnimation
            {
                StartOffset = current,
                TargetOffset = targetOffset,
                StartTime = now,
            };
        }

        EnsureRowDragAnimationTimer();
    }

    private void EnsureRowDragAnimationTimer()
    {
        _rowDragAnimationTimer ??= new DispatcherTimer { Interval = RowDragAnimationInterval };
        if (!_rowDragAnimationTimer.IsEnabled)
        {
            _rowDragAnimationTimer.Tick += OnRowDragAnimationTick;
            _rowDragAnimationTimer.Start();
        }
    }

    private void OnRowDragAnimationTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        foreach (var pair in _rowSlideAnimations.ToArray())
        {
            var progress = Math.Clamp(
                (now - pair.Value.StartTime).TotalMilliseconds / RowDragAnimationDuration.TotalMilliseconds,
                0,
                1);
            var eased = 1 - Math.Pow(1 - progress, 3);
            var offset = pair.Value.StartOffset + (pair.Value.TargetOffset - pair.Value.StartOffset) * eased;
            _rowSlideCurrent[pair.Key] = offset;

            if (progress >= 1)
            {
                if (Math.Abs(pair.Value.TargetOffset) < 0.01)
                    _rowSlideCurrent.Remove(pair.Key);
                else
                    _rowSlideCurrent[pair.Key] = pair.Value.TargetOffset;
                _rowSlideAnimations.Remove(pair.Key);
            }
        }

        if (_dragPreviewAnimation is { } preview)
        {
            var progress = Math.Clamp(
                (now - preview.StartTime).TotalMilliseconds / RowDragAnimationDuration.TotalMilliseconds,
                0,
                1);
            var eased = 1 - Math.Pow(1 - progress, 3);
            _dragPreviewVisualY = preview.StartOffset + (preview.TargetOffset - preview.StartOffset) * eased;
            if (progress >= 1)
            {
                _dragPreviewVisualY = preview.TargetOffset;
                _dragPreviewAnimation = null;
            }
        }

        _viewport?.InvalidateBodyLayers();
        _viewport?.TemplateLayer.InvalidateArrange();

        if (_rowSlideAnimations.Count == 0 && _dragPreviewAnimation is null && _rowDragAnimationTimer is not null)
        {
            _rowDragAnimationTimer.Stop();
            _rowDragAnimationTimer.Tick -= OnRowDragAnimationTick;
        }
    }

    private void CompleteRowDrag()
    {
        if (_draggedRowIndex < 0 || _rowDropIndex < 0)
            return;

        var oldIndex = _draggedRowIndex;
        var newIndex = _rowDropIndex;
        if (newIndex == oldIndex)
            return;

        var item = _draggedRowItem;
        var moved = false;
        if (ItemsSource is IList sourceList && !sourceList.IsReadOnly && !sourceList.IsFixedSize
            && oldIndex >= 0 && oldIndex < sourceList.Count)
        {
            sourceList.RemoveAt(oldIndex);
            sourceList.Insert(newIndex, item);
            moved = true;
        }

        RowReordered?.Invoke(this, new DataGridRowReorderedEventArgs(item, oldIndex, newIndex, moved));
        if (moved)
        {
            InvalidateItemsCache();
            _visibleRowTracker.BumpAllVersions();
            _viewport?.SyncVisibleRows();
            _viewport?.TemplateLayer.RefreshItems();
            _viewport?.InvalidateBodyLayers();
        }
    }

    private void ResetRowDrag(IPointer? pointer)
    {
        _rowDragAnimationTimer?.Stop();
        if (_rowDragAnimationTimer is not null)
            _rowDragAnimationTimer.Tick -= OnRowDragAnimationTick;
        _rowSlideAnimations.Clear();
        _rowSlideCurrent.Clear();
        _dragPreviewAnimation = null;
        _dragPreviewVisualY = null;

        if (_rowDragFeedback is not null)
        {
            _viewport?.DragFeedbackHost.Children.Remove(_rowDragFeedback);
            _rowDragFeedback = null;
        }

        if (_viewport is not null && ReferenceEquals(pointer?.Captured, _viewport))
            pointer?.Capture(null);

        _draggedRowIndex = -1;
        _draggedRowItem = null;
        _isRowDragging = false;
        _rowDragPosition = default;
        _rowDropIndex = -1;
        _viewport?.InvalidateBodyLayers();
        _viewport?.TemplateLayer.InvalidateArrange();
    }
}
