using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using PatChes.Controls.DataGrid.Searching;
using AtomButton = AtomUI.Desktop.Controls.Button;
using AtomEmpty = AtomUI.Desktop.Controls.Empty;
using AtomIconButton = AtomUI.Desktop.Controls.IconButton;

namespace PatChes.Controls.DataGrid;

public enum DataGridGridLinesVisibility
{
    None,
    Horizontal,
    Vertical,
    Both
}

public enum DataGridSelectionUnit
{
    FullRow,
    Cell
}

public enum DataGridSelectionMode
{
    Single,
    Extended
}

public enum DataGridEditAction { Commit, Cancel }

public sealed class DataGridColumnEventArgs : EventArgs
{
    public DataGridColumn Column { get; }
    public DataGridColumnEventArgs(DataGridColumn c) => Column = c;
}

public sealed class DataGridPreparingCellForEditEventArgs : RoutedEventArgs
{
    public DataGridColumn Column { get; }
    public DataGridRow Row { get; }
    public object? Item => Row.DataContext;
    public int RowIndex => Row.Index;
    public RoutedEventArgs EditingEventArgs { get; }
    public Control EditingElement { get; }

    public DataGridPreparingCellForEditEventArgs(
        DataGridColumn column,
        DataGridRow row,
        RoutedEventArgs editingEventArgs,
        Control editingElement,
        RoutedEvent? routedEvent = null,
        object? source = null)
        : base(routedEvent, source)
    {
        Column = column;
        Row = row;
        EditingEventArgs = editingEventArgs;
        EditingElement = editingElement;
    }
}

public sealed class DataGridCellEditEndingEventArgs : EventArgs
{
    public DataGridCell Cell { get; }
    public DataGridColumn? Column { get; }
    public DataGridEditAction EditAction { get; }
    public bool Cancel { get; set; }

    public DataGridCellEditEndingEventArgs(DataGridCell cell, DataGridColumn? column, DataGridEditAction action)
    {
        Cell = cell;
        Column = column;
        EditAction = action;
    }
}

public sealed class DataGridRowReorderedEventArgs : EventArgs
{
    public object? Item { get; }
    public int OldIndex { get; }
    public int NewIndex { get; }
    public bool WasAppliedToItemsSource { get; }

    public DataGridRowReorderedEventArgs(object? item, int oldIndex, int newIndex, bool wasAppliedToItemsSource)
    {
        Item = item;
        OldIndex = oldIndex;
        NewIndex = newIndex;
        WasAppliedToItemsSource = wasAppliedToItemsSource;
    }
}

public sealed class DataGridRowContextRequestedEventArgs : EventArgs
{
    public int RowIndex { get; }
    public object Item { get; }
    public Control PlacementTarget { get; }
    public ContextRequestedEventArgs OriginalEvent { get; }
    public bool Handled { get; set; }

    public DataGridRowContextRequestedEventArgs(
        int rowIndex,
        object item,
        Control placementTarget,
        ContextRequestedEventArgs originalEvent)
    {
        RowIndex = rowIndex;
        Item = item;
        PlacementTarget = placementTarget;
        OriginalEvent = originalEvent;
    }
}

/// <summary>
/// High-performance virtualized DataGrid using Arc-style self-drawn body layers (LeftPinned / Scrollable / RightPinned),
/// two-generation <see cref="DataGridTextCache"/>, pooled <see cref="DataGridTemplateLayer"/> for CellTemplate columns,
/// single-editor <see cref="DataGridEditorLayer"/>, virtualized headers, and visible-row-only reactive tracking.
/// </summary>
public partial class DataGrid : TemplatedControl
{
    private const double RowDragHandleWidth = 36d;

    private readonly DataGridValueAccessor _valueAccessor = new();
    private readonly DataGridVisibleRowTracker _visibleRowTracker = new();
    private DataGridFloatingBarManager? _floatingBarManager;
    private DataGridCellTooltipManager? _tooltipManager;
    private DataGridLayout _layout = DataGridLayout.Empty;
    private int _layoutVersion;

    private ScrollViewer? _scrollViewer;
    private DataGridViewport? _viewport;
    private DataGridColumnHeadersPresenter? _headersPresenter;
    private Border? _headerClipper;
    private Border? _tableBorder;
    private Grid? _tableGrid;
    private Border? _statusBarBorder;
    private TextBlock? _statusBar;
    private AtomEmpty? _emptyState;
    private AtomButton? _emptyClearButton;
    private AtomIconButton? _errorFilterButton;
    private ErrorFilterIcon? _errorFilterIcon;
    private bool _showErrorsOnly;
    private bool _errorFilterRefreshQueued;
    private readonly HashSet<INotifyDataErrorInfo> _errorFilterItems = new(ReferenceEqualityComparer.Instance);
    private bool _templateApplied;
    private double _detachedHorizontalOffset;
    private double _detachedVerticalOffset;
    private TopLevel? _attachedTopLevel;

    private bool _itemsDirty = true;
    private List<object>? _cachedItems;
    private Dictionary<object, int>? _itemIndexMap;
    private INotifyCollectionChanged? _subscribedSource;
    private bool _collectionRefreshQueued;
    private bool _pendingClearCellSelection;
    private bool _pendingResetScroll;
    private bool _pendingAllReplayingHistory = true;
    private bool _pendingTailAppendOnly;
    private List<object>? _pendingAddedItems;
    private int _refreshDeferDepth;
    private bool _deferredRefreshPending;
    private bool _deferredDataRefresh;
    private bool _deferredClearCellSelection;
    private bool _deferredResetScroll;
    private bool _deferredAllReplayingHistory = true;
    private bool _deferredColumnsRebuild;
    private bool _deferredWidthRefresh;
    private List<object>? _deferredAddedItems;
    private bool _searchRefreshQueued;
    private bool _isValid = true;
    private ContextMenu? _openedRowContextMenu;

    #region StyledProperties & Events

