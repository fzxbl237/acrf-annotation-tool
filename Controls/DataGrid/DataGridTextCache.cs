using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Two-generation cache of <see cref="TextLayout"/> instances for self-drawn cells:
/// layouts used in a frame survive to the next frame; evicted layouts are disposed automatically
/// at the start of the following frame (zero allocation once the viewport is steady).
/// </summary>
internal sealed class DataGridTextCache
{
    public static readonly FontFeatureCollection TabularNumbers = new() { FontFeature.Parse("tnum") };

    private readonly struct Key : IEquatable<Key>
    {
        public readonly object Owner;
        public readonly int ColumnIndex;
        public readonly int Slot;

        public Key(object owner, int columnIndex, int slot)
        {
            Owner = owner;
            ColumnIndex = columnIndex;
            Slot = slot;
        }

        public bool Equals(Key other) =>
            ReferenceEquals(Owner, other.Owner) && ColumnIndex == other.ColumnIndex && Slot == other.Slot;

        public override bool Equals(object? obj) => obj is Key other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(Owner), ColumnIndex, Slot);
    }

    private sealed class Entry
    {
        public int Version = int.MinValue;
        public int StyleHash;
        public string Text = string.Empty;
        public TextLayout? Layout;
        public Typeface Typeface;
        public double FontSize;
        public IBrush? Brush;
        public Color BrushColor;
        public bool HasBrushColor;
        public double MaxWidth = -1;
        public TextTrimming? Trimming;
        public bool TabularNumbers;
    }

    private Dictionary<Key, Entry> _current = new();
    private Dictionary<Key, Entry> _previous = new();

    public int Count => _current.Count;

    public void BeginFrame()
    {
        (_previous, _current) = (_current, _previous);
        Release(_current);
        _current.Clear();
    }

    public void Clear()
    {
        Release(_current);
        Release(_previous);
        _current.Clear();
        _previous.Clear();
    }

    private static void Release(Dictionary<Key, Entry> entries)
    {
        foreach (var entry in entries.Values)
        {
            entry.Layout?.Dispose();
            entry.Layout = null;
        }
    }

    public TextLayout? Get<TState>(
        object owner,
        int columnIndex,
        int slot,
        int version,
        int styleHash,
        TState state,
        Func<TState, string> textGetter,
        Typeface typeface,
        double fontSize,
        IBrush brush,
        double maxWidth,
        TextTrimming trimming,
        bool tabularNumbers = false)
    {
        var key = new Key(owner, columnIndex, slot);
        if (!_current.TryGetValue(key, out var entry))
        {
            if (_previous.Remove(key, out entry))
            {
                _current[key] = entry;
            }
            else
            {
                entry = new Entry();
                _current[key] = entry;
            }
        }

        var width = Math.Max(1d, maxWidth);
        var stale = entry.Version != version || entry.StyleHash != styleHash;
        if (stale)
        {
            entry.Version = version;
            entry.StyleHash = styleHash;
            entry.Text = textGetter(state);
        }

        if (string.IsNullOrEmpty(entry.Text))
        {
            entry.Layout?.Dispose();
            entry.Layout = null;
            return null;
        }

        var hasColor = brush is ISolidColorBrush solid;
        var brushColor = hasColor ? ((ISolidColorBrush)brush).Color : default;

        if (stale
            || entry.Layout is null
            || Math.Abs(entry.MaxWidth - width) > 0.5
            || Math.Abs(entry.FontSize - fontSize) > 0.01
            || !ReferenceEquals(entry.Brush, brush)
            || entry.HasBrushColor != hasColor
            || (hasColor && entry.BrushColor != brushColor)
            || entry.Typeface != typeface
            || !Equals(entry.Trimming, trimming)
            || entry.TabularNumbers != tabularNumbers)
        {
            entry.Layout?.Dispose();
            entry.Typeface = typeface;
            entry.FontSize = fontSize;
            entry.Brush = brush;
            entry.HasBrushColor = hasColor;
            entry.BrushColor = brushColor;
            entry.MaxWidth = width;
            entry.Trimming = trimming;
            entry.TabularNumbers = tabularNumbers;
            entry.Layout = new TextLayout(
                entry.Text,
                typeface,
                fontSize,
                brush,
                TextAlignment.Left,
                TextWrapping.NoWrap,
                trimming,
                textDecorations: null,
                FlowDirection.LeftToRight,
                maxWidth: width,
                maxHeight: double.PositiveInfinity,
                lineHeight: double.NaN,
                letterSpacing: 0,
                maxLines: 1,
                fontFeatures: tabularNumbers ? TabularNumbers : null);
        }

        return entry.Layout;
    }

    public string GetString<TState>(
        object owner,
        int columnIndex,
        int slot,
        int version,
        TState state,
        Func<TState, string> textGetter)
    {
        var key = new Key(owner, columnIndex, slot);
        if (!_current.TryGetValue(key, out var entry))
        {
            if (_previous.Remove(key, out entry))
            {
                _current[key] = entry;
            }
            else
            {
                entry = new Entry();
                _current[key] = entry;
            }
        }

        if (entry.Version != version)
        {
            entry.Version = version;
            entry.Text = textGetter(state);
            entry.Layout?.Dispose();
            entry.Layout = null;
        }

        return entry.Text;
    }

    public string? TryGetCachedText(object owner, int columnIndex, int slot = 0) =>
        _current.TryGetValue(new Key(owner, columnIndex, slot), out var entry) ? entry.Text : null;

    public bool? TryGetCachedTabularNumbers(object owner, int columnIndex, int slot = 0) =>
        _current.TryGetValue(new Key(owner, columnIndex, slot), out var entry) ? entry.TabularNumbers : null;
}
