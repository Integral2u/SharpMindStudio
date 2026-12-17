using System.Text.Json;

namespace SharpMind.Arcade.Core;

/// <summary>The physical controller actions the arcade app can send.</summary>
public enum GamepadAction
{
    Up,
    Down,
    Left,
    Right,
    A,
    B,
    X,
    Y,
    Start,
    Back,
}

/// <summary>A key the app can send into the WebView. Code is the browser code.</summary>
public sealed record KeyOption(string Code, string Key, string Label)
{
    public static KeyOption None { get; } = new("", "", "None");
}

public static class KeyOptions
{
    public static IReadOnlyList<KeyOption> All { get; } =
    [
        new("Space", " ", "Space"),
        new("Enter", "Enter", "Enter"),
        new("KeyP", "p", "P - pause"),
        new("KeyR", "r", "R - replay"),
        new("Escape", "Escape", "Esc"),
        KeyOption.None,
    ];

    public static KeyOption Resolve(string? code) =>
        All.FirstOrDefault(option =>
            string.Equals(option.Code, code, StringComparison.OrdinalIgnoreCase))
        ?? KeyOption.None;

    public static bool IsKnown(string? code) =>
        All.Any(option => string.Equals(option.Code, code, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A physical XInput button that can be assigned to a logical action.</summary>
public sealed record PadButtonOption(string Code, string Label);

public static class PadButtons
{
    public static IReadOnlyList<PadButtonOption> All { get; } =
    [
        new("A", "A"),
        new("B", "B"),
        new("X", "X"),
        new("Y", "Y"),
        new("Start", "Start / Menu"),
        new("Back", "Back / Select"),
        new("LB", "LB - left bumper"),
        new("RB", "RB - right bumper"),
    ];

    public static PadButtonOption? Find(string? code) =>
        All.FirstOrDefault(option =>
            string.Equals(option.Code, code, StringComparison.OrdinalIgnoreCase));

    public static PadButtonOption Resolve(string? code, string fallback) =>
        Find(code) ?? Find(fallback) ?? All[0];

    public static string Canonical(string? code) => Find(code)?.Code ?? "";

    public static bool IsKnown(string? code) => Find(code) is not null;
}

/// <summary>
/// Standard controller-button to keyboard-key mapping used by the CONTROLS
/// window. Directions are sent as arrow keys separately.
/// </summary>
public sealed class KeyBindings
{
    public string A { get; set; } = "Space";
    public string B { get; set; } = "Enter";
    public string X { get; set; } = "KeyR";
    public string Y { get; set; } = "KeyP";
    public string Start { get; set; } = "Enter";

    public KeyBindings Clone() => new()
    {
        A = A,
        B = B,
        X = X,
        Y = Y,
        Start = Start,
    };

    public string GetCode(GamepadAction action) => action switch
    {
        GamepadAction.A => A,
        GamepadAction.B => B,
        GamepadAction.X => X,
        GamepadAction.Y => Y,
        GamepadAction.Start => Start,
        _ => "",
    };

    public void SetCode(GamepadAction action, string? code)
    {
        string value = code ?? "";
        switch (action)
        {
            case GamepadAction.A: A = value; break;
            case GamepadAction.B: B = value; break;
            case GamepadAction.X: X = value; break;
            case GamepadAction.Y: Y = value; break;
            case GamepadAction.Start: Start = value; break;
        }
    }

    public void Normalize()
    {
        A = Valid(A, "Space");
        B = Valid(B, "Enter");
        X = Valid(X, "KeyR");
        Y = Valid(Y, "KeyP");
        Start = Valid(Start, "Enter");

        static string Valid(string? value, string fallback) =>
            value is not null && KeyOptions.IsKnown(value)
                ? KeyOptions.Resolve(value).Code
                : fallback;
    }
}

/// <summary>
/// Per-action physical controller button mapping used by the PAD window.
/// D-pad and left stick always send the arrow keys; face, menu and bumper
/// buttons can be reassigned to A, B, X, Y, Start and Back.
/// </summary>
public sealed class PadBindings
{
    public string A { get; set; } = "A";
    public string B { get; set; } = "B";
    public string X { get; set; } = "X";
    public string Y { get; set; } = "Y";
    public string Start { get; set; } = "Start";
    public string Back { get; set; } = "Back";

    public PadBindings Clone() => new()
    {
        A = A,
        B = B,
        X = X,
        Y = Y,
        Start = Start,
        Back = Back,
    };

    public string GetButton(GamepadAction action) => action switch
    {
        GamepadAction.A => A,
        GamepadAction.B => B,
        GamepadAction.X => X,
        GamepadAction.Y => Y,
        GamepadAction.Start => Start,
        GamepadAction.Back => Back,
        _ => "",
    };

    public void SetButton(GamepadAction action, string? code)
    {
        string fallback = action switch
        {
            GamepadAction.A => "A",
            GamepadAction.B => "B",
            GamepadAction.X => "X",
            GamepadAction.Y => "Y",
            GamepadAction.Start => "Start",
            GamepadAction.Back => "Back",
            _ => "",
        };
        if (fallback.Length == 0) return;
        string value = PadButtons.Resolve(code, fallback).Code;
        switch (action)
        {
            case GamepadAction.A: A = value; break;
            case GamepadAction.B: B = value; break;
            case GamepadAction.X: X = value; break;
            case GamepadAction.Y: Y = value; break;
            case GamepadAction.Start: Start = value; break;
            case GamepadAction.Back: Back = value; break;
        }
    }

    public void Normalize()
    {
        A = Valid(A, "A");
        B = Valid(B, "B");
        X = Valid(X, "X");
        Y = Valid(Y, "Y");
        Start = Valid(Start, "Start");
        Back = Valid(Back, "Back");

        static string Valid(string? value, string fallback) =>
            PadButtons.IsKnown(value) ? PadButtons.Canonical(value) : fallback;
    }

    /// <summary>Maps raw XInput buttons to logical actions; directions stay fixed.</summary>
    public ControllerState Map(RawControllerState raw) => new(
        raw.Up,
        raw.Down,
        raw.Left,
        raw.Right,
        Pressed(raw, A),
        Pressed(raw, B),
        Pressed(raw, X),
        Pressed(raw, Y),
        Pressed(raw, Start),
        Pressed(raw, Back));

    private static bool Pressed(RawControllerState raw, string? button) =>
        PadButtons.Canonical(button) switch
        {
            "A" => raw.A,
            "B" => raw.B,
            "X" => raw.X,
            "Y" => raw.Y,
            "Start" => raw.Start,
            "Back" => raw.Back,
            "LB" => raw.LeftShoulder,
            "RB" => raw.RightShoulder,
            _ => false,
        };
}

/// <summary>Both persisted mapping sets: keyboard keys and physical pad buttons.</summary>
public sealed class ControlBindings
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public KeyBindings Keys { get; set; } = new();
    public PadBindings Pad { get; set; } = new();

    public static ControlBindings Default => new();

    public ControlBindings Clone() => new()
    {
        Keys = Keys.Clone(),
        Pad = Pad.Clone(),
    };

    public void Normalize()
    {
        if (Keys is null) Keys = new KeyBindings();
        if (Pad is null) Pad = new PadBindings();
        Keys.Normalize();
        Pad.Normalize();
    }

    public ControllerState Map(RawControllerState raw) => Pad.Map(raw);

    public static ControlBindings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                ControlBindings? loaded = JsonSerializer.Deserialize<ControlBindings>(
                    File.ReadAllText(path), Json);
                if (loaded is not null)
                {
                    loaded.Normalize();
                    return loaded;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException
            or UnauthorizedAccessException)
        {
            // A missing or corrupt settings file falls back to the defaults.
        }

        return Default;
    }

    public void Save(string path)
    {
        Normalize();
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }
}

/// <summary>Raw XInput state before the physical-button bindings are applied.</summary>
public readonly record struct RawControllerState(
    bool Up,
    bool Down,
    bool Left,
    bool Right,
    bool A,
    bool B,
    bool X,
    bool Y,
    bool Start,
    bool Back,
    bool LeftShoulder,
    bool RightShoulder)
{
    public static RawControllerState Empty { get; } =
        new(false, false, false, false, false, false, false, false, false, false, false, false);
}

/// <summary>One polled controller state, independent of XInput.</summary>
public readonly record struct ControllerState(
    bool Up,
    bool Down,
    bool Left,
    bool Right,
    bool A,
    bool B,
    bool X,
    bool Y,
    bool Start,
    bool Back)
{
    public static ControllerState Empty { get; } =
        new(false, false, false, false, false, false, false, false, false, false);

    public bool IsPressed(GamepadAction action) => action switch
    {
        GamepadAction.Up => Up,
        GamepadAction.Down => Down,
        GamepadAction.Left => Left,
        GamepadAction.Right => Right,
        GamepadAction.A => A,
        GamepadAction.B => B,
        GamepadAction.X => X,
        GamepadAction.Y => Y,
        GamepadAction.Start => Start,
        GamepadAction.Back => Back,
        _ => false,
    };
}

/// <summary>Builds the small script that dispatches a keyboard event into a game.</summary>
public static class KeyScript
{
    public static KeyOption Arrow(GamepadAction action) => action switch
    {
        GamepadAction.Up => new KeyOption("ArrowUp", "ArrowUp", "Up"),
        GamepadAction.Down => new KeyOption("ArrowDown", "ArrowDown", "Down"),
        GamepadAction.Left => new KeyOption("ArrowLeft", "ArrowLeft", "Left"),
        GamepadAction.Right => new KeyOption("ArrowRight", "ArrowRight", "Right"),
        _ => KeyOption.None,
    };

    public static string For(KeyOption option, bool down)
    {
        if (string.IsNullOrEmpty(option.Code)) return "";
        string type = down ? "keydown" : "keyup";
        string key = JsonSerializer.Serialize(option.Key);
        string code = JsonSerializer.Serialize(option.Code);
        return $"(function(){{var e=new KeyboardEvent({JsonSerializer.Serialize(type)},"
            + $"{{key:{key},code:{code},bubbles:true,cancelable:true}});"
            + "window.dispatchEvent(e);})();";
    }

    public static string ForAction(GamepadAction action, bool down, KeyBindings keys)
    {
        if (action is GamepadAction.Up or GamepadAction.Down or GamepadAction.Left
            or GamepadAction.Right)
        {
            return For(Arrow(action), down);
        }

        return For(KeyOptions.Resolve(keys.GetCode(action)), down);
    }
}
