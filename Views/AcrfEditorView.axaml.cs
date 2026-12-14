using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AcrfAnnotationTool.Controls;
using AcrfAnnotationTool.Models;
using AcrfAnnotationTool.ViewModels.Documents;
using AcrfAnnotationTool.Services;
using AcrfAnnotationTool.Services.Crf;
using AtomDialog = AtomUI.Desktop.Controls.Dialog;
using AtomDialogButtonClickedEventArgs = AtomUI.Desktop.Controls.DialogButtonClickedEventArgs;
using AtomDialogButtonRole = AtomUI.Desktop.Controls.DialogButtonRole;

namespace AcrfAnnotationTool.Views;

public partial class AcrfEditorView : UserControl
{
    private static readonly string[] CrfDatabaseTypeNames =
    [
        "Rave",
        "VieDoc",
        "Aurora Prime",
        "Taimei",
        "Clinflash"
    ];

    private enum CoordinateOperation
    {
        AdjustX,
        AdjustY
    }

    private TopLevel? _shortcutRoot;
    private bool _crfExtractionRunning;
    private CoordinateOperation _pendingCoordinateOperation;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _shortcutRoot = TopLevel.GetTopLevel(this);
        _shortcutRoot?.AddHandler(KeyDownEvent, OnDocumentHistoryKeyDown, RoutingStrategies.Bubble);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _shortcutRoot?.RemoveHandler(KeyDownEvent, OnDocumentHistoryKeyDown);
        _shortcutRoot = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnDocumentHistoryKeyDown(object? sender, KeyEventArgs e)
    {
        if (DomainAnnotationSettingsPopover.IsOpen)
            return;

        if (e.Handled || !IsVisible || !IsEffectivelyEnabled ||
            !e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
            (e.KeyModifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) != 0 ||
            e.Key is not (Key.Z or Key.Y) ||
            DataContext is not AcrfDocumentViewModel viewModel)
            return;

        // A recycled cell may no longer own focus; use the document's shared history instead.
        // Never take text undo away from an editor, even when it has no local undo left.
        var focused = _shortcutRoot?.FocusManager?.GetFocusedElement() as Visual;
        for (var visual = focused ?? e.Source as Visual; visual != null; visual = visual.GetVisualParent())
        {
            if (visual is TextBox or AtomUI.Desktop.Controls.LineEdit)
                return;
        }
        if (_shortcutRoot?.GetVisualDescendants().OfType<AtomDialog>()
                .Any(dialog => dialog.IsOpen && dialog.IsModal) == true)
            return;

        var redo = e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (viewModel.TryReplayAnnotationHistory(redo))
            e.Handled = true;
    }

    public AcrfEditorView()
    {
        InitializeComponent();
        CrfExtractionTypeComboBox.ItemsSource = CrfDatabaseTypeNames;
        CrfExtractionTypeComboBox.SelectedIndex = 0;
        PdfDock.DockHost = PanelDock;
        var settings = ApplicationSettingsStore.Load();
        if (settings.PanelDock is { } panelLayout) PanelDock.RestoreLayoutState(panelLayout);
        if (settings.PdfDock is { } pdfLayout) PdfDock.RestoreLayoutState(pdfLayout);
        OpenPdfButton.AsyncAction = () => DataContext is AcrfDocumentViewModel vm
            ? vm.OpenPdfWithResultAsync() : Task.FromResult(false);
        ImportSpecButton.AsyncAction = () => DataContext is AcrfDocumentViewModel vm
            ? vm.ImportWithResultAsync() : Task.FromResult(false);
        ExportSpecButton.AsyncAction = async () => DataContext is AcrfDocumentViewModel vm &&
            await vm.ExportSpecAsync() == SpecExportOutcome.Succeeded;
        SavePdfButton.AsyncAction = () => DataContext is AcrfDocumentViewModel vm
            ? vm.SavePdfWithResultAsync() : Task.FromResult(false);
        SavePdfFlattenButton.AsyncAction = () => DataContext is AcrfDocumentViewModel vm
            ? vm.SavePdfFlattenWithResultAsync() : Task.FromResult(false);
    }

    public bool TrySaveDockLayout(out string? error)
    {
        var settings = ApplicationSettingsStore.Load() with
        {
            PanelDock = PanelDock.CaptureLayoutState(),
            PdfDock = PdfDock.CaptureLayoutState()
        };
        return ApplicationSettingsStore.TrySave(settings, out error);
    }

