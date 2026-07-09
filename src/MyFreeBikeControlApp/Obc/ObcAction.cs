namespace MyFreeBikeControlApp.Obc;

/// <summary>
/// The action a physical control is bound to. Standard values equal their
/// OpenBikeControl protocol button ID (see Resources/PROTOCOL.md). Two entries
/// are special:
/// <list type="bullet">
/// <item><see cref="None"/> — unbound; nothing is sent.</item>
/// <item><see cref="FrontShiftToggle"/> — a bridge-defined action in the
/// protocol's app-specific custom range (0x80-0x9F). It IS sent on the wire;
/// apps that don't implement it safely ignore it.</item>
/// <item><see cref="PauseResumeToggle"/> — a purely virtual convenience action
/// that is NEVER sent on the wire. The engine tracks its own last-sent state
/// and emits a real <see cref="Pause"/> (0x33) or <see cref="Resume"/> (0x34).
/// Its value is deliberately &gt; 0xFF so it can never be mistaken for a byte.</item>
/// </list>
/// </summary>
public enum ObcAction
{
    None = -1,

    // Gear shifting (0x01-0x0F)
    ShiftUp = 0x01,
    ShiftDown = 0x02,
    GearSet = 0x03,

    // Navigation (0x10-0x1F)
    Up = 0x10,
    Down = 0x11,
    Left = 0x12,
    Right = 0x13,
    SelectConfirm = 0x14,
    BackCancel = 0x15,
    Menu = 0x16,
    Home = 0x17,
    SteerLeft = 0x18,
    SteerRight = 0x19,

    // Social / emotes (0x20-0x2F)
    Emote = 0x20,
    PushToTalk = 0x21,

    // Training controls (0x30-0x3F)
    IncreaseDifficulty = 0x30,
    DecreaseDifficulty = 0x31,
    SkipInterval = 0x32,
    Pause = 0x33,
    Resume = 0x34,
    Lap = 0x35,
    PreviousInterval = 0x36,
    UTurn = 0x37,
    ChangeMode = 0x38,
    TakeBreak = 0x39,
    JoinRider = 0x3A,
    ChangeRoute = 0x3B,

    // View controls (0x40-0x4F)
    CameraView = 0x40,
    HudToggle = 0x44,
    MapToggle = 0x45,
    SpectateRider = 0x46,

    // Power-ups (0x50-0x5F)
    PowerUp1 = 0x50,
    PowerUp2 = 0x51,
    PowerUp3 = 0x52,

    // Bridge-defined custom action, sent on the wire (0x80-0x9F app-specific range)
    FrontShiftToggle = 0x80,

    // Virtual bridge action — never transmitted; translated to Pause/Resume by the engine
    PauseResumeToggle = 0x1000,
}

public static class ObcActions
{
    /// <summary>True if the action results in a real protocol byte on the wire.</summary>
    public static bool IsOnWire(this ObcAction a) => a is not (ObcAction.None or ObcAction.PauseResumeToggle);

    /// <summary>The protocol button ID byte for an on-wire action. Invalid for None/PauseResumeToggle.</summary>
    public static byte ProtocolByte(this ObcAction a)
    {
        if (!a.IsOnWire())
            throw new InvalidOperationException($"{a} is not transmitted on the wire.");
        return (byte)(int)a;
    }

    /// <summary>Clean, user-friendly label for the config dropdown (US-203).</summary>
    public static string DisplayName(this ObcAction a) => a switch
    {
        ObcAction.None => "(Unmapped)",
        ObcAction.ShiftUp => "Shift Up",
        ObcAction.ShiftDown => "Shift Down",
        ObcAction.GearSet => "Set Gear (analog)",
        ObcAction.Up => "Navigate Up",
        ObcAction.Down => "Navigate Down",
        ObcAction.Left => "Navigate Left",
        ObcAction.Right => "Navigate Right",
        ObcAction.SelectConfirm => "Select / Confirm",
        ObcAction.BackCancel => "Back / Cancel",
        ObcAction.Menu => "Open Menu",
        ObcAction.Home => "Home Screen",
        ObcAction.SteerLeft => "Steer Left",
        ObcAction.SteerRight => "Steer Right",
        ObcAction.Emote => "Emote",
        ObcAction.PushToTalk => "Push to Talk",
        ObcAction.IncreaseDifficulty => "Increase Difficulty",
        ObcAction.DecreaseDifficulty => "Decrease Difficulty",
        ObcAction.SkipInterval => "Skip Interval",
        ObcAction.Pause => "Pause Workout",
        ObcAction.Resume => "Resume Workout",
        ObcAction.Lap => "Mark Lap",
        ObcAction.PreviousInterval => "Previous Interval",
        ObcAction.UTurn => "U-Turn",
        ObcAction.ChangeMode => "Change Mode (ERG/…)",
        ObcAction.TakeBreak => "Take a Break",
        ObcAction.JoinRider => "Join Another Rider",
        ObcAction.ChangeRoute => "Change Route",
        ObcAction.CameraView => "Camera View",
        ObcAction.HudToggle => "Toggle HUD",
        ObcAction.MapToggle => "Toggle Map",
        ObcAction.SpectateRider => "Spectate Rider",
        ObcAction.PowerUp1 => "Power-up 1",
        ObcAction.PowerUp2 => "Power-up 2",
        ObcAction.PowerUp3 => "Power-up 3",
        ObcAction.FrontShiftToggle => "Front Shift Toggle (custom)",
        ObcAction.PauseResumeToggle => "Pause / Resume Workout (toggle)",
        _ => a.ToString(),
    };

    /// <summary>The category label used to group the dropdown (US-203).</summary>
    public static string Category(this ObcAction a) => (int)a switch
    {
        >= 0x01 and <= 0x0F => "Gear Shifting",
        >= 0x10 and <= 0x1F => "Navigation",
        >= 0x20 and <= 0x2F => "Social",
        >= 0x30 and <= 0x3F => "Training",
        >= 0x40 and <= 0x4F => "View",
        >= 0x50 and <= 0x5F => "Power-ups",
        >= 0x80 and <= 0x9F => "Custom",
        0x1000 => "Training",
        _ => "Other",
    };

    /// <summary>Every action offered in the mapping dropdown, in a sensible display order.</summary>
    public static readonly IReadOnlyList<ObcAction> Selectable = new[]
    {
        ObcAction.None,
        ObcAction.ShiftUp, ObcAction.ShiftDown, ObcAction.GearSet,
        ObcAction.SteerLeft, ObcAction.SteerRight,
        ObcAction.Up, ObcAction.Down, ObcAction.Left, ObcAction.Right,
        ObcAction.SelectConfirm, ObcAction.BackCancel, ObcAction.Menu, ObcAction.Home,
        ObcAction.IncreaseDifficulty, ObcAction.DecreaseDifficulty, ObcAction.SkipInterval,
        ObcAction.Pause, ObcAction.Resume, ObcAction.PauseResumeToggle,
        ObcAction.Lap, ObcAction.PreviousInterval, ObcAction.UTurn, ObcAction.ChangeMode,
        ObcAction.TakeBreak, ObcAction.JoinRider, ObcAction.ChangeRoute,
        ObcAction.Emote, ObcAction.PushToTalk,
        ObcAction.CameraView, ObcAction.HudToggle, ObcAction.MapToggle, ObcAction.SpectateRider,
        ObcAction.PowerUp1, ObcAction.PowerUp2, ObcAction.PowerUp3,
        ObcAction.FrontShiftToggle,
    };
}
