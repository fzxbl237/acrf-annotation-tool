using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Path = Avalonia.Controls.Shapes.Path;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Lightweight cell host used exclusively by <see cref="DataGridEditorLayer"/> for the single active editing cell.
/// Normal display cells are self-drawn in <see cref="DataGridCellsLayer"/> and never instantiate <see cref="DataGridCell"/> controls.
/// </summary>
public class DataGridCell : Control
{
    private const string EditingTextBoxClass = "mini-editing-textbox";
    private const string EditingComboBoxClass = "mini-editing-combobox";

    public static readonly StyledProperty<DataGridColumn?> ColumnProperty =
        AvaloniaProperty.Register<DataGridCell, DataGridColumn?>(nameof(Column));
    public static readonly StyledProperty<object?> DataItemProperty =
        AvaloniaProperty.Register<DataGridCell, object?>(nameof(DataItem));
    public static readonly StyledProperty<bool> IsSelectedProperty =
        AvaloniaProperty.Register<DataGridCell, bool>(nameof(IsSelected));
    public static readonly StyledProperty<bool> IsEditingProperty =
        AvaloniaProperty.Register<DataGridCell, bool>(nameof(IsEditing));
    public static readonly StyledProperty<bool> IsValidProperty =
        AvaloniaProperty.Register<DataGridCell, bool>(nameof(IsValid), true);
    public static readonly StyledProperty<DataGridValidationSeverity> ValidationSeverityProperty =
        AvaloniaProperty.Register<DataGridCell, DataGridValidationSeverity>(nameof(ValidationSeverity));
    public new static readonly StyledProperty<double> WidthProperty =
        AvaloniaProperty.Register<DataGridCell, double>(nameof(Width));

    private Border? _border;
    private Control? _editingElement;
    private object? _uneditedValue;

    public DataGridCell()
    {
        Focusable = true;
    }

    public DataGridColumn? Column { get => GetValue(ColumnProperty); set => SetValue(ColumnProperty, value); }
    public object? DataItem { get => GetValue(DataItemProperty); set => SetValue(DataItemProperty, value); }
    public bool IsSelected { get => GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }
    public bool IsEditing { get => GetValue(IsEditingProperty); set => SetValue(IsEditingProperty, value); }
    public bool IsValid { get => GetValue(IsValidProperty); set => SetValue(IsValidProperty, value); }
    public DataGridValidationSeverity ValidationSeverity { get => GetValue(ValidationSeverityProperty); set => SetValue(ValidationSeverityProperty, value); }
    public new double Width { get => GetValue(WidthProperty); set => SetValue(WidthProperty, value); }
    public DataGridRow? OwningRow { get; internal set; }
    public bool IsEditingInternal => IsEditing;

