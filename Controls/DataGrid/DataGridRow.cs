using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Lightweight non-visual row metadata descriptor carried by <see cref="DataGridPreparingCellForEditEventArgs"/>
/// and the single active editor host in <see cref="DataGridEditorLayer"/>.
/// Rows in the viewport body are self-drawn in <see cref="DataGridCellsLayer"/> and never realized as Visual controls.
/// </summary>
public class DataGridRow : Control
{
    public static readonly new StyledProperty<double> HeightProperty =
        AvaloniaProperty.Register<DataGridRow, double>(nameof(Height), 28);
    public static readonly StyledProperty<int> IndexProperty =
        AvaloniaProperty.Register<DataGridRow, int>(nameof(Index), -1);
    public static readonly StyledProperty<bool> IsSelectedProperty =
        AvaloniaProperty.Register<DataGridRow, bool>(nameof(IsSelected));
    public static readonly StyledProperty<bool> IsValidProperty =
        AvaloniaProperty.Register<DataGridRow, bool>(nameof(IsValid), true);
    public static readonly StyledProperty<DataGridValidationSeverity> ValidationSeverityProperty =
        AvaloniaProperty.Register<DataGridRow, DataGridValidationSeverity>(nameof(ValidationSeverity));

    public int Index { get => GetValue(IndexProperty); set => SetValue(IndexProperty, value); }
    public bool IsSelected { get => GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }
    public bool IsValid { get => GetValue(IsValidProperty); set => SetValue(IsValidProperty, value); }
    public DataGridValidationSeverity ValidationSeverity { get => GetValue(ValidationSeverityProperty); set => SetValue(ValidationSeverityProperty, value); }
    public new double Height { get => GetValue(HeightProperty); set => SetValue(HeightProperty, value); }
    public IReadOnlyList<DataGridCell> Cells => Array.Empty<DataGridCell>();
    public DataGrid? OwningGrid { get; internal set; }
}
