using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using AcrfAnnotationTool.Controls;
using PatChes.Controls.DataGrid.Searching;
using AtomButton = AtomUI.Desktop.Controls.Button;
using AtomIconButton = AtomUI.Desktop.Controls.IconButton;
using AtomLineEdit = AtomUI.Desktop.Controls.LineEdit;

namespace PatChes.Controls.DataGrid;

public partial class DataGrid
{
    private const int SearchDebounceMilliseconds = 200;

    private SearchModel? _searchModel;
    private DataGridSearchAdapter? _searchAdapter;
    private AtomLineEdit? _searchTextBox;
    private DispatcherTimer? _searchDebounceTimer;
    private string? _pendingSearchQuery;
    private bool _synchronizingSearchText;
    private SearchDescriptor[]? _clearedSearchDescriptors;
    private TextBlock? _searchCountText;
    private Border? _searchBarBorder;
    private AtomLineEdit? _replaceFindTextBox;
    private AtomLineEdit? _replaceTextBox;
    private TextBlock? _replaceStatusText;
    private Window? _replaceDialog;
    private bool _replaceMode;
    private readonly List<ReplaceCellTarget> _replaceScope = new();
    private readonly Dictionary<SearchCellKey, IReadOnlyList<SearchMatch>> _searchMatchLookup = new();
    private readonly HashSet<object> _searchMatchedItems = new(ReferenceEqualityComparer.Instance);
    private int _replaceCurrentIndex;
    private bool _usesExternalSearchModel;

