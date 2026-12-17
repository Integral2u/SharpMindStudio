using SharpMind.Arcade.Core;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class ArcadeControlsTests
{
    [Fact]
    public void Defaults_MapEachActionToItsSameNamedControllerButton()
    {
        ControlBindings bindings = ControlBindings.Default;

        Assert.Equal("A", bindings.GetButton(GamepadAction.A));
        Assert.Equal("B", bindings.GetButton(GamepadAction.B));
        Assert.Equal("X", bindings.GetButton(GamepadAction.X));
        Assert.Equal("Y", bindings.GetButton(GamepadAction.Y));
        Assert.Equal("Start", bindings.GetButton(GamepadAction.Start));
        Assert.Equal("Back", bindings.GetButton(GamepadAction.Back));
    }

    [Fact]
    public void GameKeys_MatchTheSharedControlContract()
    {
        Assert.Equal("Space", GameKeys.CodeFor(GamepadAction.A));
        Assert.Equal("Enter", GameKeys.CodeFor(GamepadAction.B));
        Assert.Equal("KeyR", GameKeys.CodeFor(GamepadAction.X));
        Assert.Equal("KeyP", GameKeys.CodeFor(GamepadAction.Y));
        Assert.Equal("Enter", GameKeys.CodeFor(GamepadAction.Start));
        Assert.Equal("", GameKeys.CodeFor(GamepadAction.Back));
    }

    [Fact]
    public void BackAction_IsAppLevelAndSendsNoKey()
    {
        Assert.Equal("", KeyScript.ForAction(GamepadAction.Back, down: true));
    }

    [Fact]
    public void RemappingPadButtons_ReassignsLogicalActionsButKeepsDirectionsFixed()
    {
        var bindings = new ControlBindings
        {
            A = "B",
            B = "A",
            X = "LB",
            Start = "Back",
            Back = "Start",
        };
        bindings.Normalize();

        ControllerState pressedA = bindings.Map(
            RawControllerState.Empty with { A = true });
        Assert.False(pressedA.A);
        Assert.True(pressedA.B);

        ControllerState pressedBumper = bindings.Map(
            RawControllerState.Empty with { LeftShoulder = true });
        Assert.True(pressedBumper.X);

        ControllerState pressedStart = bindings.Map(
            RawControllerState.Empty with { Start = true });
        Assert.True(pressedStart.Back);
        Assert.False(pressedStart.Start);

        ControllerState pressedBack = bindings.Map(
            RawControllerState.Empty with { Back = true });
        Assert.True(pressedBack.Start);
        Assert.False(pressedBack.Back);

        ControllerState directions = bindings.Map(
            RawControllerState.Empty with { Up = true, Right = true, X = true });
        Assert.True(directions.Up);
        Assert.True(directions.Right);
        Assert.False(directions.X);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsThePadMapping()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Path, "controls.json");
        var bindings = new ControlBindings
        {
            A = "B",
            B = "A",
            X = "Y",
            Y = "X",
            Start = "Back",
            Back = "Start",
        };
        bindings.Save(path);

        ControlBindings loaded = ControlBindings.Load(path);

        Assert.Equal("B", loaded.GetButton(GamepadAction.A));
        Assert.Equal("A", loaded.GetButton(GamepadAction.B));
        Assert.Equal("Y", loaded.GetButton(GamepadAction.X));
        Assert.Equal("X", loaded.GetButton(GamepadAction.Y));
        Assert.Equal("Back", loaded.GetButton(GamepadAction.Start));
        Assert.Equal("Start", loaded.GetButton(GamepadAction.Back));
    }

    [Fact]
    public void UnknownOrLegacyKeyBinding_FallsBackToTheDefaultPadMapping()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Path, "controls.json");
        File.WriteAllText(path, "{\"a\":\"Space\",\"b\":\"NotAButton\"}");

        ControlBindings loaded = ControlBindings.Load(path);

        Assert.Equal("A", loaded.GetButton(GamepadAction.A));
        Assert.Equal("B", loaded.GetButton(GamepadAction.B));
        Assert.Equal("Back", loaded.GetButton(GamepadAction.Back));
    }

    [Fact]
    public void KeyScript_SpaceSendsCodeSpace()
    {
        string script = KeyScript.For(KeyOptions.Resolve("Space"), down: true);

        Assert.Contains("keydown", script);
        Assert.Contains("code:\"Space\"", script);
        Assert.Contains("window.dispatchEvent", script);
    }

    [Fact]
    public void KeyScript_LogicalActionsSendTheContractKeys()
    {
        Assert.Contains("code:\"Space\"", KeyScript.ForAction(GamepadAction.A, down: true));
        Assert.Contains("code:\"Enter\"", KeyScript.ForAction(GamepadAction.B, down: true));
        Assert.Contains("code:\"KeyR\"", KeyScript.ForAction(GamepadAction.X, down: true));
        Assert.Contains("code:\"KeyP\"", KeyScript.ForAction(GamepadAction.Y, down: true));
        Assert.Contains("code:\"Enter\"", KeyScript.ForAction(GamepadAction.Start, down: true));
        Assert.Equal("", KeyScript.ForAction(GamepadAction.Back, down: true));
    }

    [Fact]
    public void KeyScript_ArrowActionsUseArrowKeys()
    {
        string down = KeyScript.ForAction(GamepadAction.Left, down: true);
        string up = KeyScript.ForAction(GamepadAction.Left, down: false);

        Assert.Contains("code:\"ArrowLeft\"", down);
        Assert.Contains("keydown", down);
        Assert.Contains("keyup", up);
    }

    [Fact]
    public void None_ProducesNoScript()
    {
        KeyOption option = KeyOptions.Resolve("");

        Assert.Equal("", KeyScript.For(option, down: true));
    }
}
