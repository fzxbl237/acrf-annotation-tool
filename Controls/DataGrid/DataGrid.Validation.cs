using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PatChes.Controls.DataGrid;

public partial class DataGrid
{
    private ValidationHoverCard? _validationCard;

    internal Popup? ValidationCardPopup => _validationCard?.Popup;
    internal DataGridCellPosition? ValidationCardAnchorPosition => _validationCard?.AnchorPosition;

    internal bool IsValidationCardSource(object? source) => _validationCard?.Contains(source) == true;

    internal static string? GetColumnBindingPath(DataGridColumn column) =>
        column is DataGridBoundColumn bound && !string.IsNullOrEmpty(bound.BindingPath)
            ? bound.BindingPath
            : null;

    public DataGridValidationSeverity GetCellValidationSeverity(int rowIndex, int columnIndex)
    {
        var items = GetItemsList();
        if (rowIndex < 0 || rowIndex >= items.Count || columnIndex < 0 || columnIndex >= Columns.Count)
            return DataGridValidationSeverity.None;

        var path = GetColumnBindingPath(Columns[columnIndex]);
        return _visibleRowTracker.GetCellValidation(items[rowIndex], path).MaxSeverity;
    }

    public DataGridValidationSeverity GetCellValidationSeverity(object item, DataGridColumn column) =>
        _visibleRowTracker.GetCellValidation(item, GetColumnBindingPath(column)).MaxSeverity;

    internal bool CanShowValidationCardAt(int rowIndex, int columnIndex)
    {
        if (IsEditingCell(rowIndex, columnIndex) || columnIndex < 0 || columnIndex >= Columns.Count)
            return false;

        var items = GetItemsList();
        if (rowIndex < 0 || rowIndex >= items.Count || items[rowIndex] is not { } item)
            return false;

        var path = GetColumnBindingPath(Columns[columnIndex]);
        return _visibleRowTracker.GetCellValidation(item, path).HasIssues;
    }

    internal bool CanShowValidationCardAt(object item, DataGridColumn column)
    {
        var rowIndex = FindItemIndex(item);
        var colIndex = Columns.IndexOf(column);
        return rowIndex >= 0 && colIndex >= 0 && CanShowValidationCardAt(rowIndex, colIndex);
    }

    public void ShowValidationCard(int rowIndex, int columnIndex, bool immediate = false)
    {
        if (CanShowValidationCardAt(rowIndex, columnIndex))
            (_validationCard ??= new ValidationHoverCard(this)).Show(rowIndex, columnIndex, immediate);
    }

    public void ShowValidationCard(object item, DataGridColumn column, bool immediate = false)
    {
        var rowIndex = FindItemIndex(item);
        var colIndex = Columns.IndexOf(column);
        if (rowIndex >= 0 && colIndex >= 0)
            ShowValidationCard(rowIndex, colIndex, immediate);
    }

    internal void DismissValidationCard() => _validationCard?.Dismiss();

