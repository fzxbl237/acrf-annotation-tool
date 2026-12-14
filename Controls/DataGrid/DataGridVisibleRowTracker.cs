using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia.Threading;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Tracks ONLY items currently within the realized viewport window (LineWindow).
/// Subscribes to <see cref="INotifyPropertyChanged"/> (for incremental render version bumps)
/// and <see cref="INotifyDataErrorInfo"/> (for property-scoped validation caching) while visible,
/// and unsubscribes immediately when scrolling away or detaching from the visual tree.
/// </summary>
internal sealed class DataGridVisibleRowTracker
{
    private sealed class TrackedRow
    {
        public int Version;
        public Dictionary<string, ValidationSummary>? ValidationByPath;
    }

    private readonly Dictionary<object, TrackedRow> _tracked = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<INotifyDataErrorInfo, HashSet<string>?> _pendingValidation = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> _pendingPropertyChanges = new(ReferenceEqualityComparer.Instance);
    private bool _validationBatchScheduled;
    private bool _propertyBatchScheduled;
    private int _globalVersion = 1;

    public event Action? VisualInvalidated;
    public event Action<object, string?>? ValidationUpdated;

    public int TrackedCount => _tracked.Count;

    public bool IsTracked(object? item) => item is not null && _tracked.ContainsKey(item);

    public int GetItemVersion(object? item)
    {
        if (item is null)
            return _globalVersion;

        return _tracked.TryGetValue(item, out var state)
            ? unchecked(_globalVersion * 397 ^ state.Version)
            : _globalVersion;
    }

    public void BumpAllVersions()
    {
        unchecked { _globalVersion++; }
    }

    public void BumpItemVersion(object? item)
    {
        if (item is not null && _tracked.TryGetValue(item, out var state))
        {
            unchecked { state.Version++; }
        }
        else
        {
            BumpAllVersions();
        }
    }

    /// <summary>
    /// Synchronizes subscriptions to match items in [first, last] (inclusive).
    /// Returns true if the set of tracked items changed.
    /// </summary>
    public bool SyncVisibleWindow(IList items, int first, int last)
    {
        if (items.Count == 0 || first > last || first < 0)
        {
            if (_tracked.Count == 0)
                return false;
            Clear();
            return true;
        }

        var clampedFirst = Math.Clamp(first, 0, items.Count - 1);
        var clampedLast = Math.Clamp(last, clampedFirst, items.Count - 1);

        var active = new HashSet<object>(ReferenceEqualityComparer.Instance);
        for (var i = clampedFirst; i <= clampedLast; i++)
        {
            if (items[i] is { } item)
                active.Add(item);
        }

        return ApplyVisibleSet(active);
    }

    public bool SyncVisibleWindow(Func<int, object?> itemAt, int count, int first, int last)
    {
        if (count <= 0 || first > last || first < 0)
        {
            if (_tracked.Count == 0)
                return false;
            Clear();
            return true;
        }

        var clampedFirst = Math.Clamp(first, 0, count - 1);
        var clampedLast = Math.Clamp(last, clampedFirst, count - 1);

        var active = new HashSet<object>(ReferenceEqualityComparer.Instance);
        for (var i = clampedFirst; i <= clampedLast; i++)
        {
            if (itemAt(i) is { } item)
                active.Add(item);
        }

        return ApplyVisibleSet(active);
    }

    private bool ApplyVisibleSet(HashSet<object> active)
    {
        var changed = false;
        List<object>? stale = null;
        foreach (var existing in _tracked.Keys)
        {
            if (!active.Contains(existing))
            {
                stale ??= new List<object>();
                stale.Add(existing);
            }
        }

        if (stale is not null)
        {
            changed = true;
            for (var i = 0; i < stale.Count; i++)
                Untrack(stale[i]);
        }

        foreach (var item in active)
        {
            if (!_tracked.ContainsKey(item))
            {
                Track(item);
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// Reads cached property-scoped validation summary for a cell, querying <see cref="INotifyDataErrorInfo.GetErrors"/>
    /// lazily only when that property has not yet been cached for this item.
    /// </summary>
    public ValidationSummary GetCellValidation(object? item, string? bindingPath)
    {
        if (item is not INotifyDataErrorInfo indei || string.IsNullOrWhiteSpace(bindingPath))
            return ValidationSummary.None;

        if (_tracked.TryGetValue(item, out var state))
        {
            state.ValidationByPath ??= new Dictionary<string, ValidationSummary>(StringComparer.Ordinal);
            if (state.ValidationByPath.TryGetValue(bindingPath, out var cached))
                return cached;

            var summary = ValidationUtil.ExtractResults(indei.GetErrors(bindingPath));
            state.ValidationByPath[bindingPath] = summary;
            return summary;
        }

        return ValidationUtil.ExtractResults(indei.GetErrors(bindingPath));
    }

    public bool HasAnyTrackedError(IReadOnlyList<DataGridColumn> columns)
    {
        foreach (var (item, state) in _tracked)
        {
            if (item is not INotifyDataErrorInfo { HasErrors: true } indei)
                continue;

            for (var i = 0; i < columns.Count; i++)
            {
                var path = DataGrid.GetColumnBindingPath(columns[i]);
                if (string.IsNullOrWhiteSpace(path))
                    continue;

                if (state.ValidationByPath is not null && state.ValidationByPath.TryGetValue(path, out var cached))
                {
                    if (cached.HasErrors)
                        return true;
                }
                else
                {
                    var summary = ValidationUtil.ExtractResults(indei.GetErrors(path));
                    state.ValidationByPath ??= new Dictionary<string, ValidationSummary>(StringComparer.Ordinal);
                    state.ValidationByPath[path] = summary;
                    if (summary.HasErrors)
                        return true;
                }
            }
        }

        return false;
    }

    public void InvalidateValidationCache(object? item = null, string? propertyName = null)
    {
        if (item is null)
        {
            foreach (var state in _tracked.Values)
            {
                state.ValidationByPath?.Clear();
                unchecked { state.Version++; }
            }
            return;
        }

        if (!_tracked.TryGetValue(item, out var tracked))
            return;

        if (string.IsNullOrWhiteSpace(propertyName))
            tracked.ValidationByPath?.Clear();
        else
            tracked.ValidationByPath?.Remove(propertyName);

        unchecked { tracked.Version++; }
    }

    public void Clear()
    {
        foreach (var item in _tracked.Keys)
            UnsubscribeHandlers(item);
        _tracked.Clear();
        _pendingValidation.Clear();
        _pendingPropertyChanges.Clear();
        _validationBatchScheduled = false;
        _propertyBatchScheduled = false;
    }

    private void Track(object item)
    {
        _tracked[item] = new TrackedRow();
        if (item is INotifyPropertyChanged inpc)
            inpc.PropertyChanged += OnItemPropertyChanged;
        if (item is INotifyDataErrorInfo indei)
            indei.ErrorsChanged += OnItemErrorsChanged;
    }

    private void Untrack(object item)
    {
        if (_tracked.Remove(item))
        {
            UnsubscribeHandlers(item);
            if (item is INotifyDataErrorInfo indei)
                _pendingValidation.Remove(indei);
            _pendingPropertyChanges.Remove(item);
        }
    }

    private void UnsubscribeHandlers(object item)
    {
        if (item is INotifyPropertyChanged inpc)
            inpc.PropertyChanged -= OnItemPropertyChanged;
        if (item is INotifyDataErrorInfo indei)
            indei.ErrorsChanged -= OnItemErrorsChanged;
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is null)
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => EnqueuePropertyChange(sender), DispatcherPriority.Render);
            return;
        }

        if (!_tracked.TryGetValue(sender, out var state))
            return;

        unchecked { state.Version++; }
        VisualInvalidated?.Invoke();
    }