    private void OnExtractCrfButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_crfExtractionRunning || DataContext is not AcrfDocumentViewModel viewModel)
            return;

        CrfExtractionErrorText.IsVisible = false;
        if (string.IsNullOrWhiteSpace(viewModel.PdfPath))
        {
            CrfExtractionErrorText.Text = "请先导入 aCRF PDF。";
            CrfExtractionErrorText.IsVisible = true;
        }

        CrfExtractionDialog.PlacementTarget = ExtractCrfButton;
        CrfExtractionDialog.IsOpen = true;
    }

    private async void OnCrfExtractionDialogButtonClicked(object? sender, AtomDialogButtonClickedEventArgs e)
    {
        if (sender is not AtomDialog dialog)
            return;

        if (e.SourceButton.Role != AtomDialogButtonRole.AcceptRole)
        {
            dialog.IsOpen = false;
            return;
        }

        if (DataContext is not AcrfDocumentViewModel viewModel)
        {
            dialog.IsOpen = false;
            return;
        }

        if (string.IsNullOrWhiteSpace(viewModel.PdfPath))
        {
            CrfExtractionErrorText.Text = "请先导入 aCRF PDF。";
            CrfExtractionErrorText.IsVisible = true;
            return;
        }

        if (CrfExtractionTypeComboBox.SelectedIndex is < 0 or >= 4)
        {
            CrfExtractionErrorText.Text = "请选择数据库类型。";
            CrfExtractionErrorText.IsVisible = true;
            return;
        }

        var databaseType = (CrfDatabaseType)CrfExtractionTypeComboBox.SelectedIndex;
        dialog.IsOpen = false;
        _crfExtractionRunning = true;
        ExtractCrfButton.IsDisabled = true;
        try
        {
            await viewModel.ExtractCrfWithResultAsync(databaseType);
        }
        finally
        {
            _crfExtractionRunning = false;
            ExtractCrfButton.IsDisabled = false;
        }
    }

    private void OnDomainAnnotationSettingsOpened(object? sender, EventArgs e)
    {
        SettingsPage.OnPopoverOpened();
    }

    private void OnDomainAnnotationSettingsClosed(object? sender, EventArgs e)
    {
        SettingsPage.CommitPendingEdits();
    }

    private void OnGlobalMenuItemInvoked(object? sender, GooeyMenuItemInvokedEventArgs e)
    {
        switch (e.Item.Id)
        {
            case "adjust-x":
                OpenCoordinateDialog(GlobalCommandMenu, CoordinateOperation.AdjustX);
                break;
            case "adjust-y":
                OpenCoordinateDialog(GlobalCommandMenu, CoordinateOperation.AdjustY);
                break;
        }
    }

    private void OpenCoordinateDialog(Control anchor, CoordinateOperation operation)
    {
        if (DataContext is not AcrfDocumentViewModel viewModel)
            return;

        var pageCount = GetCoordinatePageCount(viewModel);
        CoordinateStartPageInput.Maximum = pageCount;
        CoordinateEndPageInput.Maximum = pageCount;
        CoordinateStartPageInput.Value = 1;
        CoordinateEndPageInput.Value = pageCount;
        CoordinateEndPageInput.ResetValue = pageCount;
        _pendingCoordinateOperation = operation;
        CoordinateDialog.Title = GetCoordinateOperationTitle(operation);
        CoordinateOffsetInput.Value = 0;
        CoordinateErrorText.IsVisible = false;
        CoordinateDialog.PlacementTarget = anchor;
        CoordinateDialog.IsOpen = true;
    }

    private void OnCoordinateDialogButtonClicked(object? sender, AtomDialogButtonClickedEventArgs e)
    {
        if (sender is not AtomDialog dialog)
            return;

        if (e.SourceButton.Role != AtomDialogButtonRole.AcceptRole)
        {
            dialog.IsOpen = false;
            return;
        }

        CoordinateStartPageInput.CommitPendingEdit();
        CoordinateEndPageInput.CommitPendingEdit();
        CoordinateOffsetInput.CommitPendingEdit();

        if (!double.IsFinite(CoordinateOffsetInput.Value))
        {
            CoordinateErrorText.Text = "请输入偏移量。";
            CoordinateErrorText.IsVisible = true;
            return;
        }

        int offset;
        try
        {
            offset = checked((int)Math.Round(CoordinateOffsetInput.Value, MidpointRounding.AwayFromZero));
        }
        catch (OverflowException)
        {
            CoordinateErrorText.Text = "偏移量超出整数范围。";
            CoordinateErrorText.IsVisible = true;
            return;
        }

        if (DataContext is not AcrfDocumentViewModel viewModel)
            return;

        var startPageValue = CoordinateStartPageInput.Value;
        var endPageValue = CoordinateEndPageInput.Value;
        var pageCount = GetCoordinatePageCount(viewModel);
        if (!double.IsFinite(startPageValue) || !double.IsFinite(endPageValue) ||
            startPageValue != Math.Truncate(startPageValue) || endPageValue != Math.Truncate(endPageValue) ||
            startPageValue < 1 || endPageValue > pageCount || startPageValue > endPageValue)
        {
            CoordinateErrorText.Text = $"请输入 1 至 {pageCount} 之间的整数页码，且起始页不能大于结束页。";
            CoordinateErrorText.IsVisible = true;
            return;
        }

        var startPage = (int)startPageValue;
        var endPage = (int)endPageValue;

        var updates = new List<(Annotation Annotation, int X, int Y)>();
        try
        {
            foreach (var annotation in viewModel.Annotations)
            {
                if (annotation.PageNum < startPage || annotation.PageNum > endPage)
                    continue;

                var x = annotation.X;
                var y = annotation.Y;
                switch (_pendingCoordinateOperation)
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
            CoordinateErrorText.Text = "坐标更新会超出整数范围，未修改任何观测。";
            CoordinateErrorText.IsVisible = true;
            return;
        }

        foreach (var update in updates)
        {
            update.Annotation.X = update.X;
            update.Annotation.Y = update.Y;
        }

        dialog.IsOpen = false;
    }

    private static int GetCoordinatePageCount(AcrfDocumentViewModel viewModel) =>
        viewModel.PdfPageCount > 0
            ? viewModel.PdfPageCount
            : Math.Max(1, viewModel.Annotations.Select(annotation => annotation.PageNum).DefaultIfEmpty(1).Max());

    private static string GetCoordinateOperationTitle(CoordinateOperation operation) => operation switch
    {
        CoordinateOperation.AdjustX => "批量调整 X",
        CoordinateOperation.AdjustY => "批量调整 Y",
        _ => "批量坐标调整"
    };
}
