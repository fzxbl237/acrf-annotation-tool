using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AcrfAnnotationTool.Controls;
using AcrfAnnotationTool.Controls.Menus;
using AcrfAnnotationTool.Services;
using AcrfAnnotationTool.ViewModels.Documents;

namespace AcrfAnnotationTool.Views;

public partial class SettingsPageView : UserControl
{
    private bool _syncing;
    private int _selectedSectionIndex;

    public SettingsPageView()
    {
        InitializeComponent();
        NavHostPanel.SizeChanged += (_, _) => PositionNavPill(animate: false);
        DomainColorModeHost.SizeChanged += (_, _) => PositionDomainColorPill(animate: false);
        LanguageModeHost.SizeChanged += (_, _) => PositionLanguagePill(animate: false);
    }

    public void OnPopoverOpened()
    {
        SyncFromViewModel();
        SelectSection(_selectedSectionIndex, animate: false);
        Dispatcher.UIThread.Post(() =>
        {
            PositionNavPill(animate: false);
            PositionDomainColorPill(animate: false);
            PositionLanguagePill(animate: false);
        }, DispatcherPriority.Loaded);
    }

    public void CommitPendingEdits()
    {
        DomainAnnotationHorizontalOffsetInput.CommitPendingEdit();
        DomainAnnotationVerticalOffsetInput.CommitPendingEdit();
    }

