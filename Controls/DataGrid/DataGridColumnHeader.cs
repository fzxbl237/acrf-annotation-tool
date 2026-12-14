using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using AcrfAnnotationTool.Controls;
using AtomButton = AtomUI.Desktop.Controls.Button;
using AtomCheckBox = AtomUI.Desktop.Controls.CheckBox;
using AtomFlyout = AtomUI.Desktop.Controls.Flyout;
using AcrfAnnotationTool.Controls.Menus;

namespace PatChes.Controls.DataGrid;

public class DataGridColumnHeader : Control
{
    public static readonly StyledProperty<DataGridColumn?> OwningColumnProperty =
        AvaloniaProperty.Register<DataGridColumnHeader, DataGridColumn?>(nameof(OwningColumn));
    public static readonly StyledProperty<bool> AreSeparatorsVisibleProperty =
        AvaloniaProperty.Register<DataGridColumnHeader, bool>(nameof(AreSeparatorsVisible), true);

    public DataGridColumn? OwningColumn { get => GetValue(OwningColumnProperty); set => SetValue(OwningColumnProperty, value); }
    public bool AreSeparatorsVisible { get => GetValue(AreSeparatorsVisibleProperty); set => SetValue(AreSeparatorsVisibleProperty, value); }

    private Border? _root;
    private Border? _resizeIndicator;
    private Border? _filterButton;
    private DrawnGeometry? _filterIcon;
    private TextBlock? _headerText;
    private AtomFlyout? _filterFlyout;
    private AtomFlyout? _columnChooserFlyout;
    private DataGridFilterPopup? _filterContent;
    private bool _isResizing;
    private double _resizeStartX;
    private double _resizeStartWidth;
    private bool _isMouseOverFilterButton;

    private const double ResizeRegionWidth = 8;
    private const double IndicatorLineWidth = 2;
    private const double IndicatorLineHeight = 14;
    private const double FilterButtonWidth = 22;
    private const double FilterButtonGap = 6;
    private const double FilterIconSize = 14;
    private const double HeaderTextLeftMargin = 4;
    private const double HeaderTextRightMargin = 4;
    internal const double HeaderHorizontalPadding = HeaderTextLeftMargin + HeaderTextRightMargin;
    private const double MinimumHeaderTextWidth = 20;

    private const string FunnelGeometry =
        "M320 352h400l2.88 0.256A16 16 0 0 1 720 384H320a16 16 0 0 1-2.88-31.744L320 352z " +
        "M592 608h-160l-2.88 0.256a16 16 0 0 0 2.88 31.744h160l2.88-0.256A16 16 0 0 0 592 608z " +
        "M368 480h288a16 16 0 0 1 2.88 31.744L656 512h-288a16 16 0 0 1-2.88-31.744L368 480z";

    private const string FunnelWithDotGeometry =
        "M320 352h400l2.88 0.256A16 16 0 0 1 720 384H320a16 16 0 0 1-2.88-31.744L320 352z " +
        "M592 608h-160l-2.88 0.256a16 16 0 0 0 2.88 31.744h160l2.88-0.256A16 16 0 0 0 592 608z " +
        "M368 480h288a16 16 0 0 1 2.88 31.744L656 512h-288a16 16 0 0 1-2.88-31.744L368 480z " +
        "M832 288a96 96 0 1 1-192 0 96 96 0 0 1 192 0z";

    private static readonly IBrush FilterBgHover = DataGridBrushes.Pressed;
    private static readonly IBrush FilterBgDefault = new SolidColorBrush(Colors.Transparent);
    private static readonly IBrush FilterIconDefaultBrush = DataGridBrushes.MutedText;
    private static readonly IBrush FilterIconActiveBrush = DataGridBrushes.Link;

