using System.IO;
using MyFreeBikeControlApp.Config;
using MyFreeBikeControlApp.Input;
using MyFreeBikeControlApp.Obc;
using Xunit;

namespace MyFreeBikeControlApp.Tests;

public class ObcActionTests
{
    [Theory]
    [InlineData(ObcAction.ShiftUp, 0x01)]
    [InlineData(ObcAction.ShiftDown, 0x02)]
    [InlineData(ObcAction.SteerLeft, 0x18)]
    [InlineData(ObcAction.SteerRight, 0x19)]
    [InlineData(ObcAction.IncreaseDifficulty, 0x30)]
    [InlineData(ObcAction.Pause, 0x33)]
    [InlineData(ObcAction.Resume, 0x34)]
    [InlineData(ObcAction.FrontShiftToggle, 0x80)]
    public void ProtocolByte_MatchesSpec(ObcAction action, int expected)
    {
        Assert.True(action.IsOnWire());
        Assert.Equal((byte)expected, action.ProtocolByte());
    }

    [Fact]
    public void VirtualAndNone_AreNotOnWire()
    {
        Assert.False(ObcAction.None.IsOnWire());
        Assert.False(ObcAction.PauseResumeToggle.IsOnWire());
        Assert.Throws<InvalidOperationException>(() => ObcAction.PauseResumeToggle.ProtocolByte());
    }

    [Fact]
    public void PauseResumeToggle_ValueCannotCollideWithAnyByte()
    {
        Assert.True((int)ObcAction.PauseResumeToggle > 0xFF);
    }
}

public class ConfigServiceTests
{
    private static string TempDir()
        => Path.Combine(Path.GetTempPath(), "obc-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void DefaultConfig_HasDocumentedActionMap()
    {
        var config = AppConfig.CreateDefault();
        Assert.Equal(ObcAction.ShiftUp, config.ActionMap[GamepadButton.RightShoulder]);
        Assert.Equal(ObcAction.ShiftDown, config.ActionMap[GamepadButton.LeftShoulder]);
        Assert.Equal(ObcAction.FrontShiftToggle, config.ActionMap[GamepadButton.Y]);
        Assert.Equal(ObcAction.PauseResumeToggle, config.ActionMap[GamepadButton.Start]);
        Assert.Equal(ObcAction.IncreaseDifficulty, config.ActionMap[GamepadButton.RightTrigger]);
    }

    [Fact]
    public void SaveThenLoad_RoundTripsActionMapAndProfiles()
    {
        var dir = TempDir();
        try
        {
            var svc = new ConfigService(dir);
            var config = AppConfig.CreateDefault();
            config.DeviceName = "My Bridge";
            config.TcpPort = 27000;
            var profile = config.GetOrCreateProfile("vidpid-1234");
            profile.RemapDigital(GamepadButton.A, GamepadButton.B);

            Assert.True(svc.TrySave(config, out _));

            var loaded = svc.Load();
            Assert.False(loaded.WasCorrupted);
            Assert.Equal("My Bridge", loaded.Config.DeviceName);
            Assert.Equal(27000, loaded.Config.TcpPort);
            Assert.Equal(ObcAction.ShiftUp, loaded.Config.ActionMap[GamepadButton.RightShoulder]);
            Assert.True(loaded.Config.RemapProfiles.ContainsKey("vidpid-1234"));
            Assert.Equal(GamepadButton.B,
                loaded.Config.RemapProfiles["vidpid-1234"].Overrides[GamepadButton.A]);
        }
        finally { TryDelete(dir); }
    }

    [Fact]
    public void CorruptedFile_FallsBackToDefaultsWithWarning()
    {
        var dir = TempDir();
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "config.json"), "{ this is not valid json ]");

            var svc = new ConfigService(dir);
            var result = svc.Load();

            Assert.True(result.WasCorrupted);
            Assert.NotNull(result.Warning);
            Assert.NotEmpty(result.Config.ActionMap); // defaults applied
        }
        finally { TryDelete(dir); }
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }
}

public class GamepadLayoutTests
{
    private const string SampleJson = """
    {
      "imageWidth": 1000, "imageHeight": 692,
      "regions": [
        { "id": "A", "kind": "Button", "button": "A", "physical": "A", "label": "A",
          "x": 0.10, "y": 0.10, "width": 0.10, "height": 0.10 },
        { "id": "LeftStick", "kind": "Stick", "button": "None", "physical": "LeftStick",
          "label": "L-Stick", "x": 0.50, "y": 0.50, "width": 0.10, "height": 0.10 }
      ]
    }
    """;

    [Fact]
    public void Parse_ReadsRegionsAndHitTests()
    {
        var layout = GamepadLayoutRegion.Parse(SampleJson);
        Assert.Equal(2, layout.Regions.Count);

        var hit = layout.HitTest(0.12, 0.12);
        Assert.NotNull(hit);
        Assert.Equal("A", hit!.Id);
        Assert.Equal(GamepadButton.A, hit.Button);

        Assert.NotNull(layout.LeftStickRegion);
        Assert.Equal(RegionKind.Stick, layout.LeftStickRegion!.Kind);
        Assert.Null(layout.HitTest(0.99, 0.99));
    }
}