    /// <summary>The active editing control currently hosted inside this cell.</summary>
    public Control? ContentControl { get; internal set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_border != null)
        {
            _border.Measure(availableSize);
            return _border.DesiredSize;
        }
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _border?.Arrange(new Rect(finalSize));
        return finalSize;
    }

    private Border EnsureBorder()
    {
        if (_border != null)
            return _border;

        _border = new Border { ClipToBounds = true };
        LogicalChildren.Add(_border);
        VisualChildren.Add(_border);
        return _border;
    }

    internal bool BeginEditForOverlay(RoutedEventArgs? editingEventArgs)
    {
        if (Column == null || !Column.CanEditItem(DataItem) || IsEditing)
            return false;

        var editingElement = Column.GenerateEditingElement(this, DataItem);
        if (editingElement == null)
            return false;

        if (editingElement is TextBox tb)
            tb.Classes.Add(EditingTextBoxClass);
        else if (editingElement is ComboBox cb)
            cb.Classes.Add(EditingComboBoxClass);

        var border = EnsureBorder();
        border.ClipToBounds = Column is not DataGridAutoCompleteColumn;
        UpdateEditSurface(border);
        border.Child = editingElement;
        _editingElement = editingElement;
        ContentControl = editingElement;
        IsEditing = true;
        _uneditedValue = Column.PrepareCellForEdit(editingElement, editingEventArgs);
        return true;
    }

    internal void FocusEditor()
    {
        _editingElement?.Focus();
    }

    internal void ApplyInitialTextInput(string text)
    {
        if (!IsEditing || _editingElement is not { } element)
            return;

        if (element is TemplatedControl control)
            control.ApplyTemplate();

        if (Column?.GetTextInputEditor(element) is not { } editor)
        {
            element.Focus();
            return;
        }

        if (TopLevel.GetTopLevel(editor) == null)
            UpdateLayout();
        editor.ApplyTemplate();
        editor.Focus();
        editor.SelectAll();
        editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = text });
    }

    internal object? CommitEditForOverlay()
    {
        if (!IsEditing || _editingElement == null || Column == null)
            return null;

        var value = Column.CommitCellEdit(_editingElement);
        ClearOverlayEdit();
        return value;
    }

    internal void CancelEditForOverlay()
    {
        if (!IsEditing || _editingElement == null || Column == null)
            return;

        Column.CancelCellEdit(_editingElement, _uneditedValue);
        ClearOverlayEdit();
    }

    internal void ClearOverlayEdit()
    {
        IsEditing = false;
        if (_border != null)
        {
            _border.ClipToBounds = true;
            _border.Child = null;
        }
        _editingElement = null;
        _uneditedValue = null;
        ContentControl = null;
    }

    private void UpdateEditSurface(Border border)
    {
        border.Background = DataGridBrushes.Surface;
        border.BorderBrush = Brushes.Transparent;
        border.BorderThickness = new Thickness(0);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (FloatingBar.IsPopupSource(e.Source))
            return;

        base.OnPointerPressed(e);
        if (IsEditing)
        {
            if (Column is DataGridAutoCompleteColumn || IsAutoCompleteEditingElement(_editingElement))
                return;
            e.Handled = true;
        }
    }

    private static bool IsAutoCompleteEditingElement(Control? element) =>
        element is AtomUI.Desktop.Controls.AbstractAutoComplete ||
        (element is Panel panel && panel.Children.OfType<AtomUI.Desktop.Controls.AbstractAutoComplete>().Any());

    private static (IBrush Background, IBrush Border, IBrush BadgeBackground, IBrush BadgeText) ResolveSeveritySurface(
        DataGridValidationSeverity severity) =>
        severity switch
        {
            DataGridValidationSeverity.InValid or DataGridValidationSeverity.Error =>
                (DataGridBrushes.ErrorTip, DataGridBrushes.ErrorBorder, DataGridBrushes.ErrorFill, DataGridBrushes.ErrorText),
            DataGridValidationSeverity.Info =>
                (DataGridBrushes.InfoTip, DataGridBrushes.InfoBorder, DataGridBrushes.InfoFill, DataGridBrushes.InfoText),
            _ =>
                (DataGridBrushes.WarningTip, DataGridBrushes.WarningBorder, DataGridBrushes.WarningFill, DataGridBrushes.WarningText),
        };

    internal static Border? CreateValidationCard(
        Control scaleOwner,
        IReadOnlyList<DataGridValidationResult> validationResults,
        DataGridValidationSeverity maxSeverity)
    {
        if (maxSeverity == DataGridValidationSeverity.None || validationResults.Count == 0)
            return null;

        var (surfaceBackground, surfaceBorder, _, _) = ResolveSeveritySurface(maxSeverity);

        var container = new StackPanel
        {
            Spacing = 0,
            MaxWidth = 340,
        };

        var itemCount = 0;
        for (var r = 0; r < validationResults.Count; r++)
        {
            var result = validationResults[r];
            var (itemAccent, itemIconGeometry) = DataGridCellsLayer.ResolveSeverityIcon(result.Severity);
            var (_, itemBadgeBorder, itemBadgeBg, itemBadgeText) = ResolveSeveritySurface(result.Severity);

            var lines = (result.Message ?? string.Empty)
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length == 0)
                continue;

            for (var i = 0; i < lines.Length; i++)
            {
                var hairline = DataGridHairline.GetThickness(scaleOwner);
                if (itemCount++ > 0)
                {
                    container.Children.Add(new Border
                    {
                        Height = hairline,
                        Background = DataGridBrushes.Divider,
                        Margin = new Thickness(0, 8),
                    });
                }

                var (ruleId, bodyText) = SplitRulePrefix(lines[i]);
                var rowGrid = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                    ColumnSpacing = 8,
                };

                var icon = new Path
                {
                    Data = itemIconGeometry,
                    Stretch = Stretch.Uniform,
                    Width = 14,
                    Height = 14,
                    Fill = itemAccent,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, ruleId != null ? 2 : 3, 0, 0),
                };
                Grid.SetColumn(icon, 0);
                rowGrid.Children.Add(icon);

                if (ruleId != null)
                {
                    var contentStack = new StackPanel { Spacing = 4 };
                    var ruleBadge = new Border
                    {
                        Background = itemBadgeBg,
                        BorderBrush = itemBadgeBorder,
                        BorderThickness = new Thickness(hairline),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(6, 1),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Child = new SelectableTextBlock
                        {
                            IsTabStop = false,
                            Background = Brushes.Transparent,
                            SelectionBrush = DataGridBrushes.Selected,
                            Text = ruleId,
                            FontSize = 11,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = itemBadgeText,
                        },
                    };
                    var messageText = CreateValidationMessage(bodyText);
                    contentStack.Children.Add(ruleBadge);
                    contentStack.Children.Add(messageText);
                    Grid.SetColumn(contentStack, 1);
                    rowGrid.Children.Add(contentStack);
                }
                else
                {
                    var messageText = CreateValidationMessage(bodyText);
                    messageText.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(messageText, 1);
                    rowGrid.Children.Add(messageText);
                }

                container.Children.Add(rowGrid);
            }
        }

        if (itemCount == 0)
            return null;

        return new Border
        {
            Child = new ScrollViewer
            {
                Content = container,
                MaxHeight = 240,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            Background = surfaceBackground,
            BorderBrush = surfaceBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10),
            MaxWidth = 366,
        };
    }

    private static SelectableTextBlock CreateValidationMessage(string text) => new()
    {
        IsTabStop = false,
        Background = Brushes.Transparent,
        SelectionBrush = DataGridBrushes.Selected,
        Text = text,
        Foreground = DataGridBrushes.Text,
        FontSize = 12.5,
        LineHeight = 18,
        TextWrapping = TextWrapping.Wrap,
    };

    private static (string? RuleId, string Message) SplitRulePrefix(string line)
    {
        if (line.Length > 3 && line[0] == '[')
        {
            var closeIdx = line.IndexOf(']');
            if (closeIdx > 1 && closeIdx < 24)
            {
                var ruleId = line[1..closeIdx].Trim();
                var rest = line[(closeIdx + 1)..].Trim();
                if (ruleId.Length > 0 && rest.Length > 0)
                    return (ruleId, rest);
            }
        }
        return (null, line);
    }
}
