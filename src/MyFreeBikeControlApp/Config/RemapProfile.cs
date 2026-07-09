using MyFreeBikeControlApp.Input;

namespace MyFreeBikeControlApp.Config;

/// <summary>
/// A per-device remap profile (US-205, US-210). It stores a translation from a
/// <b>physical</b> control (what the poller actually reports) to an <b>on-screen</b>
/// control identity (what the layout shows and what OBC actions are bound to). An
/// empty profile is a fully transparent identity mapping, so a correctly-behaving
/// controller is unaffected by default (US-205).
///
/// Invariants maintained by the mutation methods:
/// <list type="bullet">
/// <item>A physical control drives at most one on-screen identity (US-205).</item>
/// <item>An on-screen identity is driven by at most one physical control.</item>
/// <item>An explicitly unbound on-screen control is never driven (US-209).</item>
/// </list>
/// </summary>
public sealed class RemapProfile
{
    public const string DefaultId = "default";

    /// <summary>Device identity this profile applies to (VID/PID for HID, or "default").</summary>
    public string DeviceId { get; set; } = DefaultId;

    /// <summary>Explicit physical → on-screen overrides. A value of <see cref="GamepadButton.None"/>
    /// means the physical control is captured but drives nothing.</summary>
    public Dictionary<GamepadButton, GamepadButton> Overrides { get; set; } = new();

    /// <summary>On-screen controls the user explicitly unbound (US-209).</summary>
    public HashSet<GamepadButton> UnboundOnscreen { get; set; } = new();

    /// <summary>True when this profile makes no changes (pure identity).</summary>
    public bool IsIdentity => Overrides.Count == 0 && UnboundOnscreen.Count == 0;

    // ------------------------------------------------------------- Mutations

    /// <summary>Binds a physical digital control to an on-screen digital identity (US-207).</summary>
    public void RemapDigital(GamepadButton physical, GamepadButton onscreen)
    {
        if (physical.IsAnalog() || onscreen.IsAnalog())
            throw new ArgumentException("Use RemapAnalog for sticks and triggers.");
        AssignSingle(physical, onscreen);
    }

    /// <summary>
    /// Binds a physical analog control (a whole stick or trigger) to an on-screen
    /// analog identity, expanding into per-direction zone overrides (US-208). Both
    /// sides must be the same shape (stick↔stick or trigger↔trigger); the XInput
    /// input source cannot cross-decode a stick as a trigger.
    /// </summary>
    public void RemapAnalog(PhysicalControl physical, PhysicalControl onscreen)
    {
        if (!physical.IsAnalog() || !onscreen.IsAnalog())
            throw new ArgumentException("RemapAnalog requires two analog controls.");

        var from = Zones(physical);
        var to = Zones(onscreen);
        if (from.Count != to.Count)
            throw new ArgumentException(
                "Cross-shape analog remap (stick↔trigger) is not supported by the XInput input source.");

        for (int i = 0; i < from.Count; i++)
            AssignSingle(from[i], to[i]);
    }

    /// <summary>Explicitly unbinds an on-screen control so nothing drives it (US-209).</summary>
    public void UnbindOnscreen(GamepadButton onscreen)
    {
        // Remove any physical currently driving it.
        foreach (var physical in Overrides.Where(kv => kv.Value == onscreen).Select(kv => kv.Key).ToList())
            Overrides[physical] = GamepadButton.None;

        UnboundOnscreen.Add(onscreen);
    }

    /// <summary>Clears the whole profile back to the default identity mapping (US-211).</summary>
    public void Reset()
    {
        Overrides.Clear();
        UnboundOnscreen.Clear();
    }

    private void AssignSingle(GamepadButton physical, GamepadButton onscreen)
    {
        // Clear any other physical that was driving this on-screen identity, so we
        // never double-drive it (one-to-one invariant).
        foreach (var other in Overrides.Where(kv => kv.Value == onscreen && kv.Key != physical)
                                       .Select(kv => kv.Key).ToList())
            Overrides[other] = GamepadButton.None;

        Overrides[physical] = onscreen;   // overwrites any previous target for this physical
        UnboundOnscreen.Remove(onscreen); // it now has a driver
    }

    // ------------------------------------------------------------- Resolution

    /// <summary>
    /// Builds the physical → on-screen translation array (indexed by
    /// <c>(int)physicalButton</c>). <see cref="GamepadButton.None"/> entries mean the
    /// physical control produces no on-screen control and is ignored downstream.
    /// </summary>
    public GamepadButton[] BuildTranslation()
    {
        int count = Enum.GetValues<GamepadButton>().Length;
        var trans = new GamepadButton[count];

        // Which on-screen identities are explicitly claimed by an override?
        var explicitTargets = new HashSet<GamepadButton>(
            Overrides.Values.Where(v => v != GamepadButton.None));

        for (int i = 0; i < count; i++)
        {
            var physical = (GamepadButton)i;
            GamepadButton onscreen;

            if (Overrides.TryGetValue(physical, out var target))
            {
                onscreen = target; // explicit (may be None)
            }
            else if (explicitTargets.Contains(physical))
            {
                // Identity target 'physical' is claimed by someone else → don't double-drive.
                onscreen = GamepadButton.None;
            }
            else
            {
                onscreen = physical; // transparent identity
            }

            if (onscreen != GamepadButton.None && UnboundOnscreen.Contains(onscreen))
                onscreen = GamepadButton.None; // explicitly unbound: never driven

            trans[i] = onscreen;
        }

        return trans;
    }

    /// <summary>True if some physical control currently drives the given on-screen control.</summary>
    public bool IsOnscreenDriven(GamepadButton onscreen)
    {
        if (UnboundOnscreen.Contains(onscreen)) return false;
        var trans = BuildTranslation();
        return trans.Contains(onscreen);
    }

    /// <summary>The zone buttons that make up a physical analog control, in a stable order.</summary>
    public static IReadOnlyList<GamepadButton> Zones(PhysicalControl control) => control switch
    {
        PhysicalControl.LeftStick => new[]
        {
            GamepadButton.LeftStickUp, GamepadButton.LeftStickDown,
            GamepadButton.LeftStickLeft, GamepadButton.LeftStickRight,
        },
        PhysicalControl.RightStick => new[]
        {
            GamepadButton.RightStickUp, GamepadButton.RightStickDown,
            GamepadButton.RightStickLeft, GamepadButton.RightStickRight,
        },
        PhysicalControl.LeftTrigger => new[] { GamepadButton.LeftTrigger },
        PhysicalControl.RightTrigger => new[] { GamepadButton.RightTrigger },
        _ => Array.Empty<GamepadButton>(),
    };
}
