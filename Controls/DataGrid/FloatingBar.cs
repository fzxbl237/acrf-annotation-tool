using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Provides a hover-activated floating action bar attached property for a <see cref="DataGridColumn"/>,
/// backed by a single grid-level <see cref="DataGridFloatingBarManager"/> instead of per-cell controls and timers.
/// </summary>
public static class FloatingBar
{
    internal static readonly AttachedProperty<bool> IsPopupElementProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsFloatingBarPopup", typeof(FloatingBar));

    public static readonly AttachedProperty<IDataTemplate?> FloatingBarTemplateProperty =
        AvaloniaProperty.RegisterAttached<DataGridColumn, IDataTemplate?>(
            "FloatingBarTemplate",
            typeof(FloatingBar));

    private static int s_suspendCount;
    private static DataGridFloatingBarManager? s_activeManager;

    public static IDataTemplate? GetFloatingBarTemplate(AvaloniaObject column) =>
        column.GetValue(FloatingBarTemplateProperty);

    public static void SetFloatingBarTemplate(AvaloniaObject column, IDataTemplate? value) =>
        column.SetValue(FloatingBarTemplateProperty, value);

    public static IDisposable Suspend()
    {
        s_suspendCount++;
        s_activeManager?.ForceClose();
        return new SuspendScope();
    }

    internal static bool IsSuspended => s_suspendCount > 0;

    internal static void RegisterActive(DataGridFloatingBarManager manager)
    {
        if (s_activeManager is not null && !ReferenceEquals(s_activeManager, manager))
            s_activeManager.ForceClose();
        s_activeManager = manager;
    }

    internal static void UnregisterActive(DataGridFloatingBarManager manager)
    {
        if (ReferenceEquals(s_activeManager, manager))
            s_activeManager = null;
    }

    private sealed class SuspendScope : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (s_suspendCount > 0)
                s_suspendCount--;
        }
    }

    internal static bool IsPopupSource(object? source)
    {
        var visual = source as Visual;
        while (visual != null)
        {
            if (visual.GetValue(IsPopupElementProperty) ||
                visual is PopupRoot ||
                visual is OverlayPopupHost)
                return true;
            visual = visual.GetVisualParent();
        }

        return false;
    }
}

/// <summary>
/// Singleton floating action bar manager per <see cref="DataGrid"/>.
/// Eliminates per-cell wrapper panels and per-cell <see cref="DispatcherTimer"/> allocations.
/// </summary>
internal sealed class DataGridFloatingBarManager
{
    private const int HideDelayMilliseconds = 250;
    private const int RowOverlapPixels = 6;

    private readonly DataGrid _grid;
    private readonly DispatcherTimer _hideTimer;
    private Popup? _popup;
    private Control? _popupContent;
    private int _rowIndex = -1;
    private int _columnIndex = -1;
    private object? _rowItem;
    private bool _pointerOverCell;
    private bool _pointerOverPopup;
    private bool _suppressReopen;

