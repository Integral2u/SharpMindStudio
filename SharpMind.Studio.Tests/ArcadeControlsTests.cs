using SharpMind.Arcade.Core;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class ArcadeControlsTests
{
    [Fact]
    public void Defaults_MapButtonsToGameKeys()
    {
        ControlBindings bindings = ControlBindings.Default;

        Assert.Equal("Space", bindings.GetCode(GamepadAction.A));
        Assert.Equal("Enter", bindings.GetCode(GamepadAction.B));
        Assert.Equal("KeyR", bindings.GetCode(GamepadAction.X));
        Assert.Equal("KeyP", bindings.GetCode(GamepadAction.Y));
        Assert.Equal("Enter", bindings.GetCode(GamepadAction.Start));
    }

    [Fact]
    public void BackAction_IsAppLevelAndSendsNoKey()
    {
        Assert.Equal(
            "",
            KeyScript.ForAction(GamepadAction.Back, down: true, ControlBindings.Default));
    }

    [Fact]
    public void SaveAndLoad_RoundTripsTheMapping()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Path, "controls.json");
        var bindings = new ControlBindings
        {
            A = "Enter",
            B = "Space",
            X = "KeyP",
            Y = "KeyR",
            Start = "Escape",
        };
        bindings.Save(path);

        ControlBindings loaded = ControlBindings.Load(path);

        Assert.Equal("Enter", loaded.A);
        Assert.Equal("Space", loaded.B);
        Assert.Equal("KeyP", loaded.X);
        Assert.Equal("KeyR", loaded.Y);
        Assert.Equal("Escape", loaded.Start);
    }

    [Fact]
    public void UnknownBinding_FallsBackToTheDefault()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Path, "controls.json");
        File.WriteAllText(path, "{\"a\":\"NotAKey\"}");

        ControlBindings loaded = ControlBindings.Load(path);

        Assert.Equal("Space", loaded.A);
        Assert.Equal("Enter", loaded.B);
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
    public void KeyScript_ArrowActionsUseArrowKeys()
    {
        string down = KeyScript.ForAction(
            GamepadAction.Left, down: true, ControlBindings.Default);
        string up = KeyScript.ForAction(
            GamepadAction.Left, down: false, ControlBindings.Default);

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
