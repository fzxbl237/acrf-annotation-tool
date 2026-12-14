using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Describes one block request dispatched to an <see cref="IDataGridDataSource"/>.
/// </summary>
public sealed record DataGridRowsRequest(
    int Start,
    int End,
    IReadOnlyDictionary<string, IReadOnlySet<string>> Filters,
    string SearchQuery);

/// <summary>
/// One fetched block of rows returned by an <see cref="IDataGridDataSource"/>.
/// </summary>
public sealed record DataGridRowsResult(
    IReadOnlyList<object> Rows,
    int RowCount);

/// <summary>
/// Virtualized async block data source for large datasets.
/// The grid requests only blocks overlapping the visible viewport, retains at most 40 blocks
/// (evicting the farthest block first), cancels out-of-viewport or stale in-flight requests,
/// and renders skeleton placeholders until blocks arrive.
/// </summary>
public interface IDataGridDataSource
{
    /// <summary>Rows per block request (default 100).</summary>
    int BlockSize => 100;

    /// <summary>Asynchronously returns one block of rows matching <paramref name="request"/>.</summary>
    Task<DataGridRowsResult> GetRowsAsync(DataGridRowsRequest request, CancellationToken cancellationToken);
}

public partial class DataGrid
{
    internal const int MaxDataSourceBlocks = 40;

    public static readonly StyledProperty<IDataGridDataSource?> DataSourceProperty =
        AvaloniaProperty.Register<DataGrid, IDataGridDataSource?>(nameof(DataSource));

    public IDataGridDataSource? DataSource
    {
        get => GetValue(DataSourceProperty);
        set => SetValue(DataSourceProperty, value);
    }

    public bool IsDataSourceMode => DataSource is not null;

    public bool IsLoadingInitialData => DataSource is not null && _dataSourceCount < 0;

    internal int LoadedBlockCount => _dataSourceBlocks.Count;
    internal int PendingBlockCount => _pendingDataSourceBlocks.Count;
    internal int CancelledBlockRequestCount { get; private set; }
    internal int EvictedBlockCount { get; private set; }

    private sealed class DataSourceBlock
    {
        public required object?[] Items { get; init; }
        public int Version { get; init; }
    }

    private readonly Dictionary<int, DataSourceBlock> _dataSourceBlocks = new();
    private readonly Dictionary<int, CancellationTokenSource> _pendingDataSourceBlocks = new();
    private int _dataSourceCount = -1;
    private int _dataSourceQueryVersion;
    private int _dataSourceBlockVersion;

    private int DataSourceBlockSize => Math.Max(1, DataSource?.BlockSize ?? 100);

    public void ReloadDataSource()
    {
        if (DataSource is null)
            return;
        ResetDataSourceBlocks(triggerRequest: true);
    }

    private void OnDataSourcePropertyChanged()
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
        ClearSelectedCells();
        _cellSelectionAnchor = null;
        _currentPosition = null;
        _viewport?.SetVerticalOffset(0d);

        if (DataSource is null)
        {
            ResetDataSourceBlocks(triggerRequest: false);
            RefreshRows();
            return;
        }