    public static readonly StyledProperty<bool> IsSearchBarVisibleProperty =
        AvaloniaProperty.Register<DataGrid, bool>(nameof(IsSearchBarVisible), true);
    public static readonly StyledProperty<SearchHighlightMode> SearchHighlightModeProperty =
        AvaloniaProperty.Register<DataGrid, SearchHighlightMode>(nameof(SearchHighlightMode), SearchHighlightMode.Cell);
    public static readonly StyledProperty<SearchModel?> SearchModelProperty =
        AvaloniaProperty.Register<DataGrid, SearchModel?>(nameof(SearchModel));
    public static readonly StyledProperty<object?> SearchBarRightContentProperty =
        AvaloniaProperty.Register<DataGrid, object?>(nameof(SearchBarRightContent));
    public static readonly StyledProperty<string?> EmptyMessageProperty =
        AvaloniaProperty.Register<DataGrid, string?>(nameof(EmptyMessage));
    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<DataGrid, IEnumerable?>(nameof(ItemsSource));
    public static readonly StyledProperty<object?> SelectedItemProperty =
        AvaloniaProperty.Register<DataGrid, object?>(nameof(SelectedItem));
    public static readonly StyledProperty<object?> ScrollIntoViewItemProperty =
        AvaloniaProperty.Register<DataGrid, object?>(nameof(ScrollIntoViewItem));
    public static readonly StyledProperty<bool> SelectScrollIntoViewItemProperty =
        AvaloniaProperty.Register<DataGrid, bool>(nameof(SelectScrollIntoViewItem));
    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<DataGrid, int>(nameof(SelectedIndex), -1);
    public static readonly StyledProperty<double> RowHeightProperty =
        AvaloniaProperty.Register<DataGrid, double>(nameof(RowHeight), 28);
    public static readonly StyledProperty<double> ColumnHeaderHeightProperty =
        AvaloniaProperty.Register<DataGrid, double>(nameof(ColumnHeaderHeight), 30);
    public static readonly StyledProperty<IBrush?> HeaderBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(HeaderBackground), DataGridBrushes.Header);
    public static readonly StyledProperty<IBrush?> RowBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(RowBackground), DataGridBrushes.Surface);
    public static readonly StyledProperty<IBrush?> AlternatingRowBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(AlternatingRowBackground), DataGridBrushes.Subtle);
    public static readonly StyledProperty<IBrush?> RowHoverBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(RowHoverBackground), DataGridBrushes.Hover);
    public static readonly StyledProperty<IBrush?> RowSelectedBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(RowSelectedBackground), DataGridBrushes.Selected);
    public static readonly StyledProperty<int> LeftFrozenColumnCountProperty =
        AvaloniaProperty.Register<DataGrid, int>(nameof(LeftFrozenColumnCount), 0);
    public static readonly StyledProperty<int> RightFrozenColumnCountProperty =
        AvaloniaProperty.Register<DataGrid, int>(nameof(RightFrozenColumnCount), 0);
    public static readonly StyledProperty<bool> IsReadOnlyProperty =
        AvaloniaProperty.Register<DataGrid, bool>(nameof(IsReadOnly));
    public static readonly StyledProperty<DataGridGridLinesVisibility> GridLinesVisibilityProperty =
        AvaloniaProperty.Register<DataGrid, DataGridGridLinesVisibility>(nameof(GridLinesVisibility), DataGridGridLinesVisibility.Both);
    public static readonly StyledProperty<bool> CanUserReorderRowsProperty =
        AvaloniaProperty.Register<DataGrid, bool>(nameof(CanUserReorderRows));
    public static readonly StyledProperty<DataGridSelectionUnit> SelectionUnitProperty =
        AvaloniaProperty.Register<DataGrid, DataGridSelectionUnit>(nameof(SelectionUnit), DataGridSelectionUnit.FullRow);
    public static readonly StyledProperty<bool> AreSelectionAnimationsEnabledProperty =
        AvaloniaProperty.Register<DataGrid, bool>(nameof(AreSelectionAnimationsEnabled));
    public static readonly StyledProperty<DataGridSelectionMode> SelectionModeProperty =
        AvaloniaProperty.Register<DataGrid, DataGridSelectionMode>(nameof(SelectionMode), DataGridSelectionMode.Single);
    public static readonly StyledProperty<IDataTemplate?> RowDragFeedbackTemplateProperty =
        AvaloniaProperty.Register<DataGrid, IDataTemplate?>(nameof(RowDragFeedbackTemplate));
    public static readonly StyledProperty<ContextMenu?> RowContextMenuProperty =
        AvaloniaProperty.Register<DataGrid, ContextMenu?>(nameof(RowContextMenu));

    public static readonly RoutedEvent<DataGridPreparingCellForEditEventArgs> PreparingCellForEditEvent =
        RoutedEvent.Register<DataGrid, DataGridPreparingCellForEditEventArgs>(
            nameof(PreparingCellForEdit), RoutingStrategies.Bubble);

    public bool IsSearchBarVisible { get => GetValue(IsSearchBarVisibleProperty); set => SetValue(IsSearchBarVisibleProperty, value); }
    public SearchHighlightMode SearchHighlightMode { get => GetValue(SearchHighlightModeProperty); set => SetValue(SearchHighlightModeProperty, value); }
    public SearchModel? SearchModel { get => GetValue(SearchModelProperty); set => SetValue(SearchModelProperty, value); }
    public object? SearchBarRightContent { get => GetValue(SearchBarRightContentProperty); set => SetValue(SearchBarRightContentProperty, value); }
    public string? EmptyMessage { get => GetValue(EmptyMessageProperty); set => SetValue(EmptyMessageProperty, value); }
    public IEnumerable? ItemsSource { get => GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public object? SelectedItem { get => GetValue(SelectedItemProperty); set => SetValue(SelectedItemProperty, value); }
    public object? ScrollIntoViewItem { get => GetValue(ScrollIntoViewItemProperty); set => SetValue(ScrollIntoViewItemProperty, value); }
    public bool SelectScrollIntoViewItem { get => GetValue(SelectScrollIntoViewItemProperty); set => SetValue(SelectScrollIntoViewItemProperty, value); }
    public int SelectedIndex { get => GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }
    public double RowHeight { get => GetValue(RowHeightProperty); set => SetValue(RowHeightProperty, value); }
    public double ColumnHeaderHeight { get => GetValue(ColumnHeaderHeightProperty); set => SetValue(ColumnHeaderHeightProperty, value); }
    public IBrush? HeaderBackground { get => GetValue(HeaderBackgroundProperty); set => SetValue(HeaderBackgroundProperty, value); }
    public IBrush? RowBackground { get => GetValue(RowBackgroundProperty); set => SetValue(RowBackgroundProperty, value); }
    public IBrush? AlternatingRowBackground { get => GetValue(AlternatingRowBackgroundProperty); set => SetValue(AlternatingRowBackgroundProperty, value); }
    public IBrush? RowHoverBackground { get => GetValue(RowHoverBackgroundProperty); set => SetValue(RowHoverBackgroundProperty, value); }
    public IBrush? RowSelectedBackground { get => GetValue(RowSelectedBackgroundProperty); set => SetValue(RowSelectedBackgroundProperty, value); }
    public int LeftFrozenColumnCount { get => GetValue(LeftFrozenColumnCountProperty); set => SetValue(LeftFrozenColumnCountProperty, value); }
    public int RightFrozenColumnCount { get => GetValue(RightFrozenColumnCountProperty); set => SetValue(RightFrozenColumnCountProperty, value); }
    public bool IsReadOnly { get => GetValue(IsReadOnlyProperty); set => SetValue(IsReadOnlyProperty, value); }
    public DataGridGridLinesVisibility GridLinesVisibility { get => GetValue(GridLinesVisibilityProperty); set => SetValue(GridLinesVisibilityProperty, value); }
    public bool CanUserReorderRows { get => GetValue(CanUserReorderRowsProperty); set => SetValue(CanUserReorderRowsProperty, value); }
    public DataGridSelectionUnit SelectionUnit { get => GetValue(SelectionUnitProperty); set => SetValue(SelectionUnitProperty, value); }
    public bool AreSelectionAnimationsEnabled { get => GetValue(AreSelectionAnimationsEnabledProperty); set => SetValue(AreSelectionAnimationsEnabledProperty, value); }
    public DataGridSelectionMode SelectionMode { get => GetValue(SelectionModeProperty); set => SetValue(SelectionModeProperty, value); }
    public IDataTemplate? RowDragFeedbackTemplate { get => GetValue(RowDragFeedbackTemplateProperty); set => SetValue(RowDragFeedbackTemplateProperty, value); }
    public ContextMenu? RowContextMenu { get => GetValue(RowContextMenuProperty); set => SetValue(RowContextMenuProperty, value); }

    public ObservableCollection<DataGridColumn> Columns { get; } = new();

    public event EventHandler<DataGridColumnEventArgs>? ColumnHeaderClick;
    public event EventHandler? SelectionChanged;
    public event EventHandler? SelectedCellsChanged;
    public event EventHandler<DataGridPreparingCellForEditEventArgs> PreparingCellForEdit
    {
        add => AddHandler(PreparingCellForEditEvent, value);
        remove => RemoveHandler(PreparingCellForEditEvent, value);
    }
    public event EventHandler<DataGridCellEditEndingEventArgs>? CellEditEnding;
    public event EventHandler<DataGridRowReorderedEventArgs>? RowReordered;
    public event EventHandler<DataGridRowContextRequestedEventArgs>? RowContextRequested;

    #endregion

    #region Internal Accessors & Properties

    internal DataGridLayout CurrentLayout => _layout;
    internal int LayoutVersion => _layoutVersion;
    internal DataGridViewport? Viewport => _viewport;
    internal DataGridValueAccessor ValueAccessor => _valueAccessor;
    internal DataGridVisibleRowTracker VisibleRowTracker => _visibleRowTracker;
    internal DataGridColumnHeadersPresenter? HeadersPresenter => _headersPresenter;
    internal double HorizontalOffset => _viewport?.Offset.X ?? _detachedHorizontalOffset;
    internal double VerticalOffset => _viewport?.Offset.Y ?? _detachedVerticalOffset;
    internal double RowDragHandleOffset => CanUserReorderRows ? RowDragHandleWidth : 0d;
    internal double GridLineThickness => DataGridHairline.GetThickness(this);
    internal bool ShowsVerticalGridLines => GridLinesVisibility is DataGridGridLinesVisibility.Vertical or DataGridGridLinesVisibility.Both;

    public bool IsValid
    {
        get => _isValid;
        internal set
        {
            _isValid = value;
            PseudoClasses.Set(":invalid", !value);
        }
    }

    protected override Type StyleKeyOverride => typeof(DataGrid);

    private Thickness EffectiveTableBorderThickness =>
        IsSet(BorderThicknessProperty) ? BorderThickness : new Thickness(GridLineThickness);

    static DataGrid()
    {
        BorderThicknessProperty.OverrideDefaultValue<DataGrid>(new Thickness(0));
        CornerRadiusProperty.OverrideDefaultValue<DataGrid>(new CornerRadius(0));
        BorderBrushProperty.OverrideDefaultValue<DataGrid>(DataGridBrushes.Divider);
    }

    public DataGrid()
    {
        _selectedItemsView = new ReadOnlyObservableCollection<object>(_selectedItemsCollection);
        Columns.CollectionChanged += OnColumnsChanged;
        _visibleRowTracker.VisualInvalidated += OnVisibleRowVisualInvalidated;
        _visibleRowTracker.ValidationUpdated += OnVisibleRowValidationUpdated;
        AddHandler(InputElement.KeyDownEvent, OnKeyDownRouted, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    #endregion

    #region Error Row Filter

    private void ToggleErrorFilter()
    {
        EndEditBeforeLayoutChange();
        _showErrorsOnly = !_showErrorsOnly;
        if (_errorFilterIcon is not null)
            _errorFilterIcon.IsActive = _showErrorsOnly;
        if (_errorFilterButton is not null)
        {
            var tip = _showErrorsOnly ? "取消错误行筛选" : "仅显示有错误的行";
            AtomUI.Desktop.Controls.ToolTip.SetTip(_errorFilterButton, tip);
            Avalonia.Automation.AutomationProperties.SetName(_errorFilterButton, tip);
        }
        SyncErrorFilterSubscriptions();
        RefreshAfterFilterChange();
    }

    private bool HasRowError(object item)
    {
        if (item is not INotifyDataErrorInfo errors || !errors.HasErrors)
            return false;
        if (ValidationUtil.HasErrorSeverity(errors.GetErrors(null)))
            return true;
        for (var i = 0; i < Columns.Count; i++)
        {
            var path = GetColumnBindingPath(Columns[i]);
            if (string.IsNullOrWhiteSpace(path))
                continue;
            if (ValidationUtil.HasErrorSeverity(errors.GetErrors(path)))
                return true;
        }
        return false;
    }

    private void SyncErrorFilterSubscriptions()
    {
        var items = _showErrorsOnly && TopLevel.GetTopLevel(this) is not null && ItemsSource is not null
            ? new HashSet<INotifyDataErrorInfo>(ItemsSource.OfType<INotifyDataErrorInfo>(), ReferenceEqualityComparer.Instance)
            : new HashSet<INotifyDataErrorInfo>(ReferenceEqualityComparer.Instance);
        foreach (var item in _errorFilterItems.ToArray())
        {
            if (!items.Contains(item))
            {
                item.ErrorsChanged -= OnErrorFilterItemChanged;
                _errorFilterItems.Remove(item);
            }
        }
        foreach (var item in items)
        {
            if (_errorFilterItems.Add(item))
                item.ErrorsChanged += OnErrorFilterItemChanged;
        }
    }

    private void OnErrorFilterItemChanged(object? sender, DataErrorsChangedEventArgs e)
    {
        if (_errorFilterRefreshQueued)
            return;
        _errorFilterRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _errorFilterRefreshQueued = false;
            if (_showErrorsOnly && TopLevel.GetTopLevel(this) is not null)
                RefreshAfterFilterChange();
        }, DispatcherPriority.Background);
    }

    #endregion

    #region Lifecycle & Visual Tree

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        EnsureDefaultVisualTree();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        EnsureDefaultVisualTree();
        DataGridHairline.AttachScalingListener(this, ref _attachedTopLevel, OnTopLevelScalingChanged);
        RefreshGridLineThickness();
        SubscribeCollectionChanged();
        SyncErrorFilterSubscriptions();
        if (_showErrorsOnly)
            RefreshAfterFilterChange();
        _viewport?.SyncVisibleRows();
        UpdateGridValidationState();
        _viewport?.InvalidateBodyLayers();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _validationCard?.Dismiss();
        _floatingBarManager?.ForceClose();
        _tooltipManager?.Dismiss();
        DataGridHairline.DetachScalingListener(ref _attachedTopLevel, OnTopLevelScalingChanged);
        if (_subscribedSource is not null)
        {
            _subscribedSource.CollectionChanged -= OnItemsSourceCollectionChanged;
            _subscribedSource = null;
        }
        foreach (var item in _errorFilterItems)
            item.ErrorsChanged -= OnErrorFilterItemChanged;
        _errorFilterItems.Clear();
        CancelAllDataSourceRequests();
        _visibleRowTracker.Clear();
        _valueAccessor.ReleaseAll();
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        EnsureDefaultVisualTree();
        return base.MeasureOverride(availableSize);
    }

    private void EnsureDefaultVisualTree()
    {
        if (_templateApplied)
            return;

        _headersPresenter = new DataGridColumnHeadersPresenter { OwningGrid = this };
        var hairline = GridLineThickness;
        _headerClipper = new Border
        {
            ClipToBounds = true,
            BorderBrush = DataGridBrushes.Divider,
            BorderThickness = new Thickness(0, hairline, 0, hairline),
            Background = HeaderBackground,
            ZIndex = 10,
            Child = _headersPresenter,
        };

        _emptyState = BuildEmptyState();
        _viewport = new DataGridViewport(this, _headerClipper, _headersPresenter, _emptyState);

        _scrollViewer = new ScrollViewer
        {
            Content = _viewport,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            AllowAutoHide = false,
            IsScrollChainingEnabled = false,
        };

        _statusBar = new TextBlock
        {
            FontSize = 12,
            Foreground = DataGridBrushes.MutedText,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _statusBarBorder = new Border
        {
            Background = DataGridBrushes.Subtle,
            BorderBrush = DataGridBrushes.Divider,
            BorderThickness = new Thickness(0, hairline, 0, 0),
            Padding = new Thickness(12, 6),
            Child = _statusBar,
        };

        _tableGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            ClipToBounds = true,
        };
        _tableGrid.SizeChanged += (_, _) => UpdateTableClip();

        Grid.SetRow(_scrollViewer, 0);
        _tableGrid.Children.Add(_scrollViewer);

        Grid.SetRow(_statusBarBorder, 1);
        _tableGrid.Children.Add(_statusBarBorder);

        _tableBorder = new Border
        {
            Background = Background ?? DataGridBrushes.Surface,
            BorderBrush = BorderBrush,
            BorderThickness = EffectiveTableBorderThickness,
            CornerRadius = CornerRadius,
            ClipToBounds = true,
            Child = _tableGrid,
        };

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            ClipToBounds = true,
        };

        _searchBarBorder = BuildSearchBar();
        Grid.SetRow(_searchBarBorder, 0);
        root.Children.Add(_searchBarBorder);
        UpdateSearchBarVisibility();

        Grid.SetRow(_tableBorder, 1);
        root.Children.Add(_tableBorder);

        ClipToBounds = true;
        LogicalChildren.Clear();
        VisualChildren.Clear();
        LogicalChildren.Add(root);
        VisualChildren.Add(root);
        SyncColumnLogicalParents();

        _templateApplied = true;
        if (_detachedHorizontalOffset > 0 || _detachedVerticalOffset > 0)
            _viewport.SetOffset(new Vector(_detachedHorizontalOffset, _detachedVerticalOffset));
        _headersPresenter.EnsureFrozenEdgeOverlay();
        RefreshRows();
    }

    private void OnTopLevelScalingChanged(object? sender, EventArgs e) => RefreshGridLineThickness();

    private void RefreshGridLineThickness()
    {
        var hairline = GridLineThickness;
        if (_headerClipper is not null)
            _headerClipper.BorderThickness = new Thickness(0, hairline, 0, hairline);
        if (_statusBarBorder is not null)
            _statusBarBorder.BorderThickness = new Thickness(0, hairline, 0, 0);
        SyncTableBorder();
        _headersPresenter?.SyncSeparators();
        _viewport?.InvalidateBodyLayers();
    }

    private void SyncTableBorder()
    {
        if (_tableBorder is null)
            return;
        _tableBorder.Background = Background ?? DataGridBrushes.Surface;
        _tableBorder.BorderBrush = BorderBrush;
        _tableBorder.BorderThickness = EffectiveTableBorderThickness;
        _tableBorder.CornerRadius = CornerRadius;
        UpdateTableClip();
    }

    private void UpdateTableClip()
    {
        if (_tableGrid is null)
            return;
        var width = _tableGrid.Bounds.Width;
        var height = _tableGrid.Bounds.Height;
        var borderThickness = EffectiveTableBorderThickness;
        var radius = Math.Max(0, CornerRadius.TopLeft - Math.Max(borderThickness.Left, borderThickness.Top));
        if (radius <= 0 || width <= 0 || height <= 0)
        {
            _tableGrid.Clip = null;
            return;
        }
        _tableGrid.Clip = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
    }

    private AtomEmpty BuildEmptyState()
    {
        _emptyClearButton = new AtomButton
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new Avalonia.Controls.Shapes.Path
                    {
                        Data = Geometry.Parse(
                            "M12.531 3H3a1 1 0 0 0-.742 1.67l7.225 7.989A2 2 0 0 1 10 14v6a1 1 0 0 0 .553.895l2 1A1 1 0 0 0 14 21v-7a2 2 0 0 1 .517-1.341l.427-.473 M16.5 3.5l5 5 M21.5 3.5l-5 5"),
                        Stroke = DataGridBrushes.MutedText,
                        StrokeThickness = 1.75,
                        Stretch = Stretch.Uniform,
                        Width = 16,
                        Height = 16,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = "清除筛选",
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
            FontSize = 12,
            Padding = new Thickness(10, 4),
            HorizontalAlignment = HorizontalAlignment.Center,
            IsVisible = false,
        };
        Avalonia.Automation.AutomationProperties.SetName(_emptyClearButton, "清除筛选");
        _emptyClearButton.Click += (_, _) =>
        {
            _searchDebounceTimer?.Stop();
            _pendingSearchQuery = null;
            if (_searchTextBox is not null)
                _searchTextBox.Text = string.Empty;
            _searchModel?.Clear();
            ClearAllFilters();
            if (_showErrorsOnly)
                ToggleErrorFilter();
            FocusGridSurface();
        };

        return new AtomEmpty
        {
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Description = "暂无数据",
            Footer = _emptyClearButton,
        };
    }

    private void UpdateEmptyState()
    {
        if (_emptyState is null)
            return;

        if (IsLoadingInitialData)
        {
            PseudoClasses.Set(":empty", false);
            _emptyState.IsVisible = false;
            return;
        }

        var empty = GetItemCount() == 0;
        PseudoClasses.Set(":empty", empty);
        _emptyState.IsVisible = empty;
        if (!empty)
            return;

        var filtering = _showErrorsOnly || Columns.Any(column => column.IsFiltered) || HasSearchDescriptors();
        _emptyState.Description = filtering ? "没有匹配的行" : EmptyMessage ?? "暂无数据";
        if (_emptyClearButton is not null)
            _emptyClearButton.IsVisible = filtering;
    }

    private void UpdateStatusBar()
    {
        UpdateEmptyState();
        if (_statusBar is null)
            return;

        if (IsLoadingInitialData)
        {
            _statusBar.Text = "加载中...";
            return;
        }

        var total = GetTotalItemCount();
        var filtered = GetItemCount();
        _statusBar.Text = total == filtered
            ? $"共 {total} 行"
            : $"共 {filtered} 行（筛选自 {total} 行）";
    }

    #endregion

    #region Layout, Columns, & Surface Helpers

    internal DataGridLayout RebuildLayout(double viewportWidth, double layoutScale)
    {
        _layout = DataGridLayout.Compute(
            Columns,
            LeftFrozenColumnCount,
            RightFrozenColumnCount,
            RowDragHandleOffset,
            viewportWidth,
            layoutScale);
        return _layout;
    }

    internal IBrush GetRowSurfaceBrush(bool isRowSelected, bool isPointerOver)
    {
        if (isRowSelected)
            return RowSelectedBackground ?? DataGridBrushes.Selected;
        if (isPointerOver && RowHoverBackground is { } hover)
            return hover;
        return RowBackground ?? (isPointerOver ? Brushes.Transparent : DataGridBrushes.Surface);
    }

    internal string GetCellDisplayText(DataGridColumn column, object item) =>
        _valueAccessor.ReadText(column, item);

    internal double GetLeftFrozenWidth() => _layout.LeftFrozenWidth;
    internal double GetRightFrozenWidth() => _layout.RightFrozenWidth;

    internal bool IsColumnFrozen(int columnIndex) =>
        columnIndex < Math.Min(LeftFrozenColumnCount, Columns.Count)
        || columnIndex >= Columns.Count - Math.Min(RightFrozenColumnCount, Math.Max(0, Columns.Count - LeftFrozenColumnCount));

    internal void InvalidateCellOutline() => _viewport?.SelectionOverlay.InvalidateVisual();

    internal void SetHorizontalOffset(double offset)
    {
        var clamped = Math.Max(0d, offset);
        _detachedHorizontalOffset = clamped;
        EnsureLayoutForDirectScroll();
        _viewport?.SetHorizontalOffset(clamped);
    }

    internal void SetVerticalOffset(double offset)
    {
        var clamped = Math.Max(0d, offset);
        _detachedVerticalOffset = clamped;
        EnsureLayoutForDirectScroll();
        _viewport?.SetVerticalOffset(clamped);
    }

    private void EnsureLayoutForDirectScroll()
    {
        if (_viewport is not null && _layout.ColumnCount != Columns.Count)
        {
            var width = _viewport.Bounds.Width > 0 ? _viewport.Bounds.Width : Bounds.Width;
            RebuildLayout(width, LayoutHelper.GetLayoutScale(this));
        }
    }

    internal void OnViewportScrolled(bool horizontal)
    {
        _validationCard?.DismissIfScrolled();
        _floatingBarManager?.ForceClose();
        _tooltipManager?.Dismiss();
    }

    internal void OnViewportHoverChanged(int prevRow, int prevCol, int nextRow, int nextCol, PointerEventArgs e)
    {
        if (_validationCard is not null || (nextRow >= 0 && nextCol >= 0 && CanShowValidationCardAt(nextRow, nextCol)))
            (_validationCard ??= new ValidationHoverCard(this)).OnViewportHoverChanged(prevRow, prevCol, nextRow, nextCol, e);
        (_floatingBarManager ??= new DataGridFloatingBarManager(this)).OnHoverChanged(nextRow, nextCol);
        (_tooltipManager ??= new DataGridCellTooltipManager(this)).OnHoverChanged(nextRow, nextCol);
    }

    internal void HandleRowContextRequested(int rowIndex, ContextRequestedEventArgs e)
    {
        var itemCount = GetItemCount();
        if (rowIndex < 0 || rowIndex >= itemCount || GetRowItemAt(rowIndex) is not { } item || _viewport is null)
            return;

        if (RowContextRequested is not null)
        {
            var args = new DataGridRowContextRequestedEventArgs(rowIndex, item, _viewport, e);
            RowContextRequested.Invoke(this, args);
            if (args.Handled)
            {
                e.Handled = true;
                return;
            }
        }

        if (RowContextMenu is { } menu)
        {
            if (_openedRowContextMenu is not null && !ReferenceEquals(_openedRowContextMenu, menu))
                _openedRowContextMenu.Close();

            menu.DataContext = item;
            menu.Placement = e.TryGetPosition(null, out _) ? PlacementMode.Pointer : PlacementMode.Bottom;
            menu.Closed -= OnRowContextMenuClosed;
            menu.Closed += OnRowContextMenuClosed;
            _openedRowContextMenu = menu;
            menu.Open(_viewport);
            e.Handled = true;
        }
    }

    private void OnRowContextMenuClosed(object? sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu)
        {
            menu.Closed -= OnRowContextMenuClosed;
            menu.ClearValue(DataContextProperty);
            if (ReferenceEquals(_openedRowContextMenu, menu))
                _openedRowContextMenu = null;
        }
    }

    internal void OnColumnHeaderClick(DataGridColumn column) =>
        ColumnHeaderClick?.Invoke(this, new DataGridColumnEventArgs(column));

    internal void OnColumnWidthChanged(DataGridColumn column)
    {
        _layoutVersion++;
        if (_refreshDeferDepth > 0)
        {
            _deferredWidthRefresh = true;
            _deferredRefreshPending = true;
            return;
        }

        _headersPresenter?.RefreshHeaders();
        _viewport?.RefreshLayoutMetrics();
        _viewport?.InvalidateBodyLayers();
        _viewport?.TemplateLayer.InvalidateArrange();
        _viewport?.EditorLayer.InvalidateArrange();
    }

    /// <summary>Maximum number of rows sampled by <see cref="AutoFitColumn(DataGridColumn)"/>.</summary>
    public const int AutoFitSampleLimit = 1000;

    internal int LastAutoFitSampledRowCount { get; private set; }
    internal int LastAutoFitMeasuredUniqueCount { get; private set; }

    public void AutoFitColumns()
    {
        if (Columns.Count == 0)
            return;

        using (DeferRefresh())
        {
            for (var i = 0; i < Columns.Count; i++)
            {
                var column = Columns[i];
                if (column.IsVisible)
                    AutoFitColumn(column);
            }
        }
    }

    public double AutoFitColumn(int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= Columns.Count)
            return 0d;

        return AutoFitColumn(Columns[columnIndex]);
    }

    public double AutoFitColumn(DataGridColumn column)
    {
        ArgumentNullException.ThrowIfNull(column);

        var headerTextWidth = string.IsNullOrEmpty(column.Header)
            ? 0d
            : MeasureSingleLineTextWidth(
                column.Header,
                new Typeface(FontFamily, FontStyle.Normal, FontWeight.SemiBold),
                13d,
                tabularNumbers: false);
        var headerWidth = headerTextWidth +
            DataGridColumnHeader.GetHeaderDecorationsWidth(column) +
            DataGridColumnHeader.HeaderHorizontalPadding +
            10d;

        if (column is DataGridCheckBoxColumn)
        {
            LastAutoFitSampledRowCount = 0;
            LastAutoFitMeasuredUniqueCount = 0;
            var checkWidth = Math.Clamp(Math.Ceiling(Math.Max(40d, headerWidth)), column.GetLayoutMinWidth(), column.MaxWidth);
            column.Width = new GridLength(checkWidth, GridUnitType.Pixel);
            return checkWidth;
        }

        var count = GetItemCount();
        var limit = Math.Min(count, AutoFitSampleLimit);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var fontWeight = column.GetCellFontWeight();
        var fontSize = column.GetCellFontSize();
        var tabular = column.EffectiveTabularNumbers;
        var cellTypeface = new Typeface(FontFamily, FontStyle.Normal, fontWeight);
        var widestText = 0d;
        var hasTrailingIcon = false;
        var sampledRows = 0;

        try
        {
            for (var row = 0; row < limit; row++)
            {
                var item = GetRowItemAt(row);
                if (item is null)
                    continue;

                sampledRows++;
                if (!hasTrailingIcon && column.GetCellTrailingIcon(item) != DataGridCellIconKind.None)
                    hasTrailingIcon = true;

                var text = GetCellDisplayText(column, item);
                if (text.Length > 0 && seen.Add(text))
                {
                    var width = MeasureSingleLineTextWidth(text, cellTypeface, fontSize, tabular);
                    if (width > widestText)
                        widestText = width;
                }
            }
        }
        finally
        {
            _valueAccessor.ReleaseAll();
        }

        LastAutoFitSampledRowCount = sampledRows;
        LastAutoFitMeasuredUniqueCount = seen.Count;

        var contentWidth = column is DataGridTagColumn
            ? widestText + 26d
            : widestText + column.GetCellLeftPadding() + (hasTrailingIcon ? 26d : 12d);

        var fitted = Math.Clamp(
            Math.Ceiling(Math.Max(contentWidth, headerWidth)),
            column.GetLayoutMinWidth(),
            column.MaxWidth);

        column.Width = new GridLength(fitted, GridUnitType.Pixel);
        return fitted;
    }

    private static double MeasureSingleLineTextWidth(string text, Typeface typeface, double fontSize, bool tabularNumbers)
    {
        using var layout = new TextLayout(
            text,
            typeface,
            fontSize,
            Brushes.Black,
            TextAlignment.Left,
            TextWrapping.NoWrap,
            TextTrimming.None,
            textDecorations: null,
            FlowDirection.LeftToRight,
            maxWidth: double.PositiveInfinity,
            maxHeight: double.PositiveInfinity,
            lineHeight: double.NaN,
            letterSpacing: 0,
            maxLines: 1,
            fontFeatures: tabularNumbers ? DataGridTextCache.TabularNumbers : null);
        return layout.WidthIncludingTrailingWhitespace;
    }

    internal void OnColumnVisibilityChanged(DataGridColumn column)
    {
        if (!_templateApplied)
            return;

        _layoutVersion++;
        _headersPresenter?.RefreshHeaders();
        _viewport?.RefreshLayoutMetrics();
        _viewport?.TemplateLayer.InvalidateArrange();
        _viewport?.EditorLayer.InvalidateArrange();
        _viewport?.InvalidateBodyLayers();
    }

    internal void OnColumnHeaderChanged(DataGridColumn column) =>
        _headersPresenter?.SyncHeaderText(column);

    internal void OnColumnBindingChanged(DataGridColumn column)
    {
        _valueAccessor.Clear();
        _visibleRowTracker.BumpAllVersions();
        _viewport?.InvalidateText();
    }

    private void OnColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        CancelEdit();
        ClearHistory();
        _valueAccessor.Clear();
        _layoutVersion++;

        for (var i = 0; i < Columns.Count; i++)
        {
            var col = Columns[i];
            col.Index = i;
            col.DataGridOwner = this;
            if (col.MinimumHeaderWidth <= 0)
            {
                var hasFilter = col.IsFilterable && col is not DataGridCheckBoxColumn;
                col.MinimumHeaderWidth = 28d + (hasFilter ? 30d : 0d);
            }
        }

        SyncColumnLogicalParents();

        if (_refreshDeferDepth > 0)
        {
            _deferredColumnsRebuild = true;
            _deferredRefreshPending = true;
            return;
        }

        if (_templateApplied)
        {
            _headersPresenter?.ClearHeaders();
            _headersPresenter?.RefreshHeaders();
            _viewport?.TemplateLayer.ClearAll();
            _viewport?.InvalidateText();
            _viewport?.RefreshLayoutMetrics();
        }
    }

    private void SyncColumnLogicalParents()
    {
        for (var i = LogicalChildren.Count - 1; i >= 0; i--)
        {
            if (LogicalChildren[i] is DataGridColumn existing && !Columns.Contains(existing))
                LogicalChildren.RemoveAt(i);
        }

        for (var i = 0; i < Columns.Count; i++)
        {
            var col = Columns[i];
            if (!LogicalChildren.Contains(col))
                LogicalChildren.Add(col);
        }
    }

    #endregion

    #region Items Cache, Filtering, & Collection Notifications

    internal IList GetItemsListInternal() => GetItemsList();

    internal int GetItemCount() => DataSource is not null ? Math.Max(0, _dataSourceCount) : GetItemsList().Count;

    internal object? GetRowItemAt(int rowIndex)
    {
        if (DataSource is not null)
            return GetDataSourceItemAt(rowIndex);

        var items = GetItemsListInternal();
        return rowIndex >= 0 && rowIndex < items.Count ? items[rowIndex] : null;
    }

    private int GetTotalItemCount()
    {
        if (DataSource is not null)
            return Math.Max(0, _dataSourceCount);
        if (ItemsSource is null)
            return 0;
        if (ItemsSource is ICollection collection)
            return collection.Count;
        if (ItemsSource is IReadOnlyCollection<object> readOnly)
            return readOnly.Count;
        return ItemsSource.Cast<object>().Count();
    }

    private void InvalidateItemsCache()
    {
        _itemsDirty = true;
        _cachedItems = null;
        _itemIndexMap = null;
        _pendingTailAppendOnly = false;
    }

    private bool HasActiveColumnFilters()
    {
        for (var i = 0; i < Columns.Count; i++)
        {
            if (Columns[i].IsFiltered)
                return true;
        }
        return false;
    }

    private IList GetItemsList()
    {
        if (_itemsDirty)
        {
            if (ItemsSource is null)
            {
                _cachedItems = new List<object>();
            }
            else
            {
                var hasFilters = HasActiveColumnFilters();
                var hasSearch = _searchModel is { Results.Count: > 0 };
                if (hasSearch && _searchMatchedItems.Count == 0)
                    RebuildSearchMatchIndex();

                if (!hasFilters && !hasSearch && !_showErrorsOnly)
                {
                    var capacity = ItemsSource is ICollection col ? col.Count : 0;
                    var list = capacity > 0 ? new List<object>(capacity) : new List<object>();
                    foreach (var item in ItemsSource)
                        list.Add(item!);
                    _cachedItems = list;
                }
                else
                {
                    var source = ItemsSource.Cast<object>();
                    foreach (var col in Columns.Where(c => c.IsFiltered))
                        source = source.Where(item => col.PassesFilter(item));
                    if (_showErrorsOnly)
                        source = source.Where(HasRowError);
                    if (hasSearch)
                    {
                        var matched = _searchMatchedItems;
                        source = source.Where(item => matched.Contains(item));
                    }
                    _cachedItems = source.ToList();
                }
            }
            _itemIndexMap = null;
            _itemsDirty = false;
        }
        return _cachedItems!;
    }

    internal IEnumerable<object> GetFilterContextItems(DataGridColumn currentColumn)
    {
        if (ItemsSource is null)
            return Array.Empty<object>();

        IEnumerable<object> source = ItemsSource.Cast<object>();
        foreach (var column in Columns.Where(column => column != currentColumn && column.IsFiltered))
            source = source.Where(column.PassesFilter);
        if (_showErrorsOnly)
            source = source.Where(HasRowError);

        if (_searchModel is { Results.Count: > 0 })
        {
            if (_searchMatchedItems.Count == 0)
                RebuildSearchMatchIndex();
            var matched = _searchMatchedItems;
            source = source.Where(matched.Contains);
        }

        return source;
    }

    internal void OnFilterChanged(DataGridColumn column) => RefreshAfterFilterChange();

    public void ClearAllFilters()
    {
        var any = false;
        foreach (var column in Columns)
        {
            if (column is not { IsFiltered: true })
                continue;
            column.ResetFilterSilent();
            any = true;
        }

        if (any)
            RefreshAfterFilterChange();
    }

    private void RefreshAfterFilterChange()
    {
        EndEditBeforeLayoutChange();

        _viewport?.SetOffset(default);
        SelectedIndex = -1;
        _selectionAnchorIndex = -1;
        _currentPosition = null;
        ClearSelectedCells();
        _viewport?.SelectionOverlay.Reset();
        InvalidateItemsCache();
        _visibleRowTracker.BumpAllVersions();
        _headersPresenter?.SyncFilterIcons();
        if (IsDataSourceMode)
        {
            ResetDataSourceBlocks(triggerRequest: true);
            _headersPresenter?.RefreshHeaders();
            return;
        }
        UpdateStatusBar();
        _headersPresenter?.RefreshHeaders();
        _viewport?.RefreshLayoutMetrics();
        _viewport?.SyncVisibleRows();
        _viewport?.TemplateLayer.RefreshItems();
        _viewport?.InvalidateBodyLayers();
    }

    public IDisposable DeferRefresh()
    {
        _refreshDeferDepth++;
        return new RefreshDeferScope(this);
    }

    public void BatchUpdate(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        using (DeferRefresh())
            action();
    }

    private sealed class RefreshDeferScope : IDisposable
    {
        private DataGrid? _grid;
        public RefreshDeferScope(DataGrid grid) => _grid = grid;

        public void Dispose()
        {
            var grid = _grid;
            if (grid is null)
                return;
            _grid = null;
            grid.EndDeferRefresh();
        }
    }

    private void EndDeferRefresh()
    {
        if (_refreshDeferDepth <= 0)
            return;

        _refreshDeferDepth--;
        if (_refreshDeferDepth > 0 || !_deferredRefreshPending)
            return;

        var dataRefresh = _deferredDataRefresh;
        var clearCellSelection = _deferredClearCellSelection;
        var resetScroll = _deferredResetScroll;
        var replayingHistory = _deferredAllReplayingHistory;
        var newItems = _deferredAddedItems;
        var columnsRebuild = _deferredColumnsRebuild;
        var widthRefresh = _deferredWidthRefresh;

        _deferredRefreshPending = false;
        _deferredDataRefresh = false;
        _deferredClearCellSelection = false;
        _deferredResetScroll = false;
        _deferredAllReplayingHistory = true;
        _deferredAddedItems = null;
        _deferredColumnsRebuild = false;
        _deferredWidthRefresh = false;

        if (columnsRebuild && _templateApplied)
        {
            _headersPresenter?.ClearHeaders();
            _headersPresenter?.RefreshHeaders();
            _viewport?.TemplateLayer.ClearAll();
            _viewport?.InvalidateText();
            _viewport?.RefreshLayoutMetrics();
        }
        else if (widthRefresh)
        {
            _headersPresenter?.RefreshHeaders();
            _viewport?.RefreshLayoutMetrics();
            _viewport?.InvalidateBodyLayers();
            _viewport?.TemplateLayer.InvalidateArrange();
            _viewport?.EditorLayer.InvalidateArrange();
        }

        if (dataRefresh)
            ExecuteCollectionRefresh(clearCellSelection, resetScroll, replayingHistory, newItems);
    }

    public void RefreshRows()
    {
        if (_refreshDeferDepth > 0)
        {
            _deferredDataRefresh = true;
            _deferredRefreshPending = true;
            return;
        }

        FullRefreshCount++;
        _validationCard?.Dismiss();
        _floatingBarManager?.ForceClose();
        _tooltipManager?.Dismiss();
        SubscribeCollectionChanged();
        SyncErrorFilterSubscriptions();
        ClearSelectedCells();
        _cellSelectionAnchor = null;
        InvalidateItemsCache();
        _visibleRowTracker.BumpAllVersions();
        if (IsDataSourceMode)
        {
            ResetDataSourceBlocks(triggerRequest: true);
            _headersPresenter?.RefreshHeaders();
            return;
        }
        UpdateStatusBar();
        _viewport?.RefreshLayoutMetrics();
        _viewport?.SyncVisibleRows();
        _viewport?.TemplateLayer.RefreshItems();
        _viewport?.InvalidateBodyLayers();
        UpdateGridValidationState();
    }

    private void SubscribeCollectionChanged()
    {
        if (ReferenceEquals(_subscribedSource, ItemsSource))
            return;

        if (_subscribedSource is not null)
        {
            _subscribedSource.CollectionChanged -= OnItemsSourceCollectionChanged;
            _subscribedSource = null;
        }
        if (ItemsSource is INotifyCollectionChanged incc)
        {
            _subscribedSource = incc;
            _subscribedSource.CollectionChanged += OnItemsSourceCollectionChanged;
        }
    }

    private bool TryAppendTailToCache(NotifyCollectionChangedEventArgs e)
    {
        if (_itemsDirty || _cachedItems is null || _showErrorsOnly)
            return false;
        if (e.Action != NotifyCollectionChangedAction.Add || e.NewItems is not { Count: > 0 } added)
            return false;
        if (e.NewStartingIndex != _cachedItems.Count)
            return false;
        if (HasActiveColumnFilters() || _searchMatchedItems.Count > 0 || HasSearchDescriptors())
            return false;
        if (ItemsSource is ICollection sourceCollection && sourceCollection.Count != _cachedItems.Count + added.Count)
            return false;

        for (var i = 0; i < added.Count; i++)
        {
            if (added[i] is null)
                return false;
        }

        for (var i = 0; i < added.Count; i++)
        {
            var item = added[i]!;
            var index = _cachedItems.Count;
            _cachedItems.Add(item);
            _itemIndexMap?.TryAdd(item, index);
        }

        return true;
    }

    private void OnItemsSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_refreshDeferDepth > 0)
        {
            _deferredDataRefresh = true;
            _deferredRefreshPending = true;
            if (!_replayingHistory)
                _deferredAllReplayingHistory = false;
            if (!_replayingHistory && SelectionUnit == DataGridSelectionUnit.Cell && e.Action != NotifyCollectionChangedAction.Add)
                _deferredClearCellSelection = true;

            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                _deferredResetScroll = true;
                _deferredAddedItems = null;
            }
            else if (e.NewItems is { Count: > 0 } && !_deferredResetScroll)
            {
                _deferredAddedItems ??= [];
                foreach (var item in e.NewItems)
                {
                    if (item is not null)
                        _deferredAddedItems.Add(item);
                }
            }
            return;
        }

        if (!_replayingHistory)
            _pendingAllReplayingHistory = false;
        if (!_replayingHistory && SelectionUnit == DataGridSelectionUnit.Cell && e.Action != NotifyCollectionChangedAction.Add)
            _pendingClearCellSelection = true;

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            _pendingResetScroll = true;
            _pendingAddedItems = null;
        }
        else if (e.NewItems is { Count: > 0 } && !_pendingResetScroll)
        {
            _pendingAddedItems ??= [];
            foreach (var item in e.NewItems)
            {
                if (item is not null)
                    _pendingAddedItems.Add(item);
            }
        }

        if (!_collectionRefreshQueued)
        {
            _pendingTailAppendOnly = TryAppendTailToCache(e);
        }
        else if (_pendingTailAppendOnly)
        {
            if (!TryAppendTailToCache(e))
            {
                _pendingTailAppendOnly = false;
                InvalidateItemsCache();
            }
        }

        if (_collectionRefreshQueued)
            return;
        _collectionRefreshQueued = true;

        Dispatcher.UIThread.Post(() =>
        {
            _collectionRefreshQueued = false;
            var clearCellSelection = _pendingClearCellSelection;
            var resetScroll = _pendingResetScroll;
            var replayingHistory = _pendingAllReplayingHistory;
            var newItems = _pendingAddedItems;
            var tailAppendOnly = _pendingTailAppendOnly;

            _pendingClearCellSelection = false;
            _pendingResetScroll = false;
            _pendingAllReplayingHistory = true;
            _pendingAddedItems = null;
            _pendingTailAppendOnly = false;

            if (tailAppendOnly &&
                !clearCellSelection &&
                !resetScroll &&
                !_showErrorsOnly &&
                !_itemsDirty &&
                _cachedItems is not null &&
                !HasActiveColumnFilters() &&
                _searchMatchedItems.Count == 0 &&
                !HasSearchDescriptors() &&
                (ItemsSource is not ICollection sourceCol || sourceCol.Count == _cachedItems.Count))
            {
                ExecuteIncrementalTailAppendRefresh(replayingHistory, newItems);
                return;
            }

            ExecuteCollectionRefresh(clearCellSelection, resetScroll, replayingHistory, newItems);
        });
    }

    private void ExecuteIncrementalTailAppendRefresh(bool replayingHistory, List<object>? newItems)
    {
        IncrementalAppendCount++;
        SyncErrorFilterSubscriptions();
        UpdateStatusBar();
        _viewport?.RefreshLayoutMetrics();
        _viewport?.SyncVisibleRows();
        _viewport?.TemplateLayer.RefreshItems();
        _viewport?.InvalidateBodyLayers();
        UpdateGridValidationState();

        if (!replayingHistory)
        {
            ScrollToFirstSelectedItem(newItems);
            ScrollIntoView(ScrollIntoViewItem);
        }
    }

    private void ExecuteCollectionRefresh(
        bool clearCellSelection,
        bool resetScroll,
        bool replayingHistory,
        List<object>? newItems)
    {
        FullRefreshCount++;
        SubscribeCollectionChanged();
        SyncErrorFilterSubscriptions();

        if (clearCellSelection)
        {
            CancelEdit();
            _currentPosition = null;
            ClearSelectedCells();
            _cellSelectionAnchor = null;
            SelectedIndex = -1;
            SelectedItem = null;
        }

        PruneSelectedItems();
        InvalidateItemsCache();
        _visibleRowTracker.BumpAllVersions();
        UpdateStatusBar();
        _viewport?.RefreshLayoutMetrics();
        _viewport?.SyncVisibleRows();
        _viewport?.TemplateLayer.RefreshItems();
        _viewport?.InvalidateBodyLayers();
        UpdateGridValidationState();

        if (!replayingHistory)
        {
            ScrollToFirstSelectedItem(newItems ?? (resetScroll ? GetItemsList().Cast<object>() : null));
            ScrollIntoView(ScrollIntoViewItem);
        }

        if (_searchRefreshQueued || _searchAdapter is null)
            return;
        _searchRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _searchRefreshQueued = false;
            if (!HasSearchDescriptors())
                return;
            _searchAdapter?.RefreshResults();
        }, DispatcherPriority.Background);
    }

    private void OnVisibleRowVisualInvalidated()
    {
        _viewport?.InvalidateBodyLayers();
        _viewport?.TemplateLayer.InvalidateArrange();
    }

    private void OnVisibleRowValidationUpdated(object item, string? propertyName)
    {
        _validationCard?.DismissIfMatchingItem(item, propertyName);
        UpdateGridValidationState();
    }

    private int FindItemIndex(object rowModel)
    {
        if (IsDataSourceMode)
            return FindDataSourceItemIndex(rowModel);

        var items = GetItemsList();
        if (items.Count == 0)
            return -1;

        if (_itemIndexMap is null)
        {
            var map = new Dictionary<object, int>(items.Count, ReferenceEqualityComparer.Instance);
            for (var index = 0; index < items.Count; index++)
            {
                if (items[index] is { } item)
                    map.TryAdd(item, index);
            }
            _itemIndexMap = map;
        }

        return _itemIndexMap.TryGetValue(rowModel, out var found) ? found : -1;
    }

    #endregion

    #region Property Changes

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == DataSourceProperty)
        {
            OnDataSourcePropertyChanged();
        }
        else if (change.Property == ItemsSourceProperty)
        {
            CancelEdit();
            ClearHistory();
            _validationCard?.Dismiss();
            _floatingBarManager?.ForceClose();
            _tooltipManager?.Dismiss();
            _viewport?.SelectionOverlay.Reset();
            _visibleRowTracker.Clear();
            _selectedItems.Clear();
            _selectedItemsCollection.Clear();
            _currentPosition = null;
            _viewport?.SetVerticalOffset(0d);
            InvalidateItemsCache();
            UpdateStatusBar();
            RefreshRows();
            ScrollToFirstSelectedItem(GetItemsList().Cast<object>());
            ScrollIntoView(ScrollIntoViewItem);
        }
        else if (change.Property == EmptyMessageProperty)
        {
            UpdateEmptyState();
        }
        else if (change.Property == UndoLimitProperty)
        {
            TrimHistory();
        }
        else if (change.Property == IsReadOnlyProperty)
        {
            UpdateUndoState();
        }
        else if (change.Property == ScrollIntoViewItemProperty)
        {
            ScrollIntoView(ScrollIntoViewItem);
        }
        else if (change.Property == SearchModelProperty)
        {
            _usesExternalSearchModel = SearchModel is not null;
            AttachSearchModel(SearchModel ?? new SearchModel { HighlightMode = SearchHighlightMode });
            _searchAdapter?.RefreshResults();
        }
        else if (change.Property == IsSearchBarVisibleProperty)
        {
            UpdateSearchBarVisibility();
        }
        else if (change.Property == SelectionUnitProperty)
        {
            ClearSelectedCells();
            _cellSelectionAnchor = null;
            _viewport?.InvalidateBodyLayers();
        }
        else if (change.Property == AreSelectionAnimationsEnabledProperty)
        {
            _viewport?.SelectionOverlay.ResetSelectionMotion();
        }
        else if (change.Property == SelectionModeProperty)
        {
            _cellSelectionAnchor = null;
            InvalidateCellOutline();
        }
        else if (change.Property == SelectedIndexProperty)
        {
            _viewport?.InvalidateBodyLayers();
        }
        else if (change.Property == GridLinesVisibilityProperty)
        {
            _headersPresenter?.SyncSeparators();
            _viewport?.InvalidateBodyLayers();
        }
        else if (change.Property == CanUserReorderRowsProperty)
        {
            OnCanUserReorderRowsChanged();
        }
        else if (change.Property == LeftFrozenColumnCountProperty
                 || change.Property == RightFrozenColumnCountProperty
                 || change.Property == RowHeightProperty
                 || change.Property == ColumnHeaderHeightProperty)
        {
            _layoutVersion++;
            _headersPresenter?.RefreshHeaders();
            _viewport?.RefreshLayoutMetrics();
        }
        else if (change.Property == BorderBrushProperty
                 || change.Property == BorderThicknessProperty
                 || change.Property == CornerRadiusProperty
                 || change.Property == BackgroundProperty)
        {
            SyncTableBorder();
        }
        else if (change.Property == HeaderBackgroundProperty)
        {
            var headerBg = HeaderBackground ?? DataGridBrushes.Header;
            if (_headerClipper is not null)
                _headerClipper.Background = headerBg;
            _headersPresenter?.UpdateBackground(headerBg);
        }
    }

    private void OnCanUserReorderRowsChanged()
    {
        if (!_templateApplied)
            return;

        if (!CanUserReorderRows && IsRowDragActive)
            ResetRowDrag(null);

        _layoutVersion++;
        _headersPresenter?.RefreshHeaders();
        _viewport?.RefreshLayoutMetrics();
        _viewport?.InvalidateBodyLayers();
    }

    internal void FocusGridSurface()
    {
        if (_viewport is not null)
            _viewport.Focus();
        else
            Focus();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (FloatingBar.IsPopupSource(e.Source) || IsValidationCardSource(e.Source))
            return;

        base.OnPointerPressed(e);
        if (!e.Handled && !IsEditorOrSearchSource(e.Source))
            FocusGridSurface();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled)
            HandleGridKeyDown(e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (!e.Handled)
            HandleGridTextInput(e);
    }

    #endregion

    #region Public / Internal Query Helpers

    public Rect GetCellViewportRect(int rowIndex, int columnIndex) =>
        _viewport?.GetCellViewportRect(rowIndex, columnIndex) ?? default;

    public Rect GetCellScreenRect(int rowIndex, int columnIndex, Visual relativeTo)
    {
        if (_viewport is null)
            return default;
        var rect = _viewport.GetCellViewportRect(rowIndex, columnIndex);
        if (rect.Width <= 0 && rect.Height <= 0)
            return default;
        var origin = _viewport.TranslatePoint(rect.TopLeft, relativeTo);
        return origin is { } pt ? new Rect(pt, rect.Size) : default;
    }

    internal int VisibleTrackedRowCount => _visibleRowTracker.TrackedCount;

    internal int HostedTemplateControlCount => _viewport?.TemplateLayer.ActiveControlCount ?? 0;

    internal int CachedTextLayoutCount => _viewport?.TotalCachedTextCount ?? 0;

    internal int FullRefreshCount { get; private set; }

    internal int IncrementalAppendCount { get; private set; }

    internal (int FirstRow, int LastRow) VisibleRowWindow => _viewport?.LineWindow() ?? (0, -1);

    internal int FindItemRowIndex(object item) => FindItemIndex(item);

    internal bool TryGetHostedDisplayControl(int rowIndex, int columnIndex, out Control? control)
    {
        if (_viewport is not null)
            return _viewport.TemplateLayer.TryGetHostedControl(rowIndex, columnIndex, out control);
        control = null;
        return false;
    }

    #endregion
}
