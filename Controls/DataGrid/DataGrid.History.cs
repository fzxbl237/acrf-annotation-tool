using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Threading;
using AtomIconButton = AtomUI.Desktop.Controls.IconButton;

namespace PatChes.Controls.DataGrid;

public partial class DataGrid
{
    private sealed record CellChange(object Item, DataGridBoundColumn.ItemProperty Property, object? Before, object? After);
    private sealed record HistoryEntry(List<CellChange> Cells, Action? Undo = null, Action? Redo = null, object? RestoredItem = null);

    private readonly LinkedList<HistoryEntry> _past = new();
    private readonly Stack<HistoryEntry> _future = new();
    private List<CellChange>? _pendingChanges;
    private bool _replayingHistory;
    private bool _canUndo;
    private bool _canRedo;
    private AtomIconButton? _undoButton;
    private AtomIconButton? _redoButton;

    public static readonly StyledProperty<int> UndoLimitProperty =
        AvaloniaProperty.Register<DataGrid, int>(nameof(UndoLimit), 100, coerce: (_, value) => Math.Max(0, value));
    public static readonly DirectProperty<DataGrid, bool> CanUndoProperty =
        AvaloniaProperty.RegisterDirect<DataGrid, bool>(nameof(CanUndo), grid => grid.CanUndo);
    public static readonly DirectProperty<DataGrid, bool> CanRedoProperty =
        AvaloniaProperty.RegisterDirect<DataGrid, bool>(nameof(CanRedo), grid => grid.CanRedo);

    public int UndoLimit { get => GetValue(UndoLimitProperty); set => SetValue(UndoLimitProperty, value); }
    public bool CanUndo => _canUndo;
    public bool CanRedo => _canRedo;

    private sealed class HistoryScope(DataGrid grid) : IDisposable
    {
        public void Dispose()
        {
            var changes = grid._pendingChanges;
            grid._pendingChanges = null;
            if (changes is { Count: > 0 })
                grid.PushHistory(changes);
        }
    }

    private IDisposable BeginHistory()
    {
        _pendingChanges = new List<CellChange>();
        return new HistoryScope(this);
    }

    private static bool PropertiesMatch(DataGridBoundColumn.ItemProperty? left, DataGridBoundColumn.ItemProperty? right) =>
        left is not null && ReferenceEquals(left, right);

    private void RecordChange(object item, DataGridBoundColumn.ItemProperty property, object? before)
    {
        var after = property.GetValue(item);
        if (_replayingHistory || Equals(before, after))
            return;

        var change = new CellChange(item, property, before, after);
        if (_pendingChanges is not null)
            _pendingChanges.Add(change);
        else
            PushHistory(new List<CellChange> { change });
    }

    private void WriteValue(object item, DataGridBoundColumn.ItemProperty property, object? value)
    {
        var before = property.GetValue(item);
        property.SetValue(item, value);
        RecordChange(item, property, before);
    }

    private void PushHistory(List<CellChange> changes) => PushHistory(new HistoryEntry(changes));

    private void PushHistory(HistoryEntry entry)
    {
        _future.Clear();
        if (UndoLimit > 0)
            _past.AddLast(entry);
        TrimHistory();
    }

    public void RecordUndoableAction(Action undo, Action redo, object? restoredItem = null)
    {
        if (_replayingHistory)
            return;
        PushHistory(new HistoryEntry(new List<CellChange>(), undo, redo, restoredItem));
    }

    private void TrimHistory()
    {
        while (_past.Count > UndoLimit)
            _past.RemoveFirst();
        if (UndoLimit == 0)
            _future.Clear();
        UpdateUndoState();
    }

    private void UpdateUndoState()
    {
        SetAndRaise(CanUndoProperty, ref _canUndo, _past.Count > 0);
        SetAndRaise(CanRedoProperty, ref _canRedo, _future.Count > 0);
        if (_undoButton is not null)
            _undoButton.IsEnabled = CanUndo && !IsReadOnly;
        if (_redoButton is not null)
            _redoButton.IsEnabled = CanRedo && !IsReadOnly;
    }

    public void ClearHistory()
    {
        _past.Clear();
        _future.Clear();
        UpdateUndoState();
    }

    public void Undo() => ReplayHistory(true);
    public void Redo() => ReplayHistory(false);