    public DataGridFloatingBarManager(DataGrid grid)
    {
        _grid = grid;
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HideDelayMilliseconds) };
        _hideTimer.Tick += OnHideTimerTick;
    }

    public void OnHoverChanged(int rowIndex, int columnIndex)
    {
        if (FloatingBar.IsSuspended || _grid.IsEditing || rowIndex < 0 || columnIndex < 0 || columnIndex >= _grid.Columns.Count)
        {
            _pointerOverCell = false;
            _suppressReopen = false;
            ScheduleHide();
            return;
        }

        var column = _grid.Columns[columnIndex];
        var template = FloatingBar.GetFloatingBarTemplate(column);
        if (template is null)
        {
            _pointerOverCell = false;
            _suppressReopen = false;
            ScheduleHide();
            return;
        }

        var items = _grid.GetItemsListInternal();
        if (rowIndex >= items.Count || items[rowIndex] is not { } item)
        {
            _pointerOverCell = false;
            ScheduleHide();
            return;
        }

        if (_rowIndex == rowIndex && _columnIndex == columnIndex && ReferenceEquals(_rowItem, item))
        {
            _pointerOverCell = true;
            _hideTimer.Stop();
            if (!_suppressReopen && _popup is not { IsOpen: true })
                Open(rowIndex, columnIndex, item, template);
            return;
        }

        _suppressReopen = false;
        _pointerOverCell = true;
        _hideTimer.Stop();
        Open(rowIndex, columnIndex, item, template);
    }

    public void ForceClose()
    {
        _hideTimer.Stop();
        _pointerOverCell = false;
        _pointerOverPopup = false;
        ClosePopup();
    }

    private void Open(int rowIndex, int columnIndex, object item, IDataTemplate template)
    {
        if (FloatingBar.IsSuspended || _grid.Viewport is not { } viewport)
            return;

        ClosePopup();

        var content = template.Build(item) as Control;
        if (content is null)
            return;

        content.DataContext = item;
        content.SetValue(FloatingBar.IsPopupElementProperty, true);
        content.PointerEntered += OnPopupPointerEntered;
        content.PointerExited += OnPopupPointerExited;
        content.AddHandler(
            InputElement.PointerReleasedEvent,
            OnPopupContentPointerReleased,
            RoutingStrategies.Bubble,
            handledEventsToo: true);

        var anchor = viewport.PositionAnchorAtCell(rowIndex, columnIndex);
        _popup ??= new Popup
        {
            Placement = PlacementMode.Top,
            VerticalOffset = RowOverlapPixels,
            IsLightDismissEnabled = false,
            ShouldUseOverlayLayer = true,
        };
        _popup.SetValue(FloatingBar.IsPopupElementProperty, true);
        _popup.PointerEntered -= OnPopupPointerEntered;
        _popup.PointerExited -= OnPopupPointerExited;
        _popup.PointerEntered += OnPopupPointerEntered;
        _popup.PointerExited += OnPopupPointerExited;

        _popup.PlacementTarget = anchor;
        _popup.Child = content;
        if (_popup.Parent is null)
            ((ISetLogicalParent)_popup).SetParent(_grid);

        _popupContent = content;
        _rowIndex = rowIndex;
        _columnIndex = columnIndex;
        _rowItem = item;

        FloatingBar.RegisterActive(this);
        _popup.IsOpen = true;
    }

    private void ClosePopup()
    {
        if (_popupContent is not null)
        {
            _popupContent.PointerEntered -= OnPopupPointerEntered;
            _popupContent.PointerExited -= OnPopupPointerExited;
            _popupContent.RemoveHandler(InputElement.PointerReleasedEvent, OnPopupContentPointerReleased);
            _popupContent = null;
        }

        if (_popup is not null)
        {
            _popup.IsOpen = false;
            _popup.Child = null;
            _popup.PlacementTarget = null;
            ((ISetLogicalParent)_popup).SetParent(null);
        }

        _rowIndex = -1;
        _columnIndex = -1;
        _rowItem = null;
        FloatingBar.UnregisterActive(this);
    }

    private void ScheduleHide()
    {
        _hideTimer.Stop();
        if (!_pointerOverCell && !_pointerOverPopup && _popup is { IsOpen: true })
            _hideTimer.Start();
    }

    private void OnHideTimerTick(object? sender, EventArgs e)
    {
        _hideTimer.Stop();
        if (!_pointerOverCell && !_pointerOverPopup)
            ClosePopup();
    }

    private void OnPopupPointerEntered(object? sender, PointerEventArgs e)
    {
        _pointerOverPopup = true;
        _hideTimer.Stop();
    }

    private void OnPopupPointerExited(object? sender, PointerEventArgs e)
    {
        _pointerOverPopup = false;
        Dispatcher.UIThread.Post(ScheduleHide, DispatcherPriority.Input);
    }

    private void OnPopupContentPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.None)
            return;

        _suppressReopen = true;
        ForceClose();
    }
}