    internal void UpdateGridValidationState()
    {
        var hasError = _visibleRowTracker.HasAnyTrackedError(Columns);

        if (!hasError && ItemsSource is not null)
        {
            var items = GetItemsList();
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i] is not INotifyDataErrorInfo indei || !indei.HasErrors)
                    continue;
                if (_visibleRowTracker.IsTracked(indei))
                    continue;
                if (ItemHasErrorSeverity(indei))
                {
                    hasError = true;
                    break;
                }
            }
        }

        IsValid = !hasError;
    }

    private bool ItemHasErrorSeverity(INotifyDataErrorInfo indei)
    {
        if (!indei.HasErrors)
            return false;

        for (var i = 0; i < Columns.Count; i++)
        {
            var path = GetColumnBindingPath(Columns[i]);
            if (string.IsNullOrWhiteSpace(path))
                continue;
            if (ValidationUtil.HasErrorSeverity(indei.GetErrors(path)))
                return true;
        }

        return false;
    }

    // One popup and two reusable timers per grid, anchored on virtual (RowIndex, ColumnIndex) via viewport anchor Border.
    private sealed class ValidationHoverCard(DataGrid grid)
    {
        private DispatcherTimer? _openTimer;
        private DispatcherTimer? _closeTimer;
        private DataGridCellPosition? _pending;
        private DataGridCellPosition? _anchor;
        private object? _anchorItem;
        private string? _anchorPath;
        private Border? _surface;
        private TopLevel? _topLevel;
        private IInputElement? _previousFocus;
        private IPointer? _cardPointer;
        private Vector _offset;
        private bool _suppressHoverUntilPointerMove;

        internal Popup? Popup { get; private set; }
        internal DataGridCellPosition? AnchorPosition => _anchor;

        private Vector Offset => grid._viewport?.Offset ?? default;
        private bool HasPointerCapture => Contains(_cardPointer?.Captured);

        internal void Show(int rowIndex, int columnIndex, bool immediate)
        {
            DismissIfScrolled();
            var pos = new DataGridCellPosition(rowIndex, columnIndex);
            if (immediate)
            {
                _suppressHoverUntilPointerMove = false;
                CancelOpen();
                Open(pos);
            }
            else if (_suppressHoverUntilPointerMove)
            {
                return;
            }
            else if (_anchor == pos)
            {
                _closeTimer?.Stop();
            }
            else if (!HasPointerCapture)
            {
                _pending = pos;
                _offset = Offset;
                _openTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Input, OnOpenTick);
                _openTimer.Stop();
                _openTimer.Start();
            }
        }

        internal void OnViewportHoverChanged(int prevRow, int prevCol, int nextRow, int nextCol, PointerEventArgs e)
        {
            if (e.Pointer.Type == PointerType.Touch)
                return;

            var hadSuppress = _suppressHoverUntilPointerMove;
            _suppressHoverUntilPointerMove = false;

            if (prevRow != nextRow || prevCol != nextCol)
            {
                var prevPos = prevRow >= 0 && prevCol >= 0 ? new DataGridCellPosition(prevRow, prevCol) : (DataGridCellPosition?)null;
                if (prevPos is not null)
                {
                    if (_pending == prevPos)
                        CancelOpen();
                    if (_anchor == prevPos)
                        ScheduleClose();
                }
            }

            if (nextRow >= 0 && nextCol >= 0 && grid.CanShowValidationCardAt(nextRow, nextCol))
            {
                if (hadSuppress || prevRow != nextRow || prevCol != nextCol)
                    Show(nextRow, nextCol, immediate: false);
            }
        }

        internal void DismissIfScrolled()
        {
            if ((_anchor is not null || _pending is not null) && _offset != Offset)
                Dismiss();
        }

        internal void DismissIfMatchingItem(object item, string? propertyName)
        {
            if (_anchorItem is null || !ReferenceEquals(_anchorItem, item))
                return;
            if (string.IsNullOrWhiteSpace(propertyName) ||
                string.Equals(_anchorPath, propertyName, StringComparison.Ordinal))
            {
                Dismiss();
            }
        }

        internal void Dismiss()
        {
            CancelOpen();
            Close();
        }

        internal bool Contains(object? source) => _surface is { } surface && source is Visual visual &&
            (ReferenceEquals(surface, visual) || surface.IsVisualAncestorOf(visual));

        private void OnOpenTick(object? sender, EventArgs e)
        {
            var pos = _pending;
            CancelOpen();
            if (pos is { } target &&
                grid._viewport?.HoverCell == (target.RowIndex, target.ColumnIndex) &&
                _offset == Offset &&
                !HasPointerCapture)
            {
                Open(target);
            }
        }

        private void CancelOpen()
        {
            _openTimer?.Stop();
            _pending = null;
        }

        private void Open(DataGridCellPosition pos)
        {
            _closeTimer?.Stop();
            if (_anchor == pos)
                return;

            Close();

            var viewport = grid._viewport;
            if (viewport is null || TopLevel.GetTopLevel(viewport) is not { } topLevel)
                return;
            if (!grid.CanShowValidationCardAt(pos.RowIndex, pos.ColumnIndex))
                return;

            var items = grid.GetItemsList();
            var item = items[pos.RowIndex]!;
            var path = GetColumnBindingPath(grid.Columns[pos.ColumnIndex]);
            var summary = grid._visibleRowTracker.GetCellValidation(item, path);
            var surface = DataGridCell.CreateValidationCard(grid, summary.Results, summary.MaxSeverity);
            if (surface is null)
                return;

            Popup ??= new Popup
            {
                Placement = PlacementMode.BottomEdgeAlignedLeft,
                VerticalOffset = 4,
                IsLightDismissEnabled = false,
            };

            var anchorControl = viewport.PositionAnchorAtCell(pos.RowIndex, pos.ColumnIndex);

            _anchor = pos;
            _anchorItem = item;
            _anchorPath = path;
            _surface = surface;
            _offset = Offset;
            _topLevel = topLevel;
            _previousFocus = topLevel.FocusManager?.GetFocusedElement();

            surface.PointerEntered += OnCardEntered;
            surface.PointerExited += OnCardExited;
            surface.AddHandler(PointerPressedEvent, OnCardPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            surface.AddHandler(PointerCaptureLostEvent, OnCardCaptureLost, RoutingStrategies.Direct, handledEventsToo: true);
            surface.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            topLevel.AddHandler(PointerPressedEvent, OnOutsidePressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            topLevel.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            if (topLevel is Window window)
                window.Deactivated += OnWindowDeactivated;

            Popup.PlacementTarget = anchorControl;
            Popup.Child = surface;
            ((ISetLogicalParent)Popup).SetParent(grid);
            Popup.IsOpen = true;
        }

        private void OnCardEntered(object? sender, PointerEventArgs e)
        {
            CancelOpen();
            _closeTimer?.Stop();
        }

        private void OnCardExited(object? sender, PointerEventArgs e) => ScheduleClose();

        private void OnCardPressed(object? sender, PointerPressedEventArgs e) => _cardPointer = e.Pointer;

        private void OnCardCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (!ReferenceEquals(e.Pointer, _cardPointer) || HasPointerCapture)
                return;

            _cardPointer = null;
            if (e.Pointer.Type != PointerType.Touch)
                ScheduleClose();
        }

        private void ScheduleClose()
        {
            _closeTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(220), DispatcherPriority.Input, OnCloseTick);
            _closeTimer.Stop();
            _closeTimer.Start();
        }

        private void OnCloseTick(object? sender, EventArgs e)
        {
            _closeTimer!.Stop();
            if (HasPointerCapture ||
                (_anchor is { } anchor && grid._viewport?.HoverCell == (anchor.RowIndex, anchor.ColumnIndex)) ||
                _surface is not { IsPointerOver: false } surface)
            {
                return;
            }

            var previousFocus = surface.IsKeyboardFocusWithin ? _previousFocus : null;
            Close();
            previousFocus?.Focus();
        }

        private void OnOutsidePressed(object? sender, PointerPressedEventArgs e)
        {
            if (!Contains(e.Source))
                Dismiss();
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || _surface is not { } surface)
                return;

            var cardHasFocus = surface.IsKeyboardFocusWithin;
            var previousFocus = cardHasFocus ? _previousFocus : null;
            var shouldHandle = cardHasFocus || (!grid.IsEditing && grid.IsGridClipboardSource(e.Source));
            _suppressHoverUntilPointerMove = true;
            Dismiss();
            previousFocus?.Focus();
            if (shouldHandle)
                e.Handled = true;
        }

        private void OnWindowDeactivated(object? sender, EventArgs e) => Dismiss();

        private void Close()
        {
            _closeTimer?.Stop();
            if (_surface is not { } surface || _topLevel is not { } topLevel || Popup is not { } popup)
                return;

            _anchor = null;
            _anchorItem = null;
            _anchorPath = null;
            _surface = null;
            _topLevel = null;
            _previousFocus = null;
            _cardPointer = null;

            surface.PointerEntered -= OnCardEntered;
            surface.PointerExited -= OnCardExited;
            surface.RemoveHandler(PointerPressedEvent, OnCardPressed);
            surface.RemoveHandler(PointerCaptureLostEvent, OnCardCaptureLost);
            surface.RemoveHandler(KeyDownEvent, OnKeyDown);
            topLevel.RemoveHandler(PointerPressedEvent, OnOutsidePressed);
            topLevel.RemoveHandler(KeyDownEvent, OnKeyDown);
            if (topLevel is Window window)
                window.Deactivated -= OnWindowDeactivated;

            popup.IsOpen = false;
            popup.Child = null;
            popup.PlacementTarget = null;
            ((ISetLogicalParent)popup).SetParent(null);
            grid._viewport?.HideAnchor();
        }
    }
}