    private void SyncFromViewModel()
    {
        if (DataContext is not AcrfDocumentViewModel viewModel)
            return;

        _syncing = true;
        try
        {
            DomainAnnotationHorizontalOffsetInput.Value = viewModel.DomainAnnotationHorizontalOffset;
            DomainAnnotationVerticalOffsetInput.Value = viewModel.DomainAnnotationVerticalOffset;
            PdfAnnotationEditingToggleSwitch.IsChecked = viewModel.IsPdfAnnotationEditingEnabled;
            SelectionAnimationsToggleSwitch.IsChecked = viewModel.AreSelectionAnimationsEnabled;
            UpdateDomainColorSegmentVisual(viewModel.DomainColorGroupingMode, animate: false);
            UpdateLanguageSegmentVisual(viewModel.Language, animate: false);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnNavItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var index))
            SelectSection(index, animate: true);
    }

    private void SelectSection(int index, bool animate)
    {
        _selectedSectionIndex = Math.Clamp(index, 0, 2);

        SetActiveClass(NavDomainButton, _selectedSectionIndex == 0);
        SetActiveClass(NavEditorButton, _selectedSectionIndex == 1);
        SetActiveClass(NavMotionButton, _selectedSectionIndex == 2);

        DomainSectionPanel.IsVisible = _selectedSectionIndex == 0;
        EditorSectionPanel.IsVisible = _selectedSectionIndex == 1;
        MotionSectionPanel.IsVisible = _selectedSectionIndex == 2;

        PositionNavPill(animate);

        if (_selectedSectionIndex == 0)
            Dispatcher.UIThread.Post(() => PositionDomainColorPill(animate: false), DispatcherPriority.Loaded);
        else if (_selectedSectionIndex == 1)
            Dispatcher.UIThread.Post(() => PositionLanguagePill(animate: false), DispatcherPriority.Loaded);
    }

    private void PositionNavPill(bool animate)
    {
        var active = _selectedSectionIndex switch
        {
            1 => NavEditorButton,
            2 => NavMotionButton,
            _ => NavDomainButton
        };
        MoveIndicatorTo(NavSelectionPill, active, NavHostPanel, animate);
    }

    private void PositionDomainColorPill(bool animate)
    {
        var active = DomainColorByFormNameButton.Classes.Contains("active")
            ? DomainColorByFormNameButton
            : DomainColorByPageButton;
        MoveIndicatorTo(DomainColorModePill, active, DomainColorModeHost, animate);
    }

    private void PositionLanguagePill(bool animate)
    {
        var active = LanguageZhButton.Classes.Contains("active")
            ? LanguageZhButton
            : LanguageEnButton;
        MoveIndicatorTo(LanguageModePill, active, LanguageModeHost, animate);
    }

    private static void MoveIndicatorTo(GlidingIndicator indicator, Control target, Visual host, bool animate)
    {
        if (target.Bounds.Width <= 0 || target.Bounds.Height <= 0)
            return;
        if (target.TranslatePoint(default, host) is not { } origin)
            return;
        indicator.MoveTo(new Rect(origin, target.Bounds.Size), animate);
    }

    private static void SetActiveClass(Control control, bool active)
    {
        if (active)
        {
            if (!control.Classes.Contains("active"))
                control.Classes.Add("active");
        }
        else
        {
            control.Classes.Remove("active");
        }
    }

    private void OnOffsetScrubValueChanged(object? sender, ScrubInputValueChangedEventArgs e)
    {
        if (_syncing || e.ChangeSource == ScrubInputChangeSource.Programmatic ||
            DataContext is not AcrfDocumentViewModel viewModel)
            return;

        ApplyCoreSettings(viewModel);
    }

    private void OnDomainColorModeButtonClick(object? sender, RoutedEventArgs e)
    {
        if (_syncing || DataContext is not AcrfDocumentViewModel viewModel)
            return;

        var mode = ReferenceEquals(sender, DomainColorByFormNameButton)
            ? DomainColorGroupingMode.ByFormName
            : DomainColorGroupingMode.ByPage;

        UpdateDomainColorSegmentVisual(mode, animate: true);
        viewModel.ApplyDomainColorGroupingMode(mode);
    }

    private void OnLanguageButtonClick(object? sender, RoutedEventArgs e)
    {
        if (_syncing || DataContext is not AcrfDocumentViewModel viewModel)
            return;

        var isChinese = ReferenceEquals(sender, LanguageZhButton);
        UpdateLanguageSegmentVisual(isChinese, animate: true);
        ApplyCoreSettings(viewModel, languageOverride: isChinese);
    }

    private void OnPdfAnnotationEditingChanged(object? sender, RoutedEventArgs e)
    {
        if (_syncing || DataContext is not AcrfDocumentViewModel viewModel)
            return;

        ApplyCoreSettings(viewModel);
    }

    private void OnSelectionAnimationsChanged(object? sender, RoutedEventArgs e)
    {
        if (_syncing || DataContext is not AcrfDocumentViewModel viewModel)
            return;

        viewModel.ApplySelectionAnimationsSetting(SelectionAnimationsToggleSwitch.IsChecked == true);
    }

    private void ApplyCoreSettings(AcrfDocumentViewModel viewModel, bool? languageOverride = null)
    {
        var horizontal = DomainAnnotationHorizontalOffsetInput.Value;
        var vertical = DomainAnnotationVerticalOffsetInput.Value;
        if (!double.IsFinite(horizontal) || !double.IsFinite(vertical))
            return;

        var language = languageOverride ?? LanguageZhButton.Classes.Contains("active");
        viewModel.ApplyDomainAnnotationSettings(
            horizontal,
            vertical,
            PdfAnnotationEditingToggleSwitch.IsChecked == true,
            language);
    }

    private void UpdateDomainColorSegmentVisual(DomainColorGroupingMode mode, bool animate)
    {
        SetActiveClass(DomainColorByPageButton, mode == DomainColorGroupingMode.ByPage);
        SetActiveClass(DomainColorByFormNameButton, mode == DomainColorGroupingMode.ByFormName);
        PositionDomainColorPill(animate);
    }

    private void UpdateLanguageSegmentVisual(bool isChinese, bool animate)
    {
        SetActiveClass(LanguageEnButton, !isChinese);
        SetActiveClass(LanguageZhButton, isChinese);
        PositionLanguagePill(animate);
    }
}
