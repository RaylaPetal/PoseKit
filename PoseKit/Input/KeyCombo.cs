using System;
using System.Collections.Generic;

namespace PoseKit.Input;

/// <summary>A key with any of the modifiers. Key is a Windows virtual key code, 0 for none.</summary>
public sealed record KeyCombo
{
    public int Key { get; init; }
    public bool Ctrl { get; init; }
    public bool Shift { get; init; }
    public bool Alt { get; init; }

    /// Held with its modifiers and no others, so F8 doesn't also answer to Ctrl+F8.
    public bool IsHeld(KeysDown keys) => Key != 0 && keys.IsDown(Key) && Ctrl == keys.Ctrl && Shift == keys.Shift && Alt == keys.Alt;
}

/// <summary>The keyboard at one moment.</summary>
public readonly record struct KeysDown(bool Ctrl, bool Shift, bool Alt, Func<int, bool> IsDown);

/// <summary>Turns held keys into single presses.</summary>
public sealed class KeyWatcher
{
    private readonly HashSet<string> held = [];

    /// Once a frame: the actions pressed on it. A key that went down while typing doesn't count afterwards either, until
    /// it's let go.
    public IReadOnlyList<string> Update(KeysDown keys, IReadOnlyDictionary<string, KeyCombo> combos, bool typing)
    {
        List<string>? pressed = null;
        foreach (var (action, combo) in combos)
        {
            if (!combo.IsHeld(keys)) held.Remove(action);
            else if (held.Add(action) && !typing) (pressed ??= []).Add(action);
        }
        return pressed ?? (IReadOnlyList<string>)[];
    }

    /// The other action that already has this combination, or null when it's free. Modifiers without a key take nothing.
    public static string? UsedBy(IReadOnlyDictionary<string, KeyCombo> combos, string action, KeyCombo combo)
    {
        if (combo.Key == 0) return null;
        foreach (var (other, taken) in combos)
            if (other != action && taken == combo) return other;
        return null;
    }
}