    private readonly struct SearchCellKey : IEquatable<SearchCellKey>
    {
        public readonly object Item;
        public readonly int ColumnIndex;

        public SearchCellKey(object item, int columnIndex)
        {
            Item = item;
            ColumnIndex = columnIndex;
        }

        public bool Equals(SearchCellKey other) =>
            ReferenceEquals(Item, other.Item) && ColumnIndex == other.ColumnIndex;

        public override bool Equals(object? obj) => obj is SearchCellKey other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(Item), ColumnIndex);
    }

    private sealed record ReplaceCellTarget(object Item, int ColumnIndex);
    private sealed record ReplaceMatch(ReplaceCellTarget Target, DataGridBoundColumn.ItemProperty Property, string Text);

    internal SearchHighlightMode EffectiveSearchHighlightMode => _searchModel?.HighlightMode ?? SearchHighlightMode.None;
    internal bool HasActiveSearchResults => _searchMatchLookup.Count > 0;
    internal int SearchMatchIndexCount => _searchMatchLookup.Count;

    internal IReadOnlyList<SearchMatch>? GetCellSearchMatches(object item, int columnIndex, out bool isCurrent)
    {
        isCurrent = false;
        if (_searchMatchLookup.Count == 0)
            return null;

        if (!_searchMatchLookup.TryGetValue(new SearchCellKey(item, columnIndex), out var matches))
            return null;

        var current = _searchModel?.CurrentResult;
        if (current is not null && ReferenceEquals(current.Item, item) && current.ColumnIndex == columnIndex)
            isCurrent = true;

        return matches;
    }

    private void RebuildSearchMatchIndex()
    {
        _searchMatchLookup.Clear();
        _searchMatchedItems.Clear();

        var results = _searchModel?.Results;
        if (results is null || results.Count == 0)
            return;

        for (var i = 0; i < results.Count; i++)
        {
            var r = results[i];
            if (r.Item is null)
                continue;

            _searchMatchedItems.Add(r.Item);
            if (r.Matches.Count > 0)
                _searchMatchLookup[new SearchCellKey(r.Item, r.ColumnIndex)] = r.Matches;
        }
    }

    private Border BuildSearchBar()
    {
        _usesExternalSearchModel = SearchModel is not null;
        AttachSearchModel(SearchModel ?? new SearchModel { HighlightMode = SearchHighlightMode });

        _searchTextBox = new AtomLineEdit
        {
            PlaceholderText = "搜索...",
            Width = 240,
            Margin = new Thickness(4),
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 13,
            IsAllowClear = true,
            InnerLeftContent = new ArcIcon(ArcIcons.Search),
        };

        SynchronizeSearchText();
        _searchTextBox.TextChanged += OnSearchTextChanged;
        _searchTextBox.KeyDown += OnSearchKeyDown;

        var prevBtn = new AtomIconButton
        {
            Icon = new ArcIcon(ArcIcons.ArrowUp),
            Width = 26,
            Height = 26,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14,
            Margin = new Thickness(2, 0),
            Padding = new Thickness(0),
            MinWidth = 0,
        };
        prevBtn.Click += (_, _) => _searchModel?.MovePrevious();

        var nextBtn = new AtomIconButton
        {
            Icon = new ArcIcon(ArcIcons.ArrowDown),
            Width = 26,
            Height = 26,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14,
            Margin = new Thickness(2, 0),
            Padding = new Thickness(0),
            MinWidth = 0,
        };
        nextBtn.Click += (_, _) => _searchModel?.MoveNext();

        _searchCountText = new TextBlock
        {
            FontSize = 12,
            Foreground = DataGridBrushes.MutedText,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };

        var searchControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        searchControls.Children.Add(_searchTextBox);
        searchControls.Children.Add(prevBtn);
        searchControls.Children.Add(nextBtn);
        searchControls.Children.Add(_searchCountText);

        _undoButton = new AtomIconButton
        {
            Icon = new ArcIcon(ArcIcons.Undo2, 18),
            IconWidth = 18,
            IconHeight = 18,
            Foreground = DataGridBrushes.HeaderText,
            Width = 26,
            Height = 26,
            Margin = new Thickness(8, 0, 2, 0),
            Padding = new Thickness(0),
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
        };
        _redoButton = new AtomIconButton
        {
            Icon = new ArcIcon(ArcIcons.Redo2, 18),
            IconWidth = 18,
            IconHeight = 18,
            Foreground = DataGridBrushes.HeaderText,
            Width = 26,
            Height = 26,
            Margin = new Thickness(2, 0),
            Padding = new Thickness(0),
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
        };
        AtomUI.Desktop.Controls.ToolTip.SetTip(_undoButton, "撤销 (Ctrl+Z)");
        AtomUI.Desktop.Controls.ToolTip.SetTip(_redoButton, "重做 (Ctrl+Y / Ctrl+Shift+Z)");
        Avalonia.Automation.AutomationProperties.SetName(_undoButton, "撤销");
        Avalonia.Automation.AutomationProperties.SetName(_redoButton, "重做");
        _undoButton.Click += (_, _) => Undo();
        _redoButton.Click += (_, _) => Redo();
        searchControls.Children.Add(_undoButton);
        searchControls.Children.Add(_redoButton);

        _errorFilterIcon = new ErrorFilterIcon { IsActive = _showErrorsOnly };
        _errorFilterButton = new AtomIconButton
        {
            Icon = _errorFilterIcon,
            IconWidth = 20,
            IconHeight = 20,
            Width = 28,
            Height = 28,
            Margin = new Thickness(6, 0, 2, 0),
            Padding = new Thickness(0),
            MinWidth = 0,
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AtomUI.Desktop.Controls.ToolTip.SetTip(_errorFilterButton, _showErrorsOnly ? "取消错误行筛选" : "仅显示有错误的行");
        Avalonia.Automation.AutomationProperties.SetName(_errorFilterButton, _showErrorsOnly ? "取消错误行筛选" : "仅显示有错误的行");
        _errorFilterButton.Click += (_, _) => ToggleErrorFilter();
        searchControls.Children.Add(_errorFilterButton);
        UpdateUndoState();

        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        content.Children.Add(searchControls);

        var rightContent = new ContentControl
        {
            Content = SearchBarRightContent,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(rightContent, 1);
        content.Children.Add(rightContent);

        return new Border
        {
            Background = DataGridBrushes.Surface,
            BorderBrush = DataGridBrushes.Divider,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 8, 8, 6),
            Padding = new Thickness(4, 2),
            Child = content,
        };
    }

    private void AttachSearchModel(SearchModel searchModel)
    {
        if (ReferenceEquals(_searchModel, searchModel))
        {
            SynchronizeSearchText();
            return;
        }

        if (_searchModel is not null)
        {
            _searchModel.SearchChanged -= OnSearchModelChanged;
            _searchModel.ResultsChanged -= OnSearchResultsChanged;
            _searchModel.CurrentChanged -= OnSearchCurrentChanged;
        }
        _searchAdapter?.Dispose();
        _searchDebounceTimer?.Stop();
        _pendingSearchQuery = null;
        _clearedSearchDescriptors = null;

        _searchModel = searchModel;
        _searchAdapter = new DataGridSearchAdapter(_searchModel, this);
        _searchModel.SearchChanged += OnSearchModelChanged;
        _searchModel.ResultsChanged += OnSearchResultsChanged;
        _searchModel.CurrentChanged += OnSearchCurrentChanged;
        RebuildSearchMatchIndex();
        SynchronizeSearchText();
    }

    private void OnSearchModelChanged(object? sender, SearchChangedEventArgs e)
    {
        if (e.NewDescriptors.Count > 0)
            _clearedSearchDescriptors = null;
        SynchronizeSearchText();
        if (IsDataSourceMode)
            ResetDataSourceBlocks(triggerRequest: true);
    }

    private void SynchronizeSearchText()
    {
        if (_searchTextBox is null || _searchModel is null)
            return;

        var query = _searchModel.Descriptors.FirstOrDefault()?.Query ?? string.Empty;
        if (_searchTextBox.InnerRightContent is Control clearButton)
            clearButton.IsVisible = !string.IsNullOrWhiteSpace(query);
        if (string.Equals(_searchTextBox.Text, query, StringComparison.Ordinal))
            return;

        _synchronizingSearchText = true;
        try
        {
            _searchTextBox.Text = query;
        }
        finally
        {
            _synchronizingSearchText = false;
        }
    }

    private void UpdateSearchBarVisibility()
    {
        if (_searchBarBorder is null)
            return;
        _searchBarBorder.IsVisible = IsSearchBarVisible;
        if (!IsSearchBarVisible)
        {
            _searchModel?.Clear();
            _replaceMode = false;
            _replaceScope.Clear();
            _replaceCurrentIndex = 0;
        }
    }

    private bool HasSearchDescriptors()
    {
        foreach (var descriptor in _searchModel?.Descriptors ?? Array.Empty<SearchDescriptor>())
        {
            if (!string.IsNullOrEmpty(descriptor.Query) || descriptor.AllowEmpty)
                return true;
        }
        return false;
    }

    private void OpenFindBar(bool replaceMode)
    {
        IsSearchBarVisible = true;
        _searchTextBox?.Focus();
    }

    private void CloseFindBar()
    {
        IsSearchBarVisible = false;
        if (_searchTextBox is not null)
            _searchTextBox.Text = string.Empty;
        if (_replaceTextBox is not null)
            _replaceTextBox.Text = string.Empty;
    }

    private void RefreshSearchResults()
    {
        InvalidateItemsCache();
        _viewport?.RefreshLayoutMetrics();
        _searchAdapter?.RefreshResults();
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_searchTextBox is null || _searchModel is null || _synchronizingSearchText)
            return;

        var query = _searchTextBox.Text ?? string.Empty;
        if (_searchTextBox.InnerRightContent is Control clearButton)
            clearButton.IsVisible = !string.IsNullOrWhiteSpace(query);

        if (_usesExternalSearchModel)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                if (_searchModel.Descriptors.Count > 0)
                    _clearedSearchDescriptors = _searchModel.Descriptors.ToArray();
                _searchModel.Clear();
                return;
            }

            var descriptors = _searchModel.Descriptors.ToArray();
            if (descriptors.Length == 0 && _clearedSearchDescriptors is { Length: > 0 } cleared)
                descriptors = cleared;

            if (descriptors.Length == 0)
            {
                _searchModel.Apply([new SearchDescriptor(query)]);
                return;
            }

            var first = descriptors[0];
            descriptors[0] = new SearchDescriptor(query, first.MatchMode, first.TermMode,
                first.Scope, first.ColumnNames, first.Comparison, first.Culture,
                first.WholeWord, first.NormalizeWhitespace, first.IgnoreDiacritics, first.AllowEmpty);
            _searchModel.Apply(descriptors);
            return;
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            _searchDebounceTimer?.Stop();
            _pendingSearchQuery = null;
            _searchModel.Clear();
            return;
        }

        if (_searchDebounceTimer is null)
        {
            _searchDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(SearchDebounceMilliseconds),
            };
            _searchDebounceTimer.Tick += (_, _) =>
            {
                _searchDebounceTimer.Stop();
                var pending = _pendingSearchQuery;
                _pendingSearchQuery = null;
                if (pending is not null)
                    _searchModel.Apply([new SearchDescriptor(pending)]);
            };
        }

        _pendingSearchQuery = query;
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_searchModel is null)
            return;
        if (e.Key == Key.Enter)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _searchModel.MovePrevious();
            else
                _searchModel.MoveNext();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseFindBar();
            e.Handled = true;
        }
    }

    private void OnSearchResultsChanged(object? sender, SearchResultsChangedEventArgs e)
    {
        RebuildSearchMatchIndex();

        if (_searchModel is null)
            return;

        if (_searchCountText is not null)
        {
            var count = _searchMatchedItems.Count;
            _searchCountText.Text = count > 0 ? $"{count} 行结果" : "无结果";
        }

        InvalidateItemsCache();
        RefreshRows();
    }

    private void OnSearchCurrentChanged(object? sender, SearchCurrentChangedEventArgs e)
    {
        if (_searchModel?.CurrentResult is not { } result)
            return;

        var items = GetItemsList();
        var filteredIndex = FindItemIndex(result.Item);
        if (filteredIndex >= 0)
        {
            EnsureRowVisible(filteredIndex);
            EnsureHistoryColumnVisible(result.ColumnIndex);
            SetRowSelection(items[filteredIndex], clearOthers: true, selected: true);
            _selectionAnchorIndex = filteredIndex;
            SelectedIndex = filteredIndex;
            SelectedItem = items[filteredIndex];
            _currentPosition = new DataGridCellPosition(filteredIndex, result.ColumnIndex);
            InvalidateCellOutline();
        }

        _viewport?.InvalidateBodyLayers();
    }

    #region Replace Dialog

    private async void OpenReplaceDialog()
    {
        if (_replaceDialog is not null)
        {
            _replaceDialog.Activate();
            return;
        }

        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;

        CommitEdit();
        _replaceMode = true;
        CaptureReplaceScope();

        _replaceFindTextBox = new AtomLineEdit
        {
            PlaceholderText = "查找内容",
            MinWidth = 280,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _replaceTextBox = new AtomLineEdit
        {
            PlaceholderText = "替换为",
            MinWidth = 280,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsAllowClear = true,
        };
        _replaceStatusText = new TextBlock
        {
            Foreground = DataGridBrushes.MutedText,
            Margin = new Thickness(0, 4, 0, 0),
        };

        _replaceFindTextBox.TextChanged += (_, _) => UpdateReplaceStatus();
        _replaceFindTextBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { ReplaceCurrentMatch(); e.Handled = true; }
            else if (e.Key == Key.Escape) { _replaceDialog?.Close(); e.Handled = true; }
        };
        _replaceTextBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { ReplaceAllMatches(); e.Handled = true; }
            else if (e.Key == Key.Escape) { _replaceDialog?.Close(); e.Handled = true; }
        };

        var replaceButton = new AtomButton { Content = "替换", MinWidth = 84 };
        replaceButton.Click += (_, _) => ReplaceCurrentMatch();
        var replaceAllButton = new AtomButton { Content = "全部替换", MinWidth = 84 };
        replaceAllButton.Click += (_, _) => ReplaceAllMatches();
        var closeButton = new AtomButton { Content = "关闭", MinWidth = 84 };
        closeButton.Click += (_, _) => _replaceDialog?.Close();

        var form = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowSpacing = 8,
            ColumnSpacing = 10,
            Margin = new Thickness(18),
        };
        AddReplaceDialogRow(form, 0, "查找：", _replaceFindTextBox);
        AddReplaceDialogRow(form, 1, "替换：", _replaceTextBox);
        Grid.SetRow(_replaceStatusText, 2);
        Grid.SetColumn(_replaceStatusText, 1);
        form.Children.Add(_replaceStatusText);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        buttons.Children.Add(replaceButton);
        buttons.Children.Add(replaceAllButton);
        buttons.Children.Add(closeButton);
        Grid.SetRow(buttons, 3);
        Grid.SetColumn(buttons, 1);
        form.Children.Add(buttons);

        var dialog = new Window
        {
            Title = "查找和替换",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Border
            {
                Background = DataGridBrushes.Surface,
                Child = form,
            },
        };
        _replaceDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            _replaceDialog = null;
            _replaceFindTextBox = null;
            _replaceTextBox = null;
            _replaceStatusText = null;
            _replaceMode = false;
            _replaceScope.Clear();
            _replaceCurrentIndex = 0;
        };
        dialog.Opened += (_, _) =>
        {
            _replaceFindTextBox?.Focus();
            UpdateReplaceStatus();
        };

        try
        {
            await dialog.ShowDialog(owner);
        }
        catch (InvalidOperationException)
        {
            dialog.Close();
        }
    }

    private static void AddReplaceDialogRow(Grid form, int row, string label, Control editor)
    {
        var labelControl = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetRow(labelControl, row);
        Grid.SetColumn(labelControl, 0);
        form.Children.Add(labelControl);
        Grid.SetRow(editor, row);
        Grid.SetColumn(editor, 1);
        form.Children.Add(editor);
    }

    private void CaptureReplaceScope()
    {
        _replaceScope.Clear();
        _replaceCurrentIndex = 0;
        if (SelectionUnit != DataGridSelectionUnit.Cell || _selectedCells.Count == 0)
            return;

        var items = GetItemsList();
        foreach (var position in _selectedCells.OrderBy(p => p.RowIndex).ThenBy(p => p.ColumnIndex))
        {
            if (position.RowIndex < 0 || position.RowIndex >= items.Count ||
                position.ColumnIndex < 0 || position.ColumnIndex >= Columns.Count)
                continue;
            _replaceScope.Add(new ReplaceCellTarget(items[position.RowIndex]!, position.ColumnIndex));
        }
    }

    private List<ReplaceMatch> GetReplaceMatches()
    {
        var query = _replaceFindTextBox?.Text;
        if (string.IsNullOrEmpty(query) || _replaceScope.Count == 0)
            return new List<ReplaceMatch>();

        var result = new List<ReplaceMatch>();
        foreach (var target in _replaceScope)
        {
            if (target.ColumnIndex < 0 || target.ColumnIndex >= Columns.Count)
                continue;
            var column = Columns[target.ColumnIndex];
            if (!column.CanEditItem(target.Item) || column is not DataGridBoundColumn boundColumn ||
                string.IsNullOrWhiteSpace(boundColumn.BindingPath))
                continue;

            var property = DataGridBoundColumn.GetItemProperty(target.Item, boundColumn.BindingPath);
            if (property?.CanRead != true || property.PropertyType == typeof(bool))
                continue;
            var text = property.GetValue(target.Item)?.ToString();
            if (string.IsNullOrEmpty(text))
                continue;
            if (text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0)
                result.Add(new ReplaceMatch(target, property, text));
        }
        return result;
    }

    private void UpdateReplaceStatus()
    {
        if (!_replaceMode || _replaceStatusText is null)
            return;
        var matches = GetReplaceMatches();
        _replaceCurrentIndex = matches.Count == 0 ? 0 : Math.Clamp(_replaceCurrentIndex, 0, matches.Count - 1);
        _replaceStatusText.Text = matches.Count == 0 ? "0 个匹配" : $"{matches.Count} 个匹配";
    }

    private void ReplaceCurrentMatch()
    {
        if (!_replaceMode)
            return;
        CommitEdit();
        var matches = GetReplaceMatches();
        if (matches.Count == 0)
        {
            UpdateReplaceStatus();
            return;
        }

        var match = matches[Math.Clamp(_replaceCurrentIndex, 0, matches.Count - 1)];
        var query = _replaceFindTextBox?.Text ?? string.Empty;
        var replacement = _replaceTextBox?.Text ?? string.Empty;
        var index = match.Text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
        if (index >= 0 && TrySetReplacementValue(match, index, query.Length, replacement))
        {
            _visibleRowTracker.BumpItemVersion(match.Target.Item);
            _replaceCurrentIndex = (_replaceCurrentIndex + 1) % matches.Count;
            RefreshSearchResults();
            _viewport?.TemplateLayer.RefreshItems();
            _viewport?.InvalidateBodyLayers();
        }
        UpdateReplaceStatus();
    }

    private void ReplaceAllMatches()
    {
        if (!_replaceMode)
            return;
        CommitEdit();
        var matches = GetReplaceMatches();
        if (matches.Count == 0)
        {
            UpdateReplaceStatus();
            return;
        }

        var query = _replaceFindTextBox?.Text ?? string.Empty;
        var replacement = _replaceTextBox?.Text ?? string.Empty;
        var replaced = 0;
        using var history = BeginHistory();
        foreach (var match in matches)
        {
            var updated = ReplaceText(match.Text, query, replacement, out var count);
            if (count == 0 || !TrySetBoundValue(match.Target.Item, match.Property, updated))
                continue;
            replaced += count;
            _visibleRowTracker.BumpItemVersion(match.Target.Item);
        }

        _replaceCurrentIndex = 0;
        RefreshSearchResults();
        _viewport?.TemplateLayer.RefreshItems();
        _viewport?.InvalidateBodyLayers();
        if (_replaceStatusText is not null)
            _replaceStatusText.Text = $"已替换 {replaced} 处";
    }

    private bool TrySetReplacementValue(ReplaceMatch match, int index, int length, string replacement)
    {
        var updated = match.Text.Remove(index, length).Insert(index, replacement);
        return TrySetBoundValue(match.Target.Item, match.Property, updated);
    }

    private static string ReplaceText(string text, string query, string replacement, out int count)
    {
        count = 0;
        if (string.IsNullOrEmpty(query))
            return text;
        var builder = new StringBuilder();
        var start = 0;
        while (start < text.Length)
        {
            var index = text.IndexOf(query, start, StringComparison.CurrentCultureIgnoreCase);
            if (index < 0)
                break;
            builder.Append(text, start, index - start);
            builder.Append(replacement);
            start = index + query.Length;
            count++;
        }
        if (count == 0)
            return text;
        builder.Append(text, start, text.Length - start);
        return builder.ToString();
    }

    private bool TrySetBoundValue(object item, DataGridBoundColumn.ItemProperty property, string text)
    {
        if (IsReadOnly || property.CanWrite != true)
            return false;
        if (!TryConvertClipboardValue(text, property.PropertyType, out var converted))
            return false;
        if (Equals(property.GetValue(item), converted))
            return false;
        WriteValue(item, property, converted);
        return true;
    }

    #endregion
}
