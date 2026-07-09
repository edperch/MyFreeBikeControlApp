using MyFreeBikeControlApp.Input;
using MyFreeBikeControlApp.Obc;

namespace MyFreeBikeControlApp.ViewModels;

/// <summary>
/// One row in the mapping panel: a bindable on-screen control and the OBC action
/// currently assigned to it (US-203). Selecting a new action (or the blank
/// "(Unmapped)" row) immediately persists via the supplied callback (US-204).
/// </summary>
public sealed class BindingRowViewModel : BindableBase
{
    private readonly Action<GamepadButton, ObcAction> _onActionChanged;
    private ActionOption _selectedOption;
    private bool _isUnbound;
    private bool _suppress;

    public GamepadButton Button { get; }
    public string Label { get; }
    public string Category { get; }
    public IReadOnlyList<ActionOption> Options => ActionOption.All;

    public BindingRowViewModel(GamepadButton button, ObcAction current,
        Action<GamepadButton, ObcAction> onActionChanged)
    {
        Button = button;
        Label = button.Label();
        Category = CategoryFor(button);
        _onActionChanged = onActionChanged;
        _selectedOption = ActionOption.For(current);
    }

    public ActionOption SelectedOption
    {
        get => _selectedOption;
        set
        {
            if (SetProperty(ref _selectedOption, value) && !_suppress)
                _onActionChanged(Button, value.Action);
        }
    }

    /// <summary>True when the on-screen control has no physical driver (US-209): shown grayed.</summary>
    public bool IsUnbound
    {
        get => _isUnbound;
        set => SetProperty(ref _isUnbound, value);
    }

    /// <summary>Updates the selection without firing the persist callback (e.g. on external refresh).</summary>
    public void SetSelectionSilently(ObcAction action)
    {
        _suppress = true;
        SelectedOption = ActionOption.For(action);
        _suppress = false;
    }

    private static string CategoryFor(GamepadButton b)
    {
        if (b is GamepadButton.A or GamepadButton.B or GamepadButton.X or GamepadButton.Y)
            return "Face Buttons";
        if (b is GamepadButton.LeftShoulder or GamepadButton.RightShoulder
              or GamepadButton.LeftTrigger or GamepadButton.RightTrigger)
            return "Shoulders & Triggers";
        if (b is GamepadButton.Back or GamepadButton.Start
              or GamepadButton.LeftStickButton or GamepadButton.RightStickButton)
            return "Menu & Stick Clicks";
        if (b.ToString().StartsWith("DPad")) return "D-Pad";
        if (b.ToString().StartsWith("LeftStick")) return "Left Stick";
        if (b.ToString().StartsWith("RightStick")) return "Right Stick";
        return "Other";
    }
}
