using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace Mixtri_App.Controls;

/// <summary>
/// Thin drag handle used for the editor's resizable splits (preview/timeline, properties
/// pane width). Plain XAML (no canvas): it only needs a resize cursor, which UIElement
/// exposes solely through the protected <see cref="Microsoft.UI.Xaml.UIElement.ProtectedCursor"/>,
/// hence the subclass.
/// </summary>
public sealed partial class SplitterGrip : Grid
{
    private bool _resizesWidth;

    public SplitterGrip()
    {
        ApplyCursor();
    }

    /// <summary>True for a vertical grip that resizes a width (west/east cursor).</summary>
    public bool ResizesWidth
    {
        get => _resizesWidth;
        set
        {
            _resizesWidth = value;
            ApplyCursor();
        }
    }

    private void ApplyCursor()
        => ProtectedCursor = InputSystemCursor.Create(
            _resizesWidth ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth);
}
