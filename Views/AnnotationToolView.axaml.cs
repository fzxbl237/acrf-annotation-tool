using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AtomUI.Data;
using AtomUI.Desktop.Controls;
using AcrfAnnotationTool.Models;
using AcrfAnnotationTool.ViewModels.Documents;
using AcrfAnnotationTool.Controls;
using AcrfAnnotationTool.Controls.Menus;
using AtomDialog = AtomUI.Desktop.Controls.Dialog;
using AtomDialogButtonClickedEventArgs = AtomUI.Desktop.Controls.DialogButtonClickedEventArgs;
using AtomDialogButtonRole = AtomUI.Desktop.Controls.DialogButtonRole;
using DataGridRowContextRequestedEventArgs = PatChes.Controls.DataGrid.DataGridRowContextRequestedEventArgs;

namespace AcrfAnnotationTool.Views;

public partial class AnnotationToolView : UserControl
{
    private enum CoordinateOperation
    {
        AdjustX,
        AdjustY
    }

    private CoordinateOperation _pendingSelectedRowCoordinateOperation;
    private IReadOnlyList<Annotation> _pendingSelectedRowTargets = Array.Empty<Annotation>();
    private Annotation? _pendingDeletion;

    public AnnotationToolView()
    {
        InitializeComponent();
        foreach (var column in AnnotationGrid.Columns.OfType<PatChes.Controls.DataGrid.DataGridComboBoxColumn>())
            if (Equals(column.Header, "Callout形状")) column.ItemsSource = Annotation.CalloutShapes;
        AnnotationGrid.RowContextRequested += OnAnnotationGridRowContextRequested;
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += OnAttachedToVisualTree;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (VisualRoot is not null)
            AttachCurrentViewModel();
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        AttachCurrentViewModel();
    }

    private void AttachCurrentViewModel()
    {
        if (DataContext is not AcrfDocumentViewModel viewModel)
            return;

        viewModel.AttachAnnotationGrid(AnnotationGrid);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
    }

    private void OnAnnotationGridRowContextRequested(object? sender, DataGridRowContextRequestedEventArgs e)
    {
        if (e.Item is not Annotation annotation || DataContext is not AcrfDocumentViewModel viewModel)
            return;

        viewModel.SelectedItem = annotation;

        var menu = new MenuSurface
        {
            Variant = MenuSurfaceVariant.Context,
            ClosesOnViewportChange = true,
            FocusReturnTarget = AnnotationGrid
        };
        var deleteItem = new MenuEntry { Header = "删除", IsDestructive = true, Icon = new ArcIcon(ArcIcons.Trash2, 16) { Foreground = Avalonia.Media.Brush.Parse("#FF4D4F") } };
        var copyItem = new MenuEntry { Header = "复制", Icon = new ArcIcon(ArcIcons.Copy, 16) };
        var uppercaseItem = new MenuEntry { Header = "大写", Icon = new ArcIcon(ArcIcons.ALargeSmall, 16) };
        var adjustSelectedRowXItem = new MenuEntry { Header = "批量修改选中行 X", Icon = new ArcIcon(ArcIcons.MoveHorizontal, 16) };
        var adjustSelectedRowYItem = new MenuEntry { Header = "批量修改选中行 Y", Icon = new ArcIcon(ArcIcons.MoveVertical, 16) };

        deleteItem.Click += (_, _) => OpenDeleteConfirmationDialog(AnnotationGrid, annotation);
        copyItem.Click += (_, _) => viewModel.CopySelectedCommand.Execute(null);
        uppercaseItem.Click += (_, _) => viewModel.UppercaseSelectedCommand.Execute(null);
        adjustSelectedRowXItem.Click += (_, _) => OpenSelectedRowCoordinateDialog(AnnotationGrid, annotation, CoordinateOperation.AdjustX);
        adjustSelectedRowYItem.Click += (_, _) => OpenSelectedRowCoordinateDialog(AnnotationGrid, annotation, CoordinateOperation.AdjustY);


        menu.Items.Add(copyItem);
        menu.Items.Add(uppercaseItem);
        menu.Items.Add(adjustSelectedRowXItem);
        menu.Items.Add(adjustSelectedRowYItem);
        menu.Items.Add(deleteItem);

        var anchor = e.PlacementTarget;
        var position = e.OriginalEvent.TryGetPosition(anchor, out var pt)
            ? pt
            : AnnotationGrid.GetCellViewportRect(e.RowIndex, 0).Center;
        menu.OpenAt(anchor, position);
        e.Handled = true;
    }

