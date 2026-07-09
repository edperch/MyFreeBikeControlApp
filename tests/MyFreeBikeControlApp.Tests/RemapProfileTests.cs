using MyFreeBikeControlApp.Config;
using MyFreeBikeControlApp.Input;
using Xunit;

namespace MyFreeBikeControlApp.Tests;

public class RemapProfileTests
{
    private static int Idx(GamepadButton b) => (int)b;

    [Fact]
    public void EmptyProfile_IsTransparentIdentity()
    {
        var p = new RemapProfile();
        Assert.True(p.IsIdentity);

        var t = p.BuildTranslation();
        foreach (var b in GamepadButtons.All)
            Assert.Equal(b, t[Idx(b)]); // identity: every physical drives its own on-screen id
    }

    [Fact]
    public void RemapDigital_PhysicalDrivesTarget_AndDisplacedIdentityGoesNone()
    {
        var p = new RemapProfile();
        p.RemapDigital(GamepadButton.A, GamepadButton.B); // physical A now drives on-screen B

        var t = p.BuildTranslation();
        Assert.Equal(GamepadButton.B, t[Idx(GamepadButton.A)]);
        // Physical B's identity target (B) is now claimed by A → B drives nothing.
        Assert.Equal(GamepadButton.None, t[Idx(GamepadButton.B)]);
    }

    [Fact]
    public void RemapDigital_IsOneToOne_ClearsPreviousDriverOfTarget()
    {
        var p = new RemapProfile();
        p.RemapDigital(GamepadButton.A, GamepadButton.X);
        p.RemapDigital(GamepadButton.B, GamepadButton.X); // B takes X from A

        var t = p.BuildTranslation();
        Assert.Equal(GamepadButton.X, t[Idx(GamepadButton.B)]);
        Assert.Equal(GamepadButton.None, t[Idx(GamepadButton.A)]); // A no longer drives anything
    }

    [Fact]
    public void Unbind_RemovesDriverAndNeverHighlights()
    {
        var p = new RemapProfile();
        p.UnbindOnscreen(GamepadButton.Y);

        Assert.False(p.IsOnscreenDriven(GamepadButton.Y));
        var t = p.BuildTranslation();
        Assert.DoesNotContain(GamepadButton.Y, t);
    }

    [Fact]
    public void Unbind_DoesNotAffectOtherControls()
    {
        var p = new RemapProfile();
        p.UnbindOnscreen(GamepadButton.Y);
        Assert.True(p.IsOnscreenDriven(GamepadButton.A));
    }

    [Fact]
    public void Reset_RestoresIdentity()
    {
        var p = new RemapProfile();
        p.RemapDigital(GamepadButton.A, GamepadButton.B);
        p.UnbindOnscreen(GamepadButton.Y);
        p.Reset();

        Assert.True(p.IsIdentity);
        var t = p.BuildTranslation();
        Assert.Equal(GamepadButton.A, t[Idx(GamepadButton.A)]);
        Assert.Equal(GamepadButton.Y, t[Idx(GamepadButton.Y)]);
    }

    [Fact]
    public void RemapAnalog_Stick_ExpandsAllFourZones()
    {
        var p = new RemapProfile();
        p.RemapAnalog(PhysicalControl.LeftStick, PhysicalControl.RightStick);

        var t = p.BuildTranslation();
        Assert.Equal(GamepadButton.RightStickUp, t[Idx(GamepadButton.LeftStickUp)]);
        Assert.Equal(GamepadButton.RightStickDown, t[Idx(GamepadButton.LeftStickDown)]);
        Assert.Equal(GamepadButton.RightStickLeft, t[Idx(GamepadButton.LeftStickLeft)]);
        Assert.Equal(GamepadButton.RightStickRight, t[Idx(GamepadButton.LeftStickRight)]);
    }

    [Fact]
    public void RemapAnalog_CrossShapeStickToTrigger_Throws()
    {
        var p = new RemapProfile();
        Assert.Throws<ArgumentException>(() =>
            p.RemapAnalog(PhysicalControl.LeftStick, PhysicalControl.LeftTrigger));
    }

    [Fact]
    public void RemapDigital_RejectsAnalogControls()
    {
        var p = new RemapProfile();
        Assert.Throws<ArgumentException>(() =>
            p.RemapDigital(GamepadButton.LeftTrigger, GamepadButton.A));
    }
}