    protected override Size MeasureOverride(Size availableSize)
    {
        EnsureVisualTree();
        SyncMinimumHeaderWidth();
        SyncHeaderTextMargin();
        if (_root != null) { _root.Measure(availableSize); return _root.DesiredSize; }
        return base.MeasureOverride(availableSize);
    }

    internal static double GetHeaderDecorationsWidth(DataGridColumn? column)
    {
        bool showsFilterButton = column?.IsFilterable == true && column is not DataGridCheckBoxColumn;
        return showsFilterButton ? FilterButtonWidth + IndicatorLineWidth + FilterButtonGap : 0;
    }

    private void SyncMinimumHeaderWidth()
    {
        if (OwningColumn == null) return;

        double minWidth = HeaderTextLeftMargin
                          + MinimumHeaderTextWidth
                          + HeaderTextRightMargin
                          + GetHeaderDecorationsWidth(OwningColumn);
        if (Math.Abs(OwningColumn.MinimumHeaderWidth - minWidth) < 0.01) return;
        OwningColumn.MinimumHeaderWidth = minWidth;
    }

    private void SyncHeaderTextMargin()
    {
        if (_headerText == null) return;

        double rightReserve = GetHeaderDecorationsWidth(OwningColumn) + HeaderTextRightMargin;
        if (Math.Abs(_headerText.Margin.Right - rightReserve) < 0.01) return;
        _headerText.Margin = new Thickness(HeaderTextLeftMargin, 0, rightReserve, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_root != null) _root.Arrange(new Rect(finalSize));

        if (_resizeIndicator != null && _resizeIndicator.IsVisible)
        {
            double ix = finalSize.Width - IndicatorLineWidth - 1;
            double iy = (finalSize.Height - IndicatorLineHeight) / 2;
            _resizeIndicator.Arrange(new Rect(ix, iy, IndicatorLineWidth, IndicatorLineHeight));
        }

        if (_filterButton != null)
        {
            bool shouldShow = OwningColumn?.IsFilterable == true && OwningColumn is not DataGridCheckBoxColumn;
            _filterButton.IsVisible = shouldShow;

            double ix = finalSize.Width - FilterButtonWidth - IndicatorLineWidth - FilterButtonGap;
            _filterButton.Arrange(new Rect(ix, 0, FilterButtonWidth, finalSize.Height));
        }

        return finalSize;
    }

    private void EnsureVisualTree()
    {
        if (_root != null) return;

        _root = new Border
        {
            ClipToBounds = true,
            Background = OwningColumn?.DataGridOwner?.HeaderBackground ?? DataGridBrushes.Header,
            BorderBrush = DataGridBrushes.Divider,
        };

        _headerText = new TextBlock
        {
            Text = OwningColumn?.Header ?? "",
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            FontWeight = FontWeight.SemiBold,
            FontSize = 13,
            Foreground = DataGridBrushes.HeaderText,
            Margin = new Thickness(HeaderTextLeftMargin, 0, HeaderTextRightMargin, 0),
        };
        _root.Child = _headerText;

        _resizeIndicator = new Border
        {
            Background = DataGridBrushes.MutedText,
            CornerRadius = new CornerRadius(1),
            IsVisible = true,
        };

        _filterButton = new Border
        {
            Background = FilterBgDefault,
            Cursor = new Cursor(StandardCursorType.Hand),
            IsVisible = OwningColumn is not DataGridCheckBoxColumn,
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(1, 2, 1, 2),
        };

        _filterIcon = new DrawnGeometry
        {
            PathData = FunnelGeometry,
            Fill = FilterIconDefaultBrush,
            Width = FilterIconSize,
            Height = FilterIconSize,
        };
        _filterButton.Child = _filterIcon;

        LogicalChildren.Clear();
        VisualChildren.Clear();
        LogicalChildren.Add(_root);
        VisualChildren.Add(_root);
        LogicalChildren.Add(_resizeIndicator);
        VisualChildren.Add(_resizeIndicator);
        LogicalChildren.Add(_filterButton);
        VisualChildren.Add(_filterButton);

        PointerPressed += OnHeaderPointerPressed;
        PointerMoved += OnHeaderPointerMoved;
        PointerReleased += OnHeaderPointerReleased;
        PointerExited += OnHeaderPointerExited;
        PointerEntered += OnHeaderPointerEntered;

        _filterButton.PointerEntered += (_, _) => { _isMouseOverFilterButton = true; SyncFilterIcon(); };
        _filterButton.PointerExited += (_, _) => { _isMouseOverFilterButton = false; SyncFilterIcon(); };

        SyncFilterIcon();
        SyncSeparators();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SyncSeparators();
    }