    private void OpenDeleteConfirmationDialog(Control anchor, Annotation annotation)
    {
        _pendingDeletion = annotation;
        DeleteConfirmationDialog.PlacementTarget = anchor;
        DeleteConfirmationDialog.IsOpen = true;
    }

    private void OnDeleteConfirmationDialogButtonClicked(object? sender, AtomDialogButtonClickedEventArgs e)
    {
        if (sender is not AtomDialog dialog || e.SourceButton.Role != AtomDialogButtonRole.AcceptRole)
            return;

        if (DataContext is AcrfDocumentViewModel viewModel && _pendingDeletion is { } annotation)
        {
            viewModel.SelectedItem = annotation;
            viewModel.DeleteSelectedCommand.Execute(null);
        }

        _pendingDeletion = null;
        dialog.IsOpen = false;
    }

    private void OpenSelectedRowCoordinateDialog(Control anchor, Annotation annotation, CoordinateOperation operation)
    {
        var selectedRows = AnnotationGrid.GetSelectedRowItems().OfType<Annotation>().ToList();
        _pendingSelectedRowTargets = selectedRows.Contains(annotation)
            ? selectedRows
            : new List<Annotation> { annotation };
        _pendingSelectedRowCoordinateOperation = operation;
        SelectedRowCoordinateDialog.Title = GetSelectedRowCoordinateOperationTitle(operation);
        SelectedRowCoordinateSummaryText.Text = $"将作用于 {_pendingSelectedRowTargets.Count} 行";
        SelectedRowCoordinateOffsetInput.Value = 0;
        SelectedRowCoordinateErrorText.IsVisible = false;
        SelectedRowCoordinateDialog.PlacementTarget = anchor;
        SelectedRowCoordinateDialog.IsOpen = true;
    }

    private void OnSelectedRowCoordinateDialogButtonClicked(object? sender, AtomDialogButtonClickedEventArgs e)
    {
        if (sender is not AtomDialog dialog || e.SourceButton.Role != AtomDialogButtonRole.AcceptRole)
            return;

        if (SelectedRowCoordinateOffsetInput.Value is not decimal value)
        {
            SelectedRowCoordinateErrorText.Text = "请输入偏移量。";
            SelectedRowCoordinateErrorText.IsVisible = true;
            return;
        }

        int offset;
        try
        {
            offset = checked((int)Math.Round(value, MidpointRounding.AwayFromZero));
        }
        catch (OverflowException)
        {
            SelectedRowCoordinateErrorText.Text = "偏移量超出整数范围。";
            SelectedRowCoordinateErrorText.IsVisible = true;
            return;
        }

        var updates = new List<(Annotation Annotation, int X, int Y)>();
        try
        {
            foreach (var annotation in _pendingSelectedRowTargets)
            {
                var x = annotation.X;
                var y = annotation.Y;
                switch (_pendingSelectedRowCoordinateOperation)
                {
                    case CoordinateOperation.AdjustX:
                        x = checked(x + offset);
                        break;
                    case CoordinateOperation.AdjustY:
                        y = checked(y + offset);
                        break;
                }

                updates.Add((annotation, x, y));
            }
        }
        catch (OverflowException)
        {
            SelectedRowCoordinateErrorText.Text = "坐标更新会超出整数范围，未修改任何观测。";
            SelectedRowCoordinateErrorText.IsVisible = true;
            return;
        }

        foreach (var update in updates)
        {
            update.Annotation.X = update.X;
            update.Annotation.Y = update.Y;
        }

        _pendingSelectedRowTargets = Array.Empty<Annotation>();
        dialog.IsOpen = false;
    }

    private static string GetSelectedRowCoordinateOperationTitle(CoordinateOperation operation) => operation switch
    {
        CoordinateOperation.AdjustX => "批量修改选中行 X",
        CoordinateOperation.AdjustY => "批量修改选中行 Y",
        _ => "批量修改选中行坐标"
    };
}
