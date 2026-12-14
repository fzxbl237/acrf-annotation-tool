using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace AcrfAnnotationTool.Controls;

/// <summary>
/// Lazily creates the keyboard focus ring <see cref="Border"/> for <see cref="GooeyMenu"/> only when
/// <c>:focus-visible</c> is active.
/// </summary>
internal sealed class GooeyLazyFocusRing
{
    public const string PartName = "PART_FocusRing";
    private const string FocusVisiblePseudoClass = ":focus-visible";

    private readonly GooeyMenu _owner;
    private readonly Thickness _margin;
    private readonly CornerRadius _cornerRadius;
    private Panel? _host;
    private bool _below;
    private Border? _ring;

    public GooeyLazyFocusRing(GooeyMenu owner, Thickness margin, CornerRadius cornerRadius)
    {
        _owner = owner;
        _margin = margin;
        _cornerRadius = cornerRadius;
    }

    public Border? Ring => _ring;

    public bool IsAllowed { get; set; } = true;

    public void Attach(Panel? host, bool below = false)
    {
        DetachRing();
        _host = host;
        _below = below;
        Update();
    }

    private void DetachRing()
    {
        if (_ring is null)
        {
            return;
        }
        _host?.Children.Remove(_ring);
        _ring = null;
    }

    public void Update()
    {
        var visible = IsAllowed && _owner.Classes.Contains(FocusVisiblePseudoClass);
        if (_ring is null)
        {
            if (!visible || _host is null)
            {
                return;
            }
            _ring = Create();
            if (_below)
            {
                _host.Children.Insert(0, _ring);
            }
            else
            {
                _host.Children.Add(_ring);
            }
        }
        _ring.IsVisible = visible;
    }

    private Border Create()
    {
        var ring = new Border
        {
            Name = PartName,
            IsHitTestVisible = false,
            Margin = _margin,
            CornerRadius = _cornerRadius,
            BorderThickness = new Thickness(2)
        };
        ring.Bind(Border.BorderBrushProperty, _owner.GetObservable(GooeyMenu.FocusRingBrushProperty), BindingPriority.Template);
        return ring;
    }
}
