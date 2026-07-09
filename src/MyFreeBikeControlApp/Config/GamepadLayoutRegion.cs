using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using MyFreeBikeControlApp.Input;

namespace MyFreeBikeControlApp.Config;

/// <summary>What a hit-region represents, which drives how the overlay renders it.</summary>
public enum RegionKind
{
    Button,   // simple digital button (face, shoulder, menu, stick-click)
    DPad,     // a D-pad direction
    Trigger,  // an analog trigger
    Stick,    // an analog stick (renders a live crosshair, US-202)
}

/// <summary>
/// One clickable hit-region drawn over the gamepad artwork. Coordinates are
/// normalized [0,1] relative to the image, so the overlay stays crisp and
/// correctly placed at any DPI or window size (US-201).
/// </summary>
public sealed class LayoutRegion
{
    public string Id { get; set; } = "";
    public RegionKind Kind { get; set; } = RegionKind.Button;

    /// <summary>The on-screen bindable identity (for buttons/dpad/triggers). None for sticks.</summary>
    public GamepadButton Button { get; set; } = GamepadButton.None;

    /// <summary>The coarse physical control (used for stick/trigger remap, US-208).</summary>
    public PhysicalControl Physical { get; set; } = PhysicalControl.None;

    // Normalized bounding box over the artwork.
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }

    /// <summary>Overlay label, e.g. "A", "L1" (US-203). Falls back to the button's label.</summary>
    public string Label { get; set; } = "";

    [JsonIgnore]
    public string DisplayLabel => string.IsNullOrEmpty(Label)
        ? (Button != GamepadButton.None ? Button.Label() : Id)
        : Label;

    /// <summary>Center of the region in normalized coordinates (crosshair origin for sticks).</summary>
    [JsonIgnore]
    public (double X, double Y) Center => (X + (Width / 2), Y + (Height / 2));

    /// <summary>Normalized hit-test (point in [0,1] image space).</summary>
    public bool Contains(double nx, double ny)
        => nx >= X && nx <= X + Width && ny >= Y && ny <= Y + Height;
}

/// <summary>The full hit-region map plus artwork dimensions.</summary>
public sealed class GamepadLayout
{
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public List<LayoutRegion> Regions { get; set; } = new();

    /// <summary>The stick regions render a crosshair; convenience lookups for the UI.</summary>
    public LayoutRegion? LeftStickRegion =>
        Regions.FirstOrDefault(r => r.Physical == PhysicalControl.LeftStick);

    public LayoutRegion? RightStickRegion =>
        Regions.FirstOrDefault(r => r.Physical == PhysicalControl.RightStick);

    /// <summary>Region at a normalized point, if any (topmost/first match wins).</summary>
    public LayoutRegion? HitTest(double nx, double ny)
        => Regions.FirstOrDefault(r => r.Contains(nx, ny));
}

/// <summary>Loads the embedded <c>Assets/GamepadLayout.json</c> hit-region map.</summary>
public static class GamepadLayoutRegion
{
    private const string ResourceName = "MyFreeBikeControlApp.Assets.GamepadLayout.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Reads and parses the embedded layout. Throws if the resource is missing/invalid.</summary>
    public static GamepadLayout Load()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                $"Embedded layout resource '{ResourceName}' not found.");
        using var reader = new StreamReader(stream);
        string json = reader.ReadToEnd();
        return JsonSerializer.Deserialize<GamepadLayout>(json, JsonOptions)
            ?? throw new InvalidOperationException("Layout JSON deserialized to null.");
    }

    /// <summary>Parses layout JSON from a string (used by tests, which can't read the assembly resource).</summary>
    public static GamepadLayout Parse(string json)
        => JsonSerializer.Deserialize<GamepadLayout>(json, JsonOptions)
           ?? throw new InvalidOperationException("Layout JSON deserialized to null.");
}
