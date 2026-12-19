using SharpMind.Arcade.Core;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class ArcadeControlsTests
{
    [Fact]
    public void Defaults_MapEachPadActionToItsSameNamedControllerButton()
    {
        PadBindings pad = ControlBindings.Default.Pad;

        Assert.Equal("A", pad.GetButton(GamepadAction.A));
        Assert.Equal("B", pad.GetButton(GamepadAction.B));
        Assert.Equal("X", pad.GetButton(GamepadAction.X));
        Assert.Equal("Y", pad.GetButton(GamepadAction.Y));
        Assert.Equal("Start", pad.GetButton(GamepadAction.Start));
        Assert.Equal("Back", pad.GetButton(GamepadAction.Back));
    }

    [Fact]
    public void Defaults_MapStandardControlsToKeyboardKeys()
    {
        KeyBindings keys = ControlBindings.Default.Keys;

        Assert.Equal("Space", keys.GetCode(GamepadAction.A));
        Assert.Equal("Enter", keys.GetCode(GamepadAction.B));
        Assert.Equal("KeyR", keys.GetCode(GamepadAction.X));
        Assert.Equal("KeyP", keys.GetCode(GamepadAction.Y));
        Assert.Equal("Enter", keys.GetCode(GamepadAction.Start));
        Assert.Equal("", keys.GetCode(GamepadAction.Back));
    }

    [Fact]
    public void BackAction_IsAppLevelAndSendsNoKey()
    {
        Assert.Equal(
            "",
            KeyScript.ForAction(GamepadAction.Back, down: true, ControlBindings.Default.Keys));
    }

    [Fact]
    public void RemappingPadButtons_ReassignsLogicalActionsButKeepsDirectionsFixed()
    {
        ControlBindings bindings = ControlBindings.Default;
        bindings.Pad.A = "B";
        bindings.Pad.B = "A";
        bindings.Pad.X = "LB";
        bindings.Pad.Start = "Back";
        bindings.Pad.Back = "Start";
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
    public void RemappingKeyboardKeys_ChangesTheScriptSentToTheGame()
    {
        var keys = new KeyBindings { A = "Enter", B = "Space" };
        keys.Normalize();

        Assert.Contains("code:\"Enter\"", KeyScript.ForAction(GamepadAction.A, down: true, keys));
        Assert.Contains("code:\"Space\"", KeyScript.ForAction(GamepadAction.B, down: true, keys));
    }

    [Fact]
    public void SaveAndLoad_RoundTripsBothTheKeyboardAndPadMappings()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Path, "controls.json");
        ControlBindings bindings = ControlBindings.Default;
        bindings.Keys.A = "Enter";
        bindings.Keys.B = "Space";
        bindings.Keys.X = "KeyP";
        bindings.Keys.Y = "KeyR";
        bindings.Keys.Start = "Escape";
        bindings.Pad.A = "B";
        bindings.Pad.B = "A";
        bindings.Pad.X = "Y";
        bindings.Pad.Y = "X";
        bindings.Pad.Start = "Back";
        bindings.Pad.Back = "Start";
        bindings.Save(path);

        ControlBindings loaded = ControlBindings.Load(path);

        Assert.Equal("Enter", loaded.Keys.GetCode(GamepadAction.A));
        Assert.Equal("Space", loaded.Keys.GetCode(GamepadAction.B));
        Assert.Equal("KeyP", loaded.Keys.GetCode(GamepadAction.X));
        Assert.Equal("KeyR", loaded.Keys.GetCode(GamepadAction.Y));
        Assert.Equal("Escape", loaded.Keys.GetCode(GamepadAction.Start));
        Assert.Equal("B", loaded.Pad.GetButton(GamepadAction.A));
        Assert.Equal("A", loaded.Pad.GetButton(GamepadAction.B));
        Assert.Equal("Y", loaded.Pad.GetButton(GamepadAction.X));
        Assert.Equal("X", loaded.Pad.GetButton(GamepadAction.Y));
        Assert.Equal("Back", loaded.Pad.GetButton(GamepadAction.Start));
        Assert.Equal("Start", loaded.Pad.GetButton(GamepadAction.Back));
    }

    [Fact]
    public void UnknownOrLegacyBindings_FallBackToTheDefaults()
    {
        using var temp = new TempDirectory();
        string legacy = Path.Combine(temp.Path, "legacy.json");
        File.WriteAllText(legacy, "{\"a\":\"Space\",\"b\":\"NotAButton\"}");

        ControlBindings fromLegacy = ControlBindings.Load(legacy);

        Assert.Equal("Space", fromLegacy.Keys.GetCode(GamepadAction.A));
        Assert.Equal("Enter", fromLegacy.Keys.GetCode(GamepadAction.B));
        Assert.Equal("A", fromLegacy.Pad.GetButton(GamepadAction.A));
        Assert.Equal("Back", fromLegacy.Pad.GetButton(GamepadAction.Back));

        string nested = Path.Combine(temp.Path, "nested.json");
        File.WriteAllText(nested,
            "{\"keys\":{\"a\":\"NotAKey\"},\"pad\":{\"a\":\"NotAButton\"}}");

        ControlBindings fromNested = ControlBindings.Load(nested);

        Assert.Equal("Space", fromNested.Keys.GetCode(GamepadAction.A));
        Assert.Equal("A", fromNested.Pad.GetButton(GamepadAction.A));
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
    public void KeyScript_LogicalActionsSendTheContractKeysByDefault()
    {
        KeyBindings keys = ControlBindings.Default.Keys;

        Assert.Contains("code:\"Space\"", KeyScript.ForAction(GamepadAction.A, down: true, keys));
        Assert.Contains("code:\"Enter\"", KeyScript.ForAction(GamepadAction.B, down: true, keys));
        Assert.Contains("code:\"KeyR\"", KeyScript.ForAction(GamepadAction.X, down: true, keys));
        Assert.Contains("code:\"KeyP\"", KeyScript.ForAction(GamepadAction.Y, down: true, keys));
        Assert.Contains("code:\"Enter\"", KeyScript.ForAction(GamepadAction.Start, down: true, keys));
        Assert.Equal("", KeyScript.ForAction(GamepadAction.Back, down: true, keys));
    }

    [Fact]
    public void KeyScript_ArrowActionsUseArrowKeys()
    {
        string down = KeyScript.ForAction(
            GamepadAction.Left, down: true, ControlBindings.Default.Keys);
        string up = KeyScript.ForAction(
            GamepadAction.Left, down: false, ControlBindings.Default.Keys);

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
