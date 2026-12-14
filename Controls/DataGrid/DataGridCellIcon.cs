using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PatChes.Controls.DataGrid;

public enum DataGridCellIconKind
{
    None,
    ChevronDown,
    Clock,
    Calendar
}

/// <summary>
/// Lightweight, zero-template decorative icon for DataGrid display cells.
/// </summary>
internal sealed class DataGridCellIcon : Control
{
    private const double ViewBoxSize = 1024d;
    private const double GlyphSize = 12d;

    private static readonly Geometry ChevronDownGeometry = Geometry.Parse(
        "M884 256h-75c-5.1 0-9.9 2.5-12.9 6.6L512 654.2 227.9 262.6c-3-4.1-7.8-6.6-12.9-6.6h-75c-6.5 0-10.3 7.4-6.5 12.7l352.6 486.1c12.8 17.6 39 17.6 51.7 0l352.6-486.1c3.9-5.3.1-12.7-6.4-12.7z");

    private static readonly Geometry ClockGeometry = Geometry.Parse(
        "M512 64C264.6 64 64 264.6 64 512s200.6 448 448 448 448-200.6 448-448S759.4 64 512 64zm0 820c-205.4 0-372-166.6-372-372s166.6-372 372-372 372 166.6 372 372-166.6 372-372 372z " +
        "M686.7 638.6L544.1 535.5V288c0-4.4-3.6-8-8-8H488c-4.4 0-8 3.6-8 8v275.4c0 2.6 1.2 5 3.3 6.5l165.4 120.6c3.6 2.6 8.6 1.8 11.2-1.7l28.6-39c2.6-3.7 1.8-8.7-1.8-11.2z");

    private static readonly Geometry CalendarGeometry = Geometry.Parse(
        "M880 184H712v-64c0-4.4-3.6-8-8-8h-56c-4.4 0-8 3.6-8 8v64H384v-64c0-4.4-3.6-8-8-8h-56c-4.4 0-8 3.6-8 8v64H144c-17.7 0-32 14.3-32 32v664c0 17.7 14.3 32 32 32h736c17.7 0 32-14.3 32-32V216c0-17.7-14.3-32-32-32zm-40 656H184V460h656v380z" +
        "M184 392V256h128v48c0 4.4 3.6 8 8 8h56c4.4 0 8-3.6 8-8v-48h256v48c0 4.4 3.6 8 8 8h56c4.4 0 8-3.6 8-8v-48h128v136H184z");

    private DataGridCellIconKind _kind;

    public DataGridCellIcon(DataGridCellIconKind kind = DataGridCellIconKind.None)
    {
        Width = 18;
        Height = 18;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Right;
        Margin = new Thickness(0, 0, 4, 0);
        IsHitTestVisible = false;
        Focusable = false;
        _kind = kind;
        IsVisible = kind != DataGridCellIconKind.None;
    }

    public DataGridCellIconKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value)
                return;

            _kind = value;
            IsVisible = value != DataGridCellIconKind.None;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        DrawGlyph(context, _kind, new Rect(Bounds.Size), DataGridBrushes.MutedText);
    }

    internal static void DrawGlyph(DrawingContext context, DataGridCellIconKind kind, Rect bounds, IBrush brush)
    {
        var geometry = kind switch
        {
            DataGridCellIconKind.ChevronDown => ChevronDownGeometry,
            DataGridCellIconKind.Clock => ClockGeometry,
            DataGridCellIconKind.Calendar => CalendarGeometry,
            _ => null
        };
        if (geometry == null || bounds.Width <= 0 || bounds.Height <= 0)
            return;

        var size = Math.Min(GlyphSize, Math.Min(bounds.Width, bounds.Height));
        var scale = size / ViewBoxSize;
        var offsetX = bounds.X + (bounds.Width - size) * 0.5;
        var offsetY = bounds.Y + (bounds.Height - size) * 0.5;

        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY)))
        {
            context.DrawGeometry(brush, null, geometry);
        }
    }
}
