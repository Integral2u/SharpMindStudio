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

/// <summary>
/// Per-button keyboard mapping for a controller. D-pad and left stick always
/// send the arrow keys; face/menu buttons map to the keys the games listen for.
/// </summary>
public sealed class ControlBindings
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public string A { get; set; } = "Space";
    public string B { get; set; } = "Enter";
    public string X { get; set; } = "KeyR";
    public string Y { get; set; } = "KeyP";
    public string Start { get; set; } = "Enter";
    public string Back { get; set; } = "KeyP";

    public static ControlBindings Default => new();

    public string GetCode(GamepadAction action) => action switch
    {
        GamepadAction.A => A,
        GamepadAction.B => B,
        GamepadAction.X => X,
        GamepadAction.Y => Y,
        GamepadAction.Start => Start,
        GamepadAction.Back => Back,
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
            case GamepadAction.Back: Back = value; break;
        }
    }

    public ControlBindings Clone() => new()
    {
        A = A,
        B = B,
        X = X,
        Y = Y,
        Start = Start,
        Back = Back,
    };

    public void Normalize()
    {
        A = Valid(A, "Space");
        B = Valid(B, "Enter");
        X = Valid(X, "KeyR");
        Y = Valid(Y, "KeyP");
        Start = Valid(Start, "Enter");
        Back = Valid(Back, "KeyP");

        static string Valid(string? value, string fallback) =>
            value is not null && KeyOptions.IsKnown(value) ? value : fallback;
    }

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

    public static string ForAction(GamepadAction action, bool down, ControlBindings bindings)
    {
        if (action is GamepadAction.Up or GamepadAction.Down or GamepadAction.Left
            or GamepadAction.Right)
        {
            return For(Arrow(action), down);
        }

        return For(KeyOptions.Resolve(bindings.GetCode(action)), down);
    }
}
