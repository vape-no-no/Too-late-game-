using System.Text;
using Stride.Input;

namespace TooLate;

/// <summary>
/// Player actions that can be bound to a key in Settings > Keybinds (stored in <see cref="GameOptions"/>).
/// Esc is not rebindable: it always pauses the game, goes back in the menus and cancels a key capture.
/// </summary>
public enum GameAction
{
    MoveForward,
    MoveBack,
    MoveLeft,
    MoveRight,
    Run,
    Jump,
    Crouch,
    PickUp,
    Restart,
    ModMenu, // Mod menu
}

/// <summary>Menu labels, default keys and readable key names for the <see cref="GameAction"/>s.</summary>
public static class Controls
{
    /// <summary>Every action in Keybinds menu order with its label and default key; indexed by the action's value.</summary>
    public static readonly (GameAction Action, string Label, Keys Default)[] Actions =
    {
        (GameAction.MoveForward, "Move forward", Keys.W),
        (GameAction.MoveBack, "Move back", Keys.S),
        (GameAction.MoveLeft, "Move left", Keys.A),
        (GameAction.MoveRight, "Move right", Keys.D),
        (GameAction.Run, "Run", Keys.LeftShift),
        (GameAction.Jump, "Jump", Keys.Space),
        (GameAction.Crouch, "Crouch", Keys.LeftCtrl),
        (GameAction.PickUp, "Pick up the battery", Keys.E),
        (GameAction.Restart, "New round (end screen)", Keys.R),
        (GameAction.ModMenu, "Mod menu (dev)", Keys.F1), // Mod menu
    };

    /// <summary>A new array with the default key of every action, indexed by the action's value.</summary>
    public static Keys[] DefaultKeys()
    {
        var keys = new Keys[Actions.Length];
        foreach (var (action, _, key) in Actions) keys[(int)action] = key;
        return keys;
    }

    /// <summary>Short, readable name of a key for menus and hints ("Left Shift", "Space", "1", "[").</summary>
    public static string KeyName(Keys key) => key switch
    {
        Keys.LeftShift => "Left Shift",
        Keys.RightShift => "Right Shift",
        Keys.LeftCtrl => "Left Ctrl",
        Keys.RightCtrl => "Right Ctrl",
        Keys.LeftAlt => "Left Alt",
        Keys.RightAlt => "Right Alt",
        Keys.LeftWin => "Left Win",
        Keys.RightWin => "Right Win",
        Keys.Enter => "Enter",
        Keys.Back => "Backspace",
        Keys.CapsLock => "Caps Lock",
        Keys.PageUp => "Page Up",
        Keys.PageDown => "Page Down",
        Keys.Up => "Up Arrow",
        Keys.Down => "Down Arrow",
        Keys.Left => "Left Arrow",
        Keys.Right => "Right Arrow",
        Keys.OemTilde => "`",
        Keys.OemMinus => "-",
        Keys.OemPlus => "=",
        Keys.OemOpenBrackets => "[",
        Keys.OemCloseBrackets => "]",
        Keys.OemPipe => "\\",
        Keys.OemBackslash => "\\",
        Keys.OemSemicolon => ";",
        Keys.OemQuotes => "'",
        Keys.OemComma => ",",
        Keys.OemPeriod => ".",
        Keys.OemQuestion => "/",
        _ => FromEnumName(key.ToString()),
    };

    /// <summary>
    /// The intro line of a round with the current keys, e.g. "WASD to walk around   Left Shift to run   Left Ctrl to
    /// crouch   E to pick up the battery".
    /// </summary>
    public static string HintLine(GameOptions options)
    {
        var forward = KeyName(options.Key(GameAction.MoveForward));
        var left = KeyName(options.Key(GameAction.MoveLeft));
        var back = KeyName(options.Key(GameAction.MoveBack));
        var right = KeyName(options.Key(GameAction.MoveRight));
        var move = forward.Length == 1 && left.Length == 1 && back.Length == 1 && right.Length == 1
            ? forward + left + back + right
            : $"{forward}/{left}/{back}/{right}";
        var crouch = options.ToggleCrouch ? "toggle crouching" : "crouch";
        return $"{move} to walk around   {KeyName(options.Key(GameAction.Run))} to run   " +
               $"{KeyName(options.Key(GameAction.Crouch))} to {crouch}   {KeyName(options.Key(GameAction.PickUp))} to pick up the battery";
    }

    /// <summary>"D1" → "1", "NumPad5" → "Num 5", "PrintScreen" → "Print Screen".</summary>
    private static string FromEnumName(string name)
    {
        if (name.Length == 2 && name[0] == 'D' && char.IsDigit(name[1])) return name.Substring(1);
        if (name.StartsWith("NumPad")) return "Num " + name.Substring(6);
        var text = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1])) text.Append(' ');
            text.Append(name[i]);
        }
        return text.ToString();
    }
}
