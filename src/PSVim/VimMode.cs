namespace PSVim;

public enum VimMode
{
    Insert,
    Normal,
    Visual,
    VisualLine
}

public enum CursorShape
{
    Block,
    Bar,
    Underline
}

public enum ModeIndicatorStyle
{
    None,
    Osc,
    Title,
    Both
}

public enum PendingOperator
{
    None,
    Delete,
    Change,
    Yank,
    Lowercase,
    Uppercase,
    ToggleCase,
    SurroundAdd
}

public enum PendingCharAction
{
    None,
    FindForward,
    FindBackward,
    TillForward,
    TillBackward,
    ReplaceChar,
    SurroundDelete,
    SurroundChangeFrom,
    SurroundChangeTo,
    SurroundAddChar,
    SurroundFindRight,
    SurroundFindLeft,
    VisualSurroundChar
}

public readonly record struct TextSpan(int Start, int End, bool Linewise = false)
{
    public int Length => Math.Max(0, End - Start);
    public bool IsEmpty => End <= Start;
}

public readonly record struct CharSearch(char Target, bool Forward, bool Till);

public readonly record struct VimKey(
    ConsoleKey Key,
    char KeyChar,
    bool Control = false,
    bool Alt = false,
    bool Shift = false)
{
    public static VimKey FromConsoleKeyInfo(ConsoleKeyInfo info) => new(
        info.Key,
        info.KeyChar,
        (info.Modifiers & ConsoleModifiers.Control) != 0,
        (info.Modifiers & ConsoleModifiers.Alt) != 0,
        (info.Modifiers & ConsoleModifiers.Shift) != 0);

    public bool IsEscape =>
        Key == ConsoleKey.Escape ||
        (Control && (Key == ConsoleKey.Oem4 || KeyChar == '[' || KeyChar == '\x1b'));

    public bool IsPrintable => !Control && !Alt && KeyChar >= ' ' && KeyChar != '\x7f';
}