    internal void BindColumn(DataGridColumn column)
    {
        OwningColumn = column;
        _isMouseOverFilterButton = false;
        _isResizing = false;
        if (_root == null)
            return;

        if (_headerText != null)
            _headerText.Text = column.Header ?? "";

        SyncMinimumHeaderWidth();
        SyncHeaderTextMargin();
        SyncFilterIcon();
        SyncSeparators();
    }

    internal void SyncHeaderText()
    {
        if (_headerText != null)
            _headerText.Text = OwningColumn?.Header ?? "";
    }

    internal void SyncSeparators()
    {
        if (_root == null) return;
        bool showVertical = AreSeparatorsVisible && OwningColumn?.DataGridOwner?.ShowsVerticalGridLines == true;
        double hairline = OwningColumn?.DataGridOwner?.GridLineThickness ?? DataGridHairline.GetThickness(this);
        _root.BorderThickness = new Thickness(0, 0, showVertical ? hairline : 0, 0);
        if (_resizeIndicator != null)
            _resizeIndicator.IsVisible = !showVertical;
        InvalidateArrange();
    }

    internal void SetFrozenBackground(IBrush background)
    {
        if (_root != null)
            _root.Background = background;
    }

    internal void RefreshFilterIcon() => SyncFilterIcon();

    /// <summary>
    /// Central icon state update. Rules:
    ///   filtered -> funnel + dot, blue fill, always visible
    ///   hovered  -> funnel (no dot), highlight background
    ///   default  -> funnel (no dot), gray, no highlight, always visible
    /// </summary>
    internal void SyncFilterIcon()
    {
        if (_filterIcon == null || _filterButton == null) return;
        if (OwningColumn is DataGridCheckBoxColumn || OwningColumn?.IsFilterable != true)
        {
            _filterButton.IsVisible = false;
            return;
        }

        _filterButton.IsVisible = true;

        if (OwningColumn?.IsFiltered == true)
        {
            _filterIcon.PathData = FunnelWithDotGeometry;
            _filterIcon.Fill = FilterIconActiveBrush;
            _filterButton.Background = _isMouseOverFilterButton ? FilterBgHover : FilterBgDefault;
        }
        else if (_isMouseOverFilterButton)
        {
            _filterIcon.PathData = FunnelGeometry;
            _filterIcon.Fill = FilterIconDefaultBrush;
            _filterButton.Background = FilterBgHover;
        }
        else
        {
            _filterIcon.PathData = FunnelGeometry;
            _filterIcon.Fill = FilterIconDefaultBrush;
            _filterButton.Background = FilterBgDefault;
        }
    }

    private void OnHeaderPointerEntered(object? sender, PointerEventArgs e)
    {
        SyncFilterIcon();
        InvalidateArrange();
    }

