using System.Reflection;

namespace PSVim;

/// <summary>
/// Runtime reflection-bound bridge to Microsoft.PowerShell.PSConsoleReadLine.
/// Zero compile-time dependency on PSReadLine version so it works across PowerShell 7.4 - 7.7+.
/// </summary>
public sealed class PSReadLineHost : IVimHost
{
    private readonly Type _psrlType;
    private readonly MethodInfo _getBufferState;
    private readonly MethodInfo _setCursorPosition;
    private readonly MethodInfo _replace;
    private readonly MethodInfo _insert;
    private readonly MethodInfo _delete;
    private readonly MethodInfo _setMark;
    private readonly MethodInfo _selectForwardChar;
    private readonly MethodInfo _selectBackwardChar;
    private readonly MethodInfo _viInsertMode;
    private readonly MethodInfo _viCommandMode;
    private readonly MethodInfo _undo;
    private readonly MethodInfo _redo;
    private readonly MethodInfo _previousHistory;
    private readonly MethodInfo _nextHistory;
    private readonly MethodInfo _acceptLine;
    private readonly MethodInfo _cancelLine;

    public bool EnableCursorShape { get; set; } = true;
    public ModeIndicatorStyle ModeIndicator { get; set; } = ModeIndicatorStyle.Osc;
    public Action<VimMode>? ModeChangeCallback { get; set; }

    public PSReadLineHost()
    {
        _psrlType = ResolvePSReadLineType()
            ?? throw new InvalidOperationException(
                "Microsoft.PowerShell.PSConsoleReadLine is not loaded. Import PSReadLine before enabling PSVim.");

        const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;

        _getBufferState = _psrlType.GetMethod(
            "GetBufferState",
            flags,
            null,
            new[] { typeof(string).MakeByRefType(), typeof(int).MakeByRefType() },
            null) ?? throw MissingMethod("GetBufferState(out string, out int)");

        _setCursorPosition = _psrlType.GetMethod("SetCursorPosition", flags, null, new[] { typeof(int) }, null)
            ?? throw MissingMethod("SetCursorPosition(int)");

        _replace = _psrlType.GetMethod("Replace", flags, null, new[] { typeof(int), typeof(int), typeof(string) }, null)
            ?? _psrlType.GetMethods(flags).First(m => m.Name == "Replace" && m.GetParameters().Length >= 3);

        _insert = _psrlType.GetMethod("Insert", flags, null, new[] { typeof(string) }, null)
            ?? throw MissingMethod("Insert(string)");

        _delete = _psrlType.GetMethod("Delete", flags, null, new[] { typeof(int), typeof(int) }, null)
            ?? throw MissingMethod("Delete(int, int)");

        _setMark = GetHandlerMethod("SetMark");
        _selectForwardChar = GetHandlerMethod("SelectForwardChar");
        _selectBackwardChar = GetHandlerMethod("SelectBackwardChar");
        _viInsertMode = GetHandlerMethod("ViInsertMode");
        _viCommandMode = GetHandlerMethod("ViCommandMode");
        _undo = GetHandlerMethod("Undo");
        _redo = GetHandlerMethod("Redo");
        _previousHistory = GetHandlerMethod("PreviousHistory");
        _nextHistory = GetHandlerMethod("NextHistory");
        _acceptLine = GetHandlerMethod("AcceptLine");
        _cancelLine = GetHandlerMethod("CancelLine");
    }

    private MethodInfo GetHandlerMethod(string name) =>
        _psrlType.GetMethod(
            name,
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { typeof(ConsoleKeyInfo?), typeof(object) },
            null) ?? throw MissingMethod($"{name}(ConsoleKeyInfo?, object)");

    private static MissingMethodException MissingMethod(string sig) =>
        new($"PSConsoleReadLine.{sig} was not found.");

