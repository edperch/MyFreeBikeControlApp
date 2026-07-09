using MyFreeBikeControlApp.Config;
using MyFreeBikeControlApp.Input;
using Xunit;

namespace MyFreeBikeControlApp.Tests;

public class HidDeviceLayoutTests
{
    [Fact]
    public void Default_MapsLeftStickButKeepsRightStickUnmapped()
    {
        var layout = HidDeviceLayout.CreateDefault("hid-1234abcd");

        // Left stick on axes 0/1 (near-universal), Y inverted so up is positive.
        Assert.Equal(0, layout.LeftXAxis);
        Assert.Equal(1, layout.LeftYAxis);
        Assert.True(layout.InvertLeftY);

        // Right stick deliberately unmapped until the user calibrates it (no phantom).
        Assert.Null(layout.RightXAxis);
        Assert.Null(layout.RightYAxis);

        // Standard button 0 => A.
        Assert.Equal(GamepadButton.A, layout.Buttons[0]);
    }

    [Fact]
    public void SetButton_IsOneToOne()
    {
        var layout = HidDeviceLayout.CreateDefault("dev");
        layout.SetButton(14, GamepadButton.A); // raw 14 now drives A

        // Raw 0 previously drove A; it must be cleared so A has a single driver.
        Assert.False(layout.Buttons.ContainsKey(0));
        Assert.Equal(GamepadButton.A, layout.Buttons[14]);
    }

    [Fact]
    public void SetStickAxis_AssignsAndInverts()
    {
        var layout = HidDeviceLayout.CreateDefault("dev");
        layout.SetStickAxis(PhysicalControl.RightStick, isX: true, rawAxis: 2, invert: false, center: 0.5);
        layout.SetStickAxis(PhysicalControl.RightStick, isX: false, rawAxis: 5, invert: true, center: 0.5);

        Assert.Equal(2, layout.RightXAxis);
        Assert.Equal(5, layout.RightYAxis);
        Assert.True(layout.InvertRightY);
        Assert.Equal(0.5, layout.CenterOf(2));
    }

    [Fact]
    public void Unbind_ClearsButtonAndStickAxis()
    {
        var layout = HidDeviceLayout.CreateDefault("dev");
        layout.Unbind(GamepadButton.A);
        Assert.DoesNotContain(GamepadButton.A, layout.Buttons.Values);

        layout.SetStickAxis(PhysicalControl.LeftStick, isX: true, rawAxis: 0, invert: false, center: 0.5);
        layout.Unbind(GamepadButton.LeftStickLeft); // a left-X zone
        Assert.Null(layout.LeftXAxis);
    }

    [Fact]
    public void DrivenOnscreen_ReflectsButtonsAxesAndHat()
    {
        var layout = HidDeviceLayout.CreateDefault("dev");
        var driven = layout.DrivenOnscreen();

        Assert.Contains(GamepadButton.A, driven);              // button
        Assert.Contains(GamepadButton.LeftStickLeft, driven);  // left axis mapped
        Assert.DoesNotContain(GamepadButton.RightStickLeft, driven); // right axis unmapped
        Assert.Contains(GamepadButton.DPadUp, driven);         // hat present
    }
}