    private void EnqueuePropertyChange(object item)
    {
        if (!_tracked.ContainsKey(item))
            return;

        _pendingPropertyChanges.Add(item);
        if (_propertyBatchScheduled)
            return;

        _propertyBatchScheduled = true;
        Dispatcher.UIThread.Post(FlushPropertyChanges, DispatcherPriority.Render);
    }

    private void FlushPropertyChanges()
    {
        _propertyBatchScheduled = false;
        if (_pendingPropertyChanges.Count == 0)
            return;

        var changed = false;
        foreach (var item in _pendingPropertyChanges)
        {
            if (_tracked.TryGetValue(item, out var state))
            {
                unchecked { state.Version++; }
                changed = true;
            }
        }
        _pendingPropertyChanges.Clear();

        if (changed)
            VisualInvalidated?.Invoke();
    }

    private void OnItemErrorsChanged(object? sender, DataErrorsChangedEventArgs e)
    {
        if (sender is not INotifyDataErrorInfo indei)
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => EnqueueValidationUpdate(indei, e.PropertyName), DispatcherPriority.Render);
            return;
        }

        if (!_tracked.ContainsKey(indei))
            return;

        ApplyValidationUpdate(indei, e.PropertyName);
    }

    private void EnqueueValidationUpdate(INotifyDataErrorInfo indei, string? propertyName)
    {
        if (!_tracked.ContainsKey(indei))
            return;

        if (string.IsNullOrWhiteSpace(propertyName))
        {
            _pendingValidation[indei] = null;
        }
        else if (_pendingValidation.TryGetValue(indei, out var props))
        {
            props?.Add(propertyName);
        }
        else
        {
            _pendingValidation[indei] = new HashSet<string>(StringComparer.Ordinal) { propertyName };
        }

        if (_validationBatchScheduled)
            return;

        _validationBatchScheduled = true;
        Dispatcher.UIThread.Post(FlushValidationUpdates, DispatcherPriority.Render);
    }

    private void FlushValidationUpdates()
    {
        _validationBatchScheduled = false;
        if (_pendingValidation.Count == 0)
            return;

        var batch = new List<(INotifyDataErrorInfo Item, HashSet<string>? Props)>(_pendingValidation.Count);
        foreach (var pair in _pendingValidation)
            batch.Add((pair.Key, pair.Value));
        _pendingValidation.Clear();

        foreach (var (indei, props) in batch)
        {
            if (!_tracked.ContainsKey(indei))
                continue;

            if (props is null)
            {
                ApplyValidationUpdate(indei, null);
            }
            else
            {
                foreach (var prop in props)
                    ApplyValidationUpdate(indei, prop);
            }
        }
    }

    private void ApplyValidationUpdate(INotifyDataErrorInfo indei, string? propertyName)
    {
        if (!_tracked.TryGetValue(indei, out var state))
            return;

        if (string.IsNullOrWhiteSpace(propertyName))
        {
            state.ValidationByPath?.Clear();
        }
        else
        {
            state.ValidationByPath ??= new Dictionary<string, ValidationSummary>(StringComparer.Ordinal);
            state.ValidationByPath[propertyName] = indei.HasErrors
                ? ValidationUtil.ExtractResults(indei.GetErrors(propertyName))
                : ValidationSummary.None;
        }

        unchecked { state.Version++; }
        ValidationUpdated?.Invoke(indei, propertyName);
        VisualInvalidated?.Invoke();
    }
}