    private void OnHeaderPointerExited(object? sender, PointerEventArgs e)
    {
        SyncFilterIcon();
        InvalidateArrange();
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (OwningColumn == null) return;
        var pt = e.GetCurrentPoint(this);

        if (pt.Properties.IsRightButtonPressed)
        {
            ShowClearFilterContextMenu(e);
            e.Handled = true;
            return;
        }

        var pos = e.GetPosition(this);
        double w = Bounds.Width;

        if (pos.X > w - ResizeRegionWidth)
        {
            if (e.ClickCount >= 2 && pt.Properties.IsLeftButtonPressed)
            {
                OwningColumn.DataGridOwner?.AutoFitColumn(OwningColumn);
                e.Handled = true;
                return;
            }

            _isResizing = true;
            _resizeStartX = e.GetPosition(OwningColumn.DataGridOwner).X;
            _resizeStartWidth = OwningColumn.GetEffectiveWidth();
            e.Pointer.Capture(this);
            e.Handled = true;
        }
        else if (pt.Properties.IsLeftButtonPressed)
        {
            if (OwningColumn is not DataGridCheckBoxColumn &&
                OwningColumn.IsFilterable &&
                pos.X > w - FilterButtonWidth - IndicatorLineWidth - FilterButtonGap)
            {
                ShowFilterPopup();
                e.Handled = true;
                return;
            }
            OwningColumn.DataGridOwner?.OnColumnHeaderClick(OwningColumn);
            e.Handled = true;
        }
    }

