using Avalonia.Controls;
using Avalonia.Input;

namespace Kite.App.Controls;

/// <summary>
/// A ComboBox the mouse wheel never changes while closed: the wheel scrolls the page instead.
/// Every settings change saves at once, so a stray wheel would otherwise silently remap.
/// </summary>
public sealed class WheelSafeComboBox : ComboBox
{
    protected override Type StyleKeyOverride => typeof(ComboBox);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (IsDropDownOpen) base.OnPointerWheelChanged(e); // closed: left unhandled, so it bubbles to the ScrollViewer
    }
}