    private void ReplayHistory(bool undo)
    {
        if (IsReadOnly)
            return;
        CancelEdit();
        var entry = undo ? _past.Last?.Value : _future.Count > 0 ? _future.Peek() : null;
        if (entry is null)
            return;

        var changes = entry.Cells;
        var appliedChanges = new List<CellChange>();
        _replayingHistory = true;
        try
        {
            var beforeAction = entry.Undo is not null ? SnapshotBoundValues(entry.RestoredItem) : null;
            (undo ? entry.Undo : entry.Redo)?.Invoke();
            InvalidateItemsCache();

            if (beforeAction is not null)
            {
                foreach (var (item, property, before) in beforeAction)
                {
                    if (FindItemIndex(item) < 0)
                        continue;
                    var after = property.GetValue(item);
                    if (!Equals(before, after))
                        appliedChanges.Add(new CellChange(item, property, before, after));
                }
            }

            foreach (var change in undo ? changes.AsEnumerable().Reverse() : changes)
            {
                if (FindItemIndex(change.Item) >= 0)
                {
                    var before = change.Property.GetValue(change.Item);
                    change.Property.SetValue(change.Item, undo ? change.Before : change.After);
                    if (!Equals(before, change.Property.GetValue(change.Item)))
                        appliedChanges.Add(change);
                }
            }
        }
        catch
        {
            ClearHistory();
            throw;
        }
        finally
        {
            _replayingHistory = false;
        }

        if (undo)
        {
            _past.RemoveLast();
            _future.Push(entry);
        }
        else
        {
            _future.Pop();
            _past.AddLast(entry);
        }

        TrimHistory();
        _visibleRowTracker.BumpAllVersions();
        RefreshSearchResults();
        UpdateReplaceStatus();
        _viewport?.TemplateLayer.RefreshItems();
        _viewport?.InvalidateBodyLayers();
        RevealHistoryChanges(appliedChanges);

        if (entry.Undo is not null)
        {
            ClearSelectedCells();
            _currentPosition = null;
            if (undo && entry.RestoredItem is { } item && FindItemIndex(item) is var index && index >= 0)
            {
                SelectedItem = item;
                SelectedIndex = index;
                ScrollIntoView(item);
                var firstCol = GetFirstVisibleColumnIndex();
                if (firstCol >= 0)
                    FocusCell(index, firstCol);
                else
                    FocusGridSurface();
            }
            else
            {
                SelectedIndex = SelectedItem is { } selected ? FindItemIndex(selected) : -1;
                FocusGridSurface();
            }
        }

        ScheduleHistoryFlash(entry, appliedChanges);
    }

    private HashSet<DataGridCellPosition> GetHistoryChangePositions(IReadOnlyList<CellChange> changes)
    {
        var items = GetItemsList();
        var rowIndices = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        for (var row = 0; row < items.Count; row++)
        {
            if (items[row] is { } item)
                rowIndices.TryAdd(item, row);
        }

        var positions = new HashSet<DataGridCellPosition>();
        foreach (var change in changes)
        {
            if (!rowIndices.TryGetValue(change.Item, out var row))
                continue;
            for (var column = 0; column < Columns.Count; column++)
            {
                if (Columns[column] is DataGridBoundColumn { IsVisible: true, BindingPath: { } path } &&
                    PropertiesMatch(DataGridBoundColumn.GetItemProperty(change.Item, path), change.Property))
                {
                    positions.Add(new DataGridCellPosition(row, column));
                }
            }
        }
        return positions;
    }

    private void RevealHistoryChanges(IReadOnlyList<CellChange> changes)
    {
        if (SelectionUnit != DataGridSelectionUnit.Cell || changes.Count == 0)
            return;

        var items = GetItemsList();
        var selection = GetHistoryChangePositions(changes);
        if (selection.Count == 0)
            return;

        var anchor = selection.OrderBy(position => position.RowIndex).ThenBy(position => position.ColumnIndex).First();
        SelectedIndex = anchor.RowIndex;
        SelectedItem = items[anchor.RowIndex];
        EnsureRowVisible(anchor.RowIndex);
        EnsureHistoryColumnVisible(anchor.ColumnIndex);

        _cellSelectionAnchor = anchor;
        _currentPosition = anchor;
        ReplaceCellSelection(selection);
        _viewport?.SelectionOverlay.SelectionChanged();
        FocusGridSurface();
    }

    private void ScheduleHistoryFlash(HistoryEntry entry, IReadOnlyList<CellChange> changes)
    {
        Dispatcher.UIThread.Post(() => FlashHistoryChanges(entry, changes), DispatcherPriority.Render);
    }

    private void FlashHistoryChanges(HistoryEntry entry, IReadOnlyList<CellChange> changes)
    {
        if (_viewport?.SelectionOverlay is not { } overlay)
            return;

        var positions = GetHistoryChangePositions(changes);
        if (positions.Count == 0 && entry.RestoredItem is { } restored)
        {
            var row = FindItemIndex(restored);
            var column = Columns
                .Select((value, index) => (value, index))
                .FirstOrDefault(pair => pair.value is DataGridBoundColumn { IsVisible: true });
            if (row >= 0 && column.value is not null)
                positions.Add(new DataGridCellPosition(row, column.index));
        }

        if (positions.Count > 0)
            overlay.Flash(positions);
    }

    private List<(object Item, DataGridBoundColumn.ItemProperty Property, object? Before)> SnapshotBoundValues(object? item)
    {
        var result = new List<(object, DataGridBoundColumn.ItemProperty, object?)>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var candidate in new[] { item, SelectedItem })
        {
            if (candidate is null || !seen.Add(candidate))
                continue;
            foreach (var column in Columns)
            {
                if (column is not DataGridBoundColumn { IsVisible: true, BindingPath: { } path })
                    continue;
                var property = DataGridBoundColumn.GetItemProperty(candidate, path);
                if (property?.CanRead != true)
                    continue;
                result.Add((candidate, property, property.GetValue(candidate)));
            }
        }
        return result;
    }
}