    private void OnHeaderPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_isResizing && OwningColumn?.DataGridOwner != null)
        {
            double currentX = e.GetPosition(OwningColumn.DataGridOwner).X;
            double delta = currentX - _resizeStartX;
            double newWidth = Math.Max(OwningColumn.GetLayoutMinWidth(), Math.Min(OwningColumn.MaxWidth, _resizeStartWidth + delta));
            OwningColumn.Width = new GridLength(newWidth, GridUnitType.Pixel);
            e.Handled = true;
            return;
        }

        if (OwningColumn == null) return;
        double w = Bounds.Width;
        double x = e.GetPosition(this).X;
        bool nearEdge = x > w - ResizeRegionWidth;

        Cursor = nearEdge
            ? new Cursor(StandardCursorType.SizeWestEast)
            : new Cursor(StandardCursorType.Arrow);
    }

    private void OnHeaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_isResizing)
        {
            _isResizing = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private void ShowClearFilterContextMenu(PointerPressedEventArgs e)
    {
        if (OwningColumn?.DataGridOwner == null) return;
        var grid = OwningColumn.DataGridOwner;
        bool hasFilter = grid.Columns.Any(c => c.IsFiltered);

        var target = grid.HeadersPresenter as Control ?? this;
        var menu = new MenuSurface
        {
            Variant = MenuSurfaceVariant.Context,
            ClosesOnViewportChange = true,
            ClosesOnAnchorPress = true,
            FocusReturnTarget = target,
        };

        var chooserItem = new MenuEntry
        {
            Header = "列选择 (Column Chooser)",
            Icon = new ArcIcon(ArcIcons.Table, 16),
        };
        chooserItem.Click += (_, _) => ShowColumnChooserFlyout(grid, target);
        menu.Items.Add(chooserItem);

        var clearAllItem = new MenuEntry
        {
            Header = "取消所有筛选",
            Icon = new ArcIcon(ArcIcons.FilterX, 16),
            IsEnabled = hasFilter,
        };
        clearAllItem.Click += (_, _) => grid.ClearAllFilters();
        menu.Items.Add(clearAllItem);

        // Anchor to the stable headers presenter so column visibility changes do not detach the menu.
        menu.OpenAt(target, e.GetPosition(target));
    }

    private void ShowColumnChooserFlyout(DataGrid grid, Control target)
    {
        var content = new StackPanel
        {
            Width = 320,
            Spacing = 6,
            Margin = new Thickness(10),
        };

        var columnList = new StackPanel { Spacing = 6 };
        var columnScroll = new ScrollViewer
        {
            MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = columnList,
        };
        content.Children.Add(new TextBlock
        {
            Text = "列选择",
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = DataGridBrushes.Text,
            Margin = new Thickness(0, 0, 0, 4),
        });

        content.Children.Add(columnScroll);

        foreach (var column in grid.Columns)
        {
            if (column == null) continue;

            var checkBox = new AtomCheckBox
            {
                IsChecked = column.IsVisible,
                IsEnabled = column.CanUserHide,
                Content = column.Header ?? "",
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Margin = new Thickness(0, 1),
            };
            checkBox[!AtomCheckBox.IsCheckedProperty] = column[!DataGridColumn.IsVisibleProperty];
            checkBox.PropertyChanged += (_, args) =>
            {
                if (args.Property == AtomCheckBox.IsCheckedProperty &&
                    args.NewValue is bool isVisible &&
                    column.IsVisible != isVisible)
                {
                    column.IsVisible = isVisible;
                }
            };
            columnList.Children.Add(checkBox);
        }

        var actionPanel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 6,
            Margin = new Thickness(0, 6, 0, 0),
        };
        var showAll = new AtomButton { Content = "全部显示", MinWidth = 78 };
        showAll.Click += (_, _) => SetAllVisible(grid, true);
        var hideAll = new AtomButton { Content = "全部隐藏", MinWidth = 78 };
        hideAll.Click += (_, _) => SetAllVisible(grid, false);
        var close = new AtomButton { Content = "关闭", MinWidth = 58 };
        close.Click += (_, _) => _columnChooserFlyout?.Hide();
        actionPanel.Children.Add(showAll);
        actionPanel.Children.Add(hideAll);
        actionPanel.Children.Add(close);
        content.Children.Add(actionPanel);

        _columnChooserFlyout?.Hide();
        _columnChooserFlyout = new AtomFlyout
        {
            Content = content,
            RequestedPlacement = PlacementMode.BottomEdgeAlignedLeft,
            IsArrowVisible = false,
            IsLightDismissEnabled = true,
            ShouldUseOverlayPopup = true,
        };
        _columnChooserFlyout.Closed += (_, _) => _columnChooserFlyout = null;
        _columnChooserFlyout.ShowAt(target);
    }

    private static void SetAllVisible(DataGrid grid, bool visible)
    {
        if (grid == null) return;

        foreach (var column in grid.Columns)
        {
            if (column != null && column.CanUserHide)
                column.IsVisible = visible;
        }
    }

    private void ShowFilterPopup()
    {
        if (OwningColumn == null || OwningColumn.DataGridOwner == null) return;
        var grid = OwningColumn.DataGridOwner;
        grid.EndEditBeforeLayoutChange();

        var contextItems = grid.GetFilterContextItems(OwningColumn).ToList();
        var uniqueValues = contextItems
            .Select(item => OwningColumn.GetFilterValue(item))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(v => v, StringComparer.OrdinalIgnoreCase)
            .ToList();

        HashSet<string>? selectedValues = null;
        if (OwningColumn.IsFiltered)
        {
            selectedValues = contextItems
                .Where(OwningColumn.PassesFilter)
                .Select(item => OwningColumn.GetFilterValue(item))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        _filterContent = new DataGridFilterPopup
        {
            Column = OwningColumn,
            OwningGrid = grid,
        };

        if (this.TryFindResource(typeof(DataGridFilterPopup), out var themeResource) == true
            && themeResource is ControlTheme filterTheme)
        {
            _filterContent.Theme = filterTheme;
        }

        _filterContent.BuildContent(uniqueValues, selectedValues);
        _filterContent.FilterApplied += (_, _) => _filterFlyout?.Hide();

        _filterFlyout = new AtomFlyout
        {
            Content = _filterContent,
            RequestedPlacement = PlacementMode.BottomEdgeAlignedRight,
            IsArrowVisible = false,
            IsLightDismissEnabled = true,
            ShouldUseOverlayPopup = true,
        };

        _filterFlyout.Closed += (_, _) =>
        {
            SyncFilterIcon();
            InvalidateArrange();
            _filterFlyout = null;
            _filterContent = null;
        };
        _filterFlyout.ShowAt(this);
    }
}