    private static Type? ResolvePSReadLineType()
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            var t = asm.GetType("Microsoft.PowerShell.PSConsoleReadLine", throwOnError: false);
            if (t is not null) return t;
        }
        return Type.GetType("Microsoft.PowerShell.PSConsoleReadLine, Microsoft.PowerShell.PSReadLine2", throwOnError: false);
    }

    public (string Buffer, int Cursor) GetBufferState()
    {
        var args = new object?[] { null, 0 };
        _getBufferState.Invoke(null, args);
        return ((string?)args[0] ?? string.Empty, (int)(args[1] ?? 0));
    }

    public void SetCursorPosition(int position) =>
        _setCursorPosition.Invoke(null, new object[] { Math.Max(0, position) });

    public void Replace(int start, int length, string replacement)
    {
        var parameters = _replace.GetParameters();
        if (parameters.Length == 3)
        {
            _replace.Invoke(null, new object[] { start, length, replacement });
        }
        else
        {
            var args = new object?[parameters.Length];
            args[0] = start;
            args[1] = length;
            args[2] = replacement;
            _replace.Invoke(null, args);
        }
    }

    public void Insert(string text) => _insert.Invoke(null, new object[] { text });

    public void Delete(int start, int length) => _delete.Invoke(null, new object[] { start, length });

    public void SetVisualSelection(int? anchor, int cursor, bool linewise, string buffer)
    {
        if (anchor is null || buffer.Length == 0)
        {
            // Moving cursor without a selection handler clears PSReadLine's active mark/selection
            SetCursorPosition(Math.Clamp(cursor, 0, buffer.Length));
            return;
        }

        int selStart;
        int selEnd;
        if (linewise)
        {
            int lo = Math.Min(anchor.Value, cursor);
            int hi = Math.Max(anchor.Value, cursor);
            selStart = MotionEngine.GetLineBounds(buffer, lo).LineStart;
            selEnd = MotionEngine.GetLineBounds(buffer, hi).LineEnd;
        }
        else
        {
            int lo = Math.Min(anchor.Value, cursor);
            int hi = Math.Max(anchor.Value, cursor);
            selStart = lo;
            selEnd = Math.Min(buffer.Length, hi + 1);
        }

        int count = Math.Max(0, selEnd - selStart);
        if (count == 0)
        {
            SetCursorPosition(selStart);
            return;
        }

        // Note: In PSReadLine Vi Command mode, SetCursorPosition(buffer.Length) clamps to
        // buffer.Length - 1, which shifts backward selections off by 1 when selEnd == buffer.Length.
        // Selecting forward from selStart with SelectForwardChar(count) reaches buffer.Length cleanly.
        if (cursor >= anchor.Value || selEnd >= buffer.Length)
        {
            SetCursorPosition(selStart);
            _setMark.Invoke(null, new object?[] { null, null });
            _selectForwardChar.Invoke(null, new object?[] { null, count });
        }
        else
        {
            SetCursorPosition(selEnd);
            _setMark.Invoke(null, new object?[] { null, null });
            _selectBackwardChar.Invoke(null, new object?[] { null, count });
        }
    }

    public void EnterViInsertMode() => _viInsertMode.Invoke(null, new object?[] { null, null });
    public void EnterViCommandMode() => _viCommandMode.Invoke(null, new object?[] { null, null });

    public void SetCursorShape(CursorShape shape)
    {
        if (!EnableCursorShape) return;
        // DECSCUSR VT escape sequences (supported in Windows Terminal, WezTerm, Alacritty, iTerm2, etc.)
        string seq = shape switch
        {
            CursorShape.Block => "\u001b[2 q",
            CursorShape.Bar => "\u001b[6 q",
            CursorShape.Underline => "\u001b[4 q",
            _ => "\u001b[0 q"
        };
        Console.Write(seq);
    }

    public void OnModeChanged(VimMode mode)
    {
        if (ModeIndicator is ModeIndicatorStyle.Osc or ModeIndicatorStyle.Both)
        {
            string oscMode = mode switch
            {
                VimMode.Normal => "normal",
                VimMode.Insert => "insert",
                VimMode.Visual => "visual",
                VimMode.VisualLine => "v-line",
                _ => "insert"
            };
            Console.Write($"\u001b]7502;mode={oscMode}\u0007");
        }

        if (ModeIndicator is ModeIndicatorStyle.Title or ModeIndicatorStyle.Both)
        {
            string label = FormatModeLabel(mode);
            Console.Write($"\u001b]0;[{label}] PowerShell\u0007");
        }

        ModeChangeCallback?.Invoke(mode);
    }

    public void ClearModeIndicator()
    {
        if (ModeIndicator is ModeIndicatorStyle.Osc or ModeIndicatorStyle.Both)
        {
            Console.Write("\u001b]7502;mode=insert\u0007");
        }
    }

    public void EmitClearOsc()
    {
        if (ModeIndicator is ModeIndicatorStyle.Osc or ModeIndicatorStyle.Both)
        {
            Console.Write("\u001b]7502;mode=clear\u0007");
        }
    }

    private static string FormatModeLabel(VimMode mode) => mode switch
    {
        VimMode.Normal => "NORMAL",
        VimMode.Insert => "INSERT",
        VimMode.Visual => "VISUAL",
        VimMode.VisualLine => "V-LINE",
        _ => "INSERT"
    };

    public void Undo() => _undo.Invoke(null, new object?[] { null, null });
    public void Redo() => _redo.Invoke(null, new object?[] { null, null });
    public void PreviousHistory() => _previousHistory.Invoke(null, new object?[] { null, null });
    public void NextHistory() => _nextHistory.Invoke(null, new object?[] { null, null });
    public void AcceptLine() => _acceptLine.Invoke(null, new object?[] { null, null });
    public void CancelLine() => _cancelLine.Invoke(null, new object?[] { null, null });

    public void SetClipboardText(string text)
    {
        // Best-effort clipboard integration via Windows/PSReadLine Clipboard if available
        try
        {
            var clipType = _psrlType.Assembly.GetType("Microsoft.PowerShell.Internal.Clipboard", throwOnError: false);
            var setText = clipType?.GetMethod("SetText", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(string) }, null);
            setText?.Invoke(null, new object[] { text });
        }
        catch
        {
            // Ignore clipboard errors in headless/restricted terminals
        }
    }

    public string? GetClipboardText()
    {
        try
        {
            var clipType = _psrlType.Assembly.GetType("Microsoft.PowerShell.Internal.Clipboard", throwOnError: false);
            var getText = clipType?.GetMethod("GetText", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, Type.EmptyTypes, null);
            return getText?.Invoke(null, null) as string;
        }
        catch
        {
            return null;
        }
    }

    public int GetWindowWidth()
    {
        try
        {
            return Console.WindowWidth;
        }
        catch
        {
            return 80;
        }
    }
}