        InvalidateItemsCache();
        ResetDataSourceBlocks(triggerRequest: true);
    }

    internal void ResetDataSourceBlocks(bool triggerRequest)
    {
        CancelAllDataSourceRequests();
        _dataSourceBlocks.Clear();
        _dataSourceQueryVersion++;
        _dataSourceCount = -1;
        _visibleRowTracker.Clear();
        _viewport?.InvalidateText();
        UpdateStatusBar();
        _viewport?.RefreshLayoutMetrics();
        _viewport?.TemplateLayer.RefreshItems();
        _viewport?.InvalidateBodyLayers();

        if (triggerRequest && DataSource is not null)
            RequestDataSourceRows(0, 0);
    }

    internal void CancelAllDataSourceRequests()
    {
        if (_pendingDataSourceBlocks.Count == 0)
            return;

        foreach (var pending in _pendingDataSourceBlocks.Values)
        {
            CancelledBlockRequestCount++;
            pending.Cancel();
        }
        _pendingDataSourceBlocks.Clear();
    }

    internal object? GetDataSourceItemAt(int rowIndex)
    {
        if (rowIndex < 0)
            return null;

        var size = DataSourceBlockSize;
        var blockIndex = rowIndex / size;
        var offset = rowIndex % size;
        return _dataSourceBlocks.TryGetValue(blockIndex, out var block) && offset < block.Items.Length
            ? block.Items[offset]
            : null;
    }

    internal int GetDataSourceItemVersion(int rowIndex, object item)
    {
        var trackerVersion = _visibleRowTracker.GetItemVersion(item);
        var size = DataSourceBlockSize;
        var blockIndex = rowIndex / size;
        return _dataSourceBlocks.TryGetValue(blockIndex, out var block)
            ? unchecked(trackerVersion * 397 ^ block.Version)
            : trackerVersion;
    }

    private int FindDataSourceItemIndex(object rowModel)
    {
        var size = DataSourceBlockSize;
        foreach (var (blockIndex, block) in _dataSourceBlocks)
        {
            var items = block.Items;
            for (var i = 0; i < items.Length; i++)
            {
                if (ReferenceEquals(items[i], rowModel))
                    return blockIndex * size + i;
            }
        }
        return -1;
    }

    internal void RequestDataSourceRows(int firstRow, int lastRow)
    {
        if (DataSource is not { } source)
            return;

        var size = DataSourceBlockSize;
        int firstBlock;
        int lastBlock;

        if (_dataSourceCount < 0)
        {
            firstBlock = 0;
            lastBlock = 0;
        }
        else if (_dataSourceCount == 0)
        {
            CancelAllDataSourceRequests();
            return;
        }
        else
        {
            var clampedFirst = Math.Clamp(firstRow, 0, _dataSourceCount - 1);
            var clampedLast = Math.Clamp(Math.Max(firstRow, lastRow), clampedFirst, _dataSourceCount - 1);
            firstBlock = clampedFirst / size;
            lastBlock = clampedLast / size;
        }

        if (_pendingDataSourceBlocks.Count > 0)
        {
            List<int>? staleBlocks = null;
            foreach (var pendingBlock in _pendingDataSourceBlocks.Keys)
            {
                if (pendingBlock < firstBlock - 1 || pendingBlock > lastBlock + 1)
                {
                    staleBlocks ??= new List<int>();
                    staleBlocks.Add(pendingBlock);
                }
            }

            if (staleBlocks is not null)
            {
                for (var i = 0; i < staleBlocks.Count; i++)
                {
                    var staleIndex = staleBlocks[i];
                    if (_pendingDataSourceBlocks.Remove(staleIndex, out var staleCts))
                    {
                        CancelledBlockRequestCount++;
                        staleCts.Cancel();
                    }
                }
            }
        }

        for (var b = firstBlock; b <= lastBlock; b++)
        {
            if (_dataSourceBlocks.ContainsKey(b) || _pendingDataSourceBlocks.ContainsKey(b))
                continue;

            _ = LoadDataSourceBlockAsync(source, b, size);
        }
    }

    private async Task LoadDataSourceBlockAsync(IDataGridDataSource source, int blockIndex, int size)
    {
        var queryVersion = _dataSourceQueryVersion;
        var request = new DataGridRowsRequest(
            blockIndex * size,
            (blockIndex + 1) * size,
            BuildActiveFilterSnapshot(),
            GetActiveDataSourceSearchQuery());

        using var cts = new CancellationTokenSource();
        _pendingDataSourceBlocks[blockIndex] = cts;

        DataGridRowsResult result;
        try
        {
            result = await source.GetRowsAsync(request, cts.Token);
        }
        catch (OperationCanceledException)
        {
            RemovePendingBlockIfSame(blockIndex, cts);
            return;
        }
        catch (Exception)
        {
            void ApplyFailure()
            {
                RemovePendingBlockIfSame(blockIndex, cts);
                if (queryVersion != _dataSourceQueryVersion || cts.IsCancellationRequested || !ReferenceEquals(source, DataSource))
                    return;

                if (_dataSourceCount < 0)
                    _dataSourceCount = 0;

                UpdateStatusBar();
                _viewport?.RefreshLayoutMetrics();
                _viewport?.InvalidateBodyLayers();
            }

            if (Dispatcher.UIThread.CheckAccess())
                ApplyFailure();
            else
                Dispatcher.UIThread.Post(ApplyFailure);
            return;
        }

        void ApplySuccess()
        {
            RemovePendingBlockIfSame(blockIndex, cts);
            if (queryVersion != _dataSourceQueryVersion || cts.IsCancellationRequested || !ReferenceEquals(source, DataSource))
                return;

            var rows = result.Rows;
            var items = new object?[rows.Count];
            for (var i = 0; i < rows.Count; i++)
                items[i] = rows[i];

            _dataSourceBlocks[blockIndex] = new DataSourceBlock
            {
                Items = items,
                Version = ++_dataSourceBlockVersion,
            };

            while (_dataSourceBlocks.Count > MaxDataSourceBlocks)
            {
                var farthestBlock = blockIndex;
                var maxDistance = -1;
                foreach (var key in _dataSourceBlocks.Keys)
                {
                    var dist = Math.Abs(key - blockIndex);
                    if (dist > maxDistance)
                    {
                        maxDistance = dist;
                        farthestBlock = key;
                    }
                }

                if (farthestBlock == blockIndex)
                    break;

                _dataSourceBlocks.Remove(farthestBlock);
                EvictedBlockCount++;
            }

            var nextCount = Math.Max(0, result.RowCount);
            var countChanged = _dataSourceCount != nextCount;
            _dataSourceCount = nextCount;

            if (countChanged)
                _viewport?.RefreshLayoutMetrics();

            UpdateStatusBar();
            _viewport?.SyncVisibleRows();
            _viewport?.TemplateLayer.RefreshItems();
            _viewport?.InvalidateBodyLayers();
            UpdateGridValidationState();
        }

        if (Dispatcher.UIThread.CheckAccess())
            ApplySuccess();
        else
            Dispatcher.UIThread.Post(ApplySuccess);
    }

    private void RemovePendingBlockIfSame(int blockIndex, CancellationTokenSource cts)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            if (_pendingDataSourceBlocks.TryGetValue(blockIndex, out var current) && ReferenceEquals(current, cts))
                _pendingDataSourceBlocks.Remove(blockIndex);
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_pendingDataSourceBlocks.TryGetValue(blockIndex, out var current) && ReferenceEquals(current, cts))
                    _pendingDataSourceBlocks.Remove(blockIndex);
            });
        }
    }

    private IReadOnlyDictionary<string, IReadOnlySet<string>> BuildActiveFilterSnapshot()
    {
        Dictionary<string, IReadOnlySet<string>>? filters = null;
        for (var i = 0; i < Columns.Count; i++)
        {
            var col = Columns[i];
            if (col.ActiveFilterValues is not { Count: > 0 } values)
                continue;

            filters ??= new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
            var key = GetColumnBindingPath(col);
            if (string.IsNullOrWhiteSpace(key))
                key = col.Header ?? $"Col{i}";
            filters[key] = new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);
        }

        return filters ?? (IReadOnlyDictionary<string, IReadOnlySet<string>>)EmptyFilterSnapshot;
    }

    private static readonly Dictionary<string, IReadOnlySet<string>> EmptyFilterSnapshot = new();

    private string GetActiveDataSourceSearchQuery()
    {
        var descriptors = _searchModel?.Descriptors;
        if (descriptors is { Count: > 0 })
        {
            for (var i = 0; i < descriptors.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(descriptors[i].Query))
                    return descriptors[i].Query.Trim();
            }
        }

        return (_searchTextBox?.Text ?? string.Empty).Trim();
    }
}
