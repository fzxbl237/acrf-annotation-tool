using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AcrfAnnotationTool.Controls;

/// <summary>
/// Tracks whether the last input in a window was pointer or keyboard so programmatic focus restoration
/// only shows <c>:focus-visible</c> after keyboard interaction.
/// </summary>
internal static class SpecialFocusModality
{
    private static readonly ConditionalWeakTable<TopLevel, StrongBox<bool>> s_pointer = new();

    static SpecialFocusModality()
    {
        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>(static (root, _) => Set(root, pointer: true),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.KeyDownEvent.AddClassHandler<TopLevel>(static (root, _) => Set(root, pointer: false),
            RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    public static void Watch()
    {
    }

    public static bool? LastWasPointer(Visual? visual) =>
        WindowOf(visual is null ? null : TopLevel.GetTopLevel(visual)) is { } window && s_pointer.TryGetValue(window, out var slot)
            ? slot.Value
            : null;

    public static NavigationMethod For(Visual? visual, NavigationMethod keyboard = NavigationMethod.Tab) =>
        LastWasPointer(visual) == true ? NavigationMethod.Pointer : keyboard;

    private static void Set(TopLevel root, bool pointer)
    {
        if (WindowOf(root) is { } window)
        {
            s_pointer.GetValue(window, static _ => new StrongBox<bool>()).Value = pointer;
        }
    }

    private static TopLevel? WindowOf(TopLevel? root)
    {
        for (var depth = 0; depth < 8 && root is PopupRoot popupRoot; depth++)
        {
            TopLevel? owner = null;
            for (var element = popupRoot.Parent; element is not null && owner is null; element = element.Parent)
            {
                if (element is Visual visual && TopLevel.GetTopLevel(visual) is { } top && !ReferenceEquals(top, root))
                {
                    owner = top;
                }
            }
            if (owner is null)
            {
                break;
            }
            root = owner;
        }
        return root;
    }
}
