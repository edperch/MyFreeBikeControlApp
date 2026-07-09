using MyFreeBikeControlApp.Input;
using MyFreeBikeControlApp.Obc;

namespace MyFreeBikeControlApp.Config;

/// <summary>
/// The complete persisted application configuration (US-204). Serialized to a
/// human-readable <c>config.json</c> via System.Text.Json. Holds network
/// settings, poller tuning, the OBC action bindings (keyed by on-screen control
/// identity), and one remap profile per connected controller (US-210).
/// </summary>
public sealed class AppConfig
{
    /// <summary>Human-readable device name advertised over mDNS.</summary>
    public string DeviceName { get; set; } = "OBC Gamepad Bridge";

    /// <summary>Stable unique id for the mDNS TXT record; generated once and persisted.</summary>
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N")[..12];

    /// <summary>TCP port the OBC server listens on (advertised in the SRV record).</summary>
    public int TcpPort { get; set; } = ObcTcpServer.DefaultPort;

    public int PollHz { get; set; } = 90;
    public short LeftStickDeadzone { get; set; } = 7849;
    public short RightStickDeadzone { get; set; } = 8689;
    public byte TriggerThreshold { get; set; } = 30;

    /// <summary>Start broadcasting automatically when the app launches.</summary>
    public bool AutoStart { get; set; } = false;

    /// <summary>Input source selection: "Auto", "XInputOnly", or "HidOnly".</summary>
    public string InputSourcePreference { get; set; } = "Auto";

    /// <summary>Preferred HID device id ("hid-vvvvpppp") when several are connected; empty = first available.</summary>
    public string HidPreferredDeviceId { get; set; } = "";

    /// <summary>OBC action bound to each on-screen control identity (US-203).</summary>
    public Dictionary<GamepadButton, ObcAction> ActionMap { get; set; } = new();

    /// <summary>Remap profiles keyed by device identity (US-210). Used by the XInput source.</summary>
    public Dictionary<string, RemapProfile> RemapProfiles { get; set; } = new();

    /// <summary>Raw HID layouts keyed by device identity (US-210). Used by the generic-HID source.</summary>
    public Dictionary<string, HidDeviceLayout> HidLayouts { get; set; } = new();

    /// <summary>Translates config poller fields into <see cref="PollerOptions"/>.</summary>
    public PollerOptions ToPollerOptions() => new()
    {
        LeftStickDeadzone = LeftStickDeadzone,
        RightStickDeadzone = RightStickDeadzone,
        TriggerThreshold = TriggerThreshold,
        PollHz = PollHz,
    };

    /// <summary>Returns the remap profile for a device id, creating a default one if absent.</summary>
    public RemapProfile GetOrCreateProfile(string deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) deviceId = RemapProfile.DefaultId;
        if (!RemapProfiles.TryGetValue(deviceId, out var profile))
        {
            profile = new RemapProfile { DeviceId = deviceId };
            RemapProfiles[deviceId] = profile;
        }
        return profile;
    }

    /// <summary>Returns the raw HID layout for a device id, creating the best-effort default if absent.</summary>
    public HidDeviceLayout GetOrCreateHidLayout(string deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) deviceId = RemapProfile.DefaultId;
        if (!HidLayouts.TryGetValue(deviceId, out var layout))
        {
            layout = HidDeviceLayout.CreateDefault(deviceId);
            HidLayouts[deviceId] = layout;
        }
        return layout;
    }

    /// <summary>Replaces a device's HID layout with a fresh default (US-211 reset).</summary>
    public HidDeviceLayout ResetHidLayout(string deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) deviceId = RemapProfile.DefaultId;
        var layout = HidDeviceLayout.CreateDefault(deviceId);
        HidLayouts[deviceId] = layout;
        return layout;
    }

    /// <summary>Builds a fresh config with the documented default action map (README table).</summary>
    public static AppConfig CreateDefault()
    {
        var config = new AppConfig();
        config.ApplyDefaultActionMap();
        return config;
    }

    /// <summary>Populates <see cref="ActionMap"/> with the standard defaults from the README.</summary>
    public void ApplyDefaultActionMap()
    {
        ActionMap = new Dictionary<GamepadButton, ObcAction>
        {
            // Virtual shifting
            [GamepadButton.RightShoulder] = ObcAction.ShiftUp,     // R1 / RB
            [GamepadButton.LeftShoulder] = ObcAction.ShiftDown,    // L1 / LB
            [GamepadButton.Y] = ObcAction.FrontShiftToggle,        // custom 2x chainring toggle

            // Steering (analog left stick + D-pad)
            [GamepadButton.LeftStickLeft] = ObcAction.SteerLeft,
            [GamepadButton.LeftStickRight] = ObcAction.SteerRight,
            [GamepadButton.DPadLeft] = ObcAction.SteerLeft,
            [GamepadButton.DPadRight] = ObcAction.SteerRight,

            // Workout control
            [GamepadButton.RightTrigger] = ObcAction.IncreaseDifficulty, // R2 / RT
            [GamepadButton.LeftTrigger] = ObcAction.DecreaseDifficulty,  // L2 / LT
            [GamepadButton.Start] = ObcAction.PauseResumeToggle,         // virtual toggle

            // Navigation
            [GamepadButton.A] = ObcAction.SelectConfirm,
            [GamepadButton.B] = ObcAction.BackCancel,
        };
    }
}
