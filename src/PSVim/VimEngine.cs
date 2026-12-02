namespace PSVim;

/// <summary>
/// Core Vim modal state machine for PowerShell 7.
/// Supports Normal, Insert, Visual (v), VisualLine (V), counts, motions,
/// operators (d, c, y, gu, gU, g~), text objects (iw/aw/quotes/brackets),
/// surround (ys/cs/ds/Visual S), registers, and dot repeat.
/// </summary>
public sealed class VimEngine
{
    private readonly IVimHost _host;

    public VimMode Mode { get; private set; } = VimMode.Insert;

    // Pending command state
    private int _count1;
    private int _count2;
    private PendingOperator _pendingOp = PendingOperator.None;
    private PendingCharAction _pendingChar = PendingCharAction.None;
    private bool _pendingG;
    private bool _pendingS;
    private bool _pendingInner;
    private bool _pendingAround;
    private char _surroundChangeOld;
    private TextSpan? _pendingSurroundSpan;

    // Visual mode state (tracks inclusive Vim cursor separately from PSReadLine's exclusive selection end)
    private int _visualAnchor;
    private int _visualCursor;
    private int? _desiredColumn;

    // Registers & repeat state
    private string _registerText = string.Empty;
    private bool _registerLinewise;
    private CharSearch? _lastCharSearch;

    // Dot-repeat recording of Normal-mode key sequences
    private readonly List<VimKey> _currentCommandKeys = new();
    private List<VimKey>? _lastMutatingCommand;
    private bool _isReplaying;

    public bool SyncSystemClipboard { get; set; } = true;

    public VimEngine(IVimHost host)
    {
        _host = host;
    }

    /// <summary>
    /// Called when the user presses Escape (or Ctrl+[) in Insert mode.
    /// </summary>
    public void EnterNormalFromInsert()
    {
        ResetPending();
        Mode = VimMode.Normal;
        _desiredColumn = null;

        var (buffer, cursor) = _host.GetBufferState();
        var (lineStart, _) = MotionEngine.GetLineBounds(buffer, cursor);
        int newPos = cursor > lineStart ? cursor - 1 : cursor;
        newPos = MotionEngine.ClampNormalCursor(buffer, newPos);

        _host.EnterViCommandMode();
        _host.SetVisualSelection(null, newPos, false, buffer);
        _host.SetCursorPosition(newPos);
        _host.SetCursorShape(CursorShape.Block);
        _host.OnModeChanged(Mode);
    }

    /// <summary>
    /// Called when the user presses Ctrl+W in Insert mode: deletes the word before the cursor
    /// (plus any whitespace between it and the cursor), like readline/PSReadLine.
    /// </summary>
    public void DeleteWordBeforeCursorInInsert()
    {
        var (buffer, cursor) = _host.GetBufferState();
        int start = MotionEngine.FindWordDeleteStart(buffer, cursor);
        if (start >= cursor) return;

        _host.Delete(start, cursor - start);
        _host.SetCursorPosition(start);
    }

    /// <summary>
    /// Called when a line is accepted (Enter) or canceled (Ctrl+C), resetting for the next prompt.
    /// </summary>
    public void ResetToInsertForNextPrompt()
    {
        ResetPending();
        Mode = VimMode.Insert;
        _desiredColumn = null;
        _host.ClearModeIndicator();
        _host.SetCursorShape(CursorShape.Bar);
    }

    private void EnterInsertMode(int cursorPos)
    {
        ResetPending();
        Mode = VimMode.Insert;
        _desiredColumn = null;
        var (buffer, _) = _host.GetBufferState();
        _host.SetVisualSelection(null, cursorPos, false, buffer);
        _host.EnterViInsertMode();
        _host.SetCursorPosition(Math.Clamp(cursorPos, 0, buffer.Length));
        _host.SetCursorShape(CursorShape.Bar);
        _host.OnModeChanged(Mode);
    }

    private void EnterNormalMode(int cursorPos)
    {
        ResetPending();
        Mode = VimMode.Normal;
        var (buffer, _) = _host.GetBufferState();
        int clamped = MotionEngine.ClampNormalCursor(buffer, cursorPos);
        _host.SetVisualSelection(null, clamped, false, buffer);
        _host.SetCursorPosition(clamped);
        _host.SetCursorShape(CursorShape.Block);
        _host.OnModeChanged(Mode);
    }

    private void EnterVisualMode(bool linewise)
    {
        ResetPending();
        var (buffer, cursor) = _host.GetBufferState();
        int clamped = MotionEngine.ClampNormalCursor(buffer, cursor);
        Mode = linewise ? VimMode.VisualLine : VimMode.Visual;
        _visualAnchor = clamped;
        _visualCursor = clamped;
        _desiredColumn = null;
        _host.SetCursorShape(CursorShape.Block);
        _host.SetVisualSelection(_visualAnchor, _visualCursor, linewise, buffer);
        _host.OnModeChanged(Mode);
    }

    private void ResetPending()
    {
        _count1 = 0;
        _count2 = 0;
        _pendingOp = PendingOperator.None;
        _pendingChar = PendingCharAction.None;
        _pendingG = false;
        _pendingS = false;
        _pendingInner = false;
        _pendingAround = false;
        _surroundChangeOld = '\0';
        _pendingSurroundSpan = null;
        if (!_isReplaying)
        {
            _currentCommandKeys.Clear();
        }
    }

    private int EffectiveCount => Math.Max(1, _count1 == 0 ? 1 : _count1) * Math.Max(1, _count2 == 0 ? 1 : _count2);

    private void UpdateCursorShapeForPending()
    {
        if (Mode == VimMode.Insert)
        {
            _host.SetCursorShape(CursorShape.Bar);
        }
        else if (_pendingOp != PendingOperator.None || _pendingChar != PendingCharAction.None || _pendingS)
        {
            _host.SetCursorShape(CursorShape.Underline);
        }
        else
        {
            _host.SetCursorShape(CursorShape.Block);
        }
    }

    private void RecordMutatingCommand()
    {
        if (!_isReplaying && _currentCommandKeys.Count > 0)
        {
            _lastMutatingCommand = new List<VimKey>(_currentCommandKeys);
        }
    }

    /// <summary>
    /// Main entry point for every key pressed in Normal / Visual / VisualLine mode.
    /// </summary>
    public void HandleCommandKey(VimKey key)
    {
        if (Mode == VimMode.Insert)
        {
            // Safety sync: if PSReadLine is in Command mode when this fires, switch our state to Normal.
            Mode = VimMode.Normal;
        }

        // Ctrl+C cancels line
        if (key.Control && (key.Key == ConsoleKey.C || key.KeyChar == '\x03'))
        {
            ResetToInsertForNextPrompt();
            _host.CancelLine();
            return;
        }

        // Enter accepts line (in Normal mode)
        if (key.Key == ConsoleKey.Enter && !key.Shift && !key.Alt && !key.Control)
        {
            if (Mode is VimMode.Visual or VimMode.VisualLine)
            {
                EnterNormalMode(_visualCursor);
                return;
            }
            ResetToInsertForNextPrompt();
            _host.AcceptLine();
            return;
        }

        // Escape always returns to Normal mode and clears pending state
        if (key.IsEscape)
        {
            if (Mode is VimMode.Visual or VimMode.VisualLine)
            {
                EnterNormalMode(_visualCursor);
            }
            else
            {
                ResetPending();
                UpdateCursorShapeForPending();
            }
            return;
        }

        // Record key for dot repeat (unless it's '.' itself or we're in Visual mode)
        if (!_isReplaying && Mode == VimMode.Normal && !(key.IsPrintable && key.KeyChar == '.' && _pendingChar == PendingCharAction.None))
        {
            _currentCommandKeys.Add(key);
        }

        // 1. Handle pending single-character argument (f/F/t/T/r/ds/cs/ys/Visual S)
        if (_pendingChar != PendingCharAction.None)
        {
            HandlePendingChar(key);
            return;
        }

        // 2. Ctrl+R = Redo
        if (key.Control && (key.Key == ConsoleKey.R || key.KeyChar == '\x12'))
        {
            ResetPending();
            if (Mode is VimMode.Visual or VimMode.VisualLine)
            {
                EnterNormalMode(_visualCursor);
            }
            _host.Redo();
            return;
        }

        // 3. Arrow keys: Left/Right move cursor, Up/Down navigate shell history in Normal mode
        if (key.Key == ConsoleKey.LeftArrow) { ApplyMotion('h'); return; }
        if (key.Key == ConsoleKey.RightArrow) { ApplyMotion('l'); return; }
        if (key.Key == ConsoleKey.UpArrow)
        {
            if (Mode == VimMode.Normal && _pendingOp == PendingOperator.None)
            {
                ResetPending();
                _host.PreviousHistory();
            }
            else
            {
                ApplyMotion('k');
            }
            return;
        }
        if (key.Key == ConsoleKey.DownArrow)
        {
            if (Mode == VimMode.Normal && _pendingOp == PendingOperator.None)
            {
                ResetPending();
                _host.NextHistory();
            }
            else
            {
                ApplyMotion('j');
            }
            return;
        }
        if (key.Key == ConsoleKey.Home) { ApplyMotion('0'); return; }
        if (key.Key == ConsoleKey.End) { ApplyMotion('$'); return; }
        if (key.Key == ConsoleKey.Backspace) { ApplyMotion('h'); return; }
        if (key.Key == ConsoleKey.Delete) { HandleNormalDeleteChar(); return; }

        if (!key.IsPrintable)
        {
            return;
        }

        char ch = key.KeyChar;

        // 4. Pending text object target after 'i' or 'a'
        if (_pendingInner || _pendingAround)
        {
            bool inner = _pendingInner;
            _pendingInner = false;
            _pendingAround = false;
            HandleTextObject(inner, ch);
            return;
        }

        // 5. Pending 'g' or 's' (mini.surround) prefix
        if (_pendingG)
        {
            _pendingG = false;
            HandleGCommand(ch);
            return;
        }

        if (_pendingS)
        {
            _pendingS = false;
            HandleMiniSurroundCommand(ch);
            return;
        }

        // 6. Numeric counts (1-9, or 0 if already accumulating a count)
        if (char.IsDigit(ch))
        {
            int digit = ch - '0';
            if (digit != 0 || (_pendingOp == PendingOperator.None ? _count1 > 0 : _count2 > 0))
            {
                if (_pendingOp == PendingOperator.None)
                    _count1 = Math.Min(9999, _count1 * 10 + digit);
                else
                    _count2 = Math.Min(9999, _count2 * 10 + digit);
                return;
            }
        }

        // 7. Visual / VisualLine mode dispatch
        if (Mode is VimMode.Visual or VimMode.VisualLine)
        {
            HandleVisualKey(ch);
            return;
        }

        // 8. Operator-Pending mode dispatch
        if (_pendingOp != PendingOperator.None)
        {
            HandleOperatorPendingKey(ch);
            return;
        }

        // 9. Normal mode dispatch
        HandleNormalKey(ch);
    }

    private void HandlePendingChar(VimKey key)
    {
        if (!key.IsPrintable)
        {
            ResetPending();
            UpdateCursorShapeForPending();
            return;
        }

        char ch = key.KeyChar;
        var action = _pendingChar;
        _pendingChar = PendingCharAction.None;

        switch (action)
        {
            case PendingCharAction.FindForward:
            case PendingCharAction.FindBackward:
            case PendingCharAction.TillForward:
            case PendingCharAction.TillBackward:
            {
                bool forward = action is PendingCharAction.FindForward or PendingCharAction.TillForward;
                bool till = action is PendingCharAction.TillForward or PendingCharAction.TillBackward;
                _lastCharSearch = new CharSearch(ch, forward, till);
                ExecuteCharSearch(ch, forward, till);
                break;
            }
            case PendingCharAction.ReplaceChar:
            {
                var (buffer, cursor) = _host.GetBufferState();
                int count = EffectiveCount;
                var (_, lineEnd) = MotionEngine.GetLineBounds(buffer, cursor);
                if (cursor + count <= lineEnd)
                {
                    _host.Replace(cursor, count, new string(ch, count));
                    _host.SetCursorPosition(cursor + count - 1);
                    RecordMutatingCommand();
                }
                ResetPending();
                UpdateCursorShapeForPending();
                break;
            }
            case PendingCharAction.SurroundDelete:
            {
                if (SurroundEngine.DeleteSurround(_host, ch))
                {
                    RecordMutatingCommand();
                }
                ResetPending();
                UpdateCursorShapeForPending();
                break;
            }
            case PendingCharAction.SurroundChangeFrom:
            {
                _surroundChangeOld = ch;
                _pendingChar = PendingCharAction.SurroundChangeTo;
                UpdateCursorShapeForPending();
                break;
            }
            case PendingCharAction.SurroundChangeTo:
            {
                if (SurroundEngine.ChangeSurround(_host, _surroundChangeOld, ch))
                {
                    RecordMutatingCommand();
                }
                ResetPending();
                UpdateCursorShapeForPending();
                break;
            }
            case PendingCharAction.SurroundAddChar:
            {
                if (_pendingSurroundSpan is { } span && SurroundEngine.AddSurround(_host, span, ch))
                {
                    RecordMutatingCommand();
                }
                ResetPending();
                UpdateCursorShapeForPending();
                break;
            }
            case PendingCharAction.SurroundFindRight:
            case PendingCharAction.SurroundFindLeft:
            {
                SurroundEngine.FindSurroundPosition(_host, ch, findRight: action == PendingCharAction.SurroundFindRight);
                ResetPending();
                UpdateCursorShapeForPending();
                break;
            }
            case PendingCharAction.VisualSurroundChar:
            {
                var (buffer, _) = _host.GetBufferState();
                var span = GetVisualSpan(buffer);
                if (SurroundEngine.AddSurround(_host, span, ch))
                {
                    EnterNormalMode(span.Start);
                }
                else
                {
                    EnterNormalMode(_visualCursor);
                }
                break;
            }
        }
    }

    private void HandleNormalKey(char ch)
    {
        var (buffer, cursor) = _host.GetBufferState();
        int count = EffectiveCount;

        switch (ch)
        {
            // Mode switches
            case 'i':
                EnterInsertMode(cursor);
                return;
            case 'a':
                EnterInsertMode(buffer.Length == 0 ? 0 : Math.Min(buffer.Length, cursor + 1));
                return;
            case 'I':
                EnterInsertMode(MotionEngine.MoveFirstNonBlank(buffer, cursor));
                return;
            case 'A':
                EnterInsertMode(MotionEngine.MoveLineEnd(buffer, cursor, forOperator: true));
                return;
            case 'o':
            {
                _host.ClearModeIndicator();
                var (_, lineEnd) = MotionEngine.GetLineBounds(buffer, cursor);
                _host.Replace(lineEnd, 0, "\n");
                EnterInsertMode(lineEnd + 1);
                return;
            }
            case 'O':
            {
                _host.ClearModeIndicator();
                var (lineStart, _) = MotionEngine.GetLineBounds(buffer, cursor);
                _host.Replace(lineStart, 0, "\n");
                EnterInsertMode(lineStart);
                return;
            }
            case 'v':
                EnterVisualMode(linewise: false);
                return;
            case 'V':
                EnterVisualMode(linewise: true);
                return;

            // Operators
            case 'd':
                _pendingOp = PendingOperator.Delete;
                UpdateCursorShapeForPending();
                return;
            case 'c':
                _pendingOp = PendingOperator.Change;
                UpdateCursorShapeForPending();
                return;
            case 'y':
                _pendingOp = PendingOperator.Yank;
                UpdateCursorShapeForPending();
                return;

            // Shorthand edits
            case 'D':
            {
                var (_, lineEnd) = MotionEngine.GetLineBounds(buffer, cursor);
                ApplyOperatorToSpan(PendingOperator.Delete, new TextSpan(cursor, lineEnd));
                return;
            }
            case 'C':
            {
                var (_, lineEnd) = MotionEngine.GetLineBounds(buffer, cursor);
                ApplyOperatorToSpan(PendingOperator.Change, new TextSpan(cursor, lineEnd));
                return;
            }
            case 'Y':
            {
                var (ls, le) = MotionEngine.GetLineBounds(buffer, cursor);
                ApplyOperatorToSpan(PendingOperator.Yank, new TextSpan(ls, le, Linewise: true));
                return;
            }
            case 'x':
                HandleNormalDeleteChar();
                return;
            case 'X':
            {
                var (ls, _) = MotionEngine.GetLineBounds(buffer, cursor);
                int start = Math.Max(ls, cursor - count);
                if (cursor > start)
                {
                    ApplyOperatorToSpan(PendingOperator.Delete, new TextSpan(start, cursor));
                }
                else
                {
                    ResetPending();
                }
                return;
            }
            case 's':
                // mini.surround prefix: sa (add), sd (delete), sr (replace), sf/sF (find)
                _pendingS = true;
                UpdateCursorShapeForPending();
                return;
            case 'S':
            {
                var (ls, le) = MotionEngine.GetLineBounds(buffer, cursor);
                ApplyOperatorToSpan(PendingOperator.Change, new TextSpan(ls, le));
                return;
            }
            case 'r':
                _pendingChar = PendingCharAction.ReplaceChar;
                UpdateCursorShapeForPending();
                return;
            case '~':
            {
                var (_, le) = MotionEngine.GetLineBounds(buffer, cursor);
                int end = Math.Min(le, cursor + count);
                if (end > cursor)
                {
                    string slice = buffer.Substring(cursor, end - cursor);
                    string toggled = ToggleCase(slice);
                    _host.Replace(cursor, end - cursor, toggled);
                    _host.SetCursorPosition(MotionEngine.ClampNormalCursor(buffer, end));
                    RecordMutatingCommand();
                }
                ResetPending();
                return;
            }
            case 'J':
            {
                var (_, le) = MotionEngine.GetLineBounds(buffer, cursor);
                int nlPos = le;
                if (nlPos < buffer.Length && buffer[nlPos] == '\r') nlPos++;
                if (nlPos < buffer.Length && buffer[nlPos] == '\n')
                {
                    int nextStart = nlPos + 1;
                    int trimEnd = nextStart;
                    while (trimEnd < buffer.Length && (buffer[trimEnd] == ' ' || buffer[trimEnd] == '\t')) trimEnd++;
                    _host.Replace(le, trimEnd - le, " ");
                    _host.SetCursorPosition(le);
                    RecordMutatingCommand();
                }
                ResetPending();
                return;
            }

            // Paste
            case 'p':
                Paste(after: true, count);
                return;
            case 'P':
                Paste(after: false, count);
                return;

            // Undo & Repeat
            case 'u':
                ResetPending();
                _host.Undo();
                return;
            case '.':
                ReplayLastCommand();
                return;

            // Prefixes
            case 'g':
                _pendingG = true;
                return;
            case 'f':
                _pendingChar = PendingCharAction.FindForward;
                UpdateCursorShapeForPending();
                return;
            case 'F':
                _pendingChar = PendingCharAction.FindBackward;
                UpdateCursorShapeForPending();
                return;
            case 't':
                _pendingChar = PendingCharAction.TillForward;
                UpdateCursorShapeForPending();
                return;
            case 'T':
                _pendingChar = PendingCharAction.TillBackward;
                UpdateCursorShapeForPending();
                return;
            case ';':
                if (_lastCharSearch is { } s1)
                    ExecuteCharSearch(s1.Target, s1.Forward, s1.Till);
                else
                    ResetPending();
                return;
            case ',':
                if (_lastCharSearch is { } s2)
                    ExecuteCharSearch(s2.Target, !s2.Forward, s2.Till);
                else
                    ResetPending();
                return;

            // Motions
            default:
                ApplyMotion(ch);
                return;
        }
    }

    private void HandleNormalDeleteChar()
    {
        var (buffer, cursor) = _host.GetBufferState();
        var (_, le) = MotionEngine.GetLineBounds(buffer, cursor);
        int end = Math.Min(le, cursor + EffectiveCount);
        if (end > cursor)
        {
            ApplyOperatorToSpan(PendingOperator.Delete, new TextSpan(cursor, end));
        }
        else
        {
            ResetPending();
        }
    }

    private void HandleOperatorPendingKey(char ch)
    {
        var (buffer, cursor) = _host.GetBufferState();

        // Linewise doubled operators: dd, cc, yy, guu, gUU, g~~, saa (surround line)
        if ((ch == 'd' && _pendingOp == PendingOperator.Delete) ||
            (ch == 'c' && _pendingOp == PendingOperator.Change) ||
            (ch == 'y' && _pendingOp == PendingOperator.Yank) ||
            (ch == 'u' && _pendingOp == PendingOperator.Lowercase) ||
            (ch == 'U' && _pendingOp == PendingOperator.Uppercase) ||
            (ch == '~' && _pendingOp == PendingOperator.ToggleCase))
        {
            var span = GetMultiLineSpan(buffer, cursor, EffectiveCount);
            ApplyOperatorToSpan(_pendingOp, span);
            return;
        }

        if (ch == 'a' && _pendingOp == PendingOperator.SurroundAdd)
        {
            // saa<char> -> surround current line (from first non-blank to line end)
            // Wait: 'a' is also the 'around' text-object prefix (e.g. saaw"), so only trigger line surround on '_'!
            _pendingAround = true;
            return;
        }

        if (ch == '_' && _pendingOp == PendingOperator.SurroundAdd)
        {
            int start = MotionEngine.MoveFirstNonBlank(buffer, cursor);
            var (_, lineEnd) = MotionEngine.GetLineBounds(buffer, cursor);
            _pendingOp = PendingOperator.None;
            _pendingSurroundSpan = new TextSpan(start, lineEnd);
            _pendingChar = PendingCharAction.SurroundAddChar;
            UpdateCursorShapeForPending();
            return;
        }

        // Text object prefixes: i / a
        if (ch == 'i') { _pendingInner = true; return; }
        if (ch == 'a') { _pendingAround = true; return; }

        // Prefixes inside operator-pending
        if (ch == 'g') { _pendingG = true; return; }
        if (ch == 'f') { _pendingChar = PendingCharAction.FindForward; return; }
        if (ch == 'F') { _pendingChar = PendingCharAction.FindBackward; return; }
        if (ch == 't') { _pendingChar = PendingCharAction.TillForward; return; }
        if (ch == 'T') { _pendingChar = PendingCharAction.TillBackward; return; }
        if (ch == ';' && _lastCharSearch is { } s1) { ExecuteCharSearch(s1.Target, s1.Forward, s1.Till); return; }
        if (ch == ',' && _lastCharSearch is { } s2) { ExecuteCharSearch(s2.Target, !s2.Forward, s2.Till); return; }

        // Motion target for pending operator
        ApplyMotion(ch);
    }

    private void HandleVisualKey(char ch)
    {
        var (buffer, _) = _host.GetBufferState();
        var span = GetVisualSpan(buffer);

        switch (ch)
        {
            case 'v':
                if (Mode == VimMode.Visual)
                    EnterNormalMode(_visualCursor);
                else
                {
                    Mode = VimMode.Visual;
                    _host.SetVisualSelection(_visualAnchor, _visualCursor, false, buffer);
                    _host.OnModeChanged(Mode);
                }
                return;
            case 'V':
                if (Mode == VimMode.VisualLine)
                    EnterNormalMode(_visualCursor);
                else
                {
                    Mode = VimMode.VisualLine;
                    _host.SetVisualSelection(_visualAnchor, _visualCursor, true, buffer);
                    _host.OnModeChanged(Mode);
                }
                return;
            case 'o':
                (_visualAnchor, _visualCursor) = (_visualCursor, _visualAnchor);
                _host.SetVisualSelection(_visualAnchor, _visualCursor, Mode == VimMode.VisualLine, buffer);
                ResetPending();
                return;
            case 'd':
            case 'x':
                ApplyOperatorToSpan(PendingOperator.Delete, span);
                EnterNormalMode(span.Start);
                return;
            case 'c':
                ApplyOperatorToSpan(PendingOperator.Change, span);
                return;
            case 's':
                // mini.surround in Visual mode: sa<char>
                _pendingS = true;
                UpdateCursorShapeForPending();
                return;
            case 'y':
                ApplyOperatorToSpan(PendingOperator.Yank, span);
                EnterNormalMode(span.Start);
                return;
            case '~':
                ApplyOperatorToSpan(PendingOperator.ToggleCase, span);
                EnterNormalMode(span.Start);
                return;
            case 'u':
                ApplyOperatorToSpan(PendingOperator.Lowercase, span);
                EnterNormalMode(span.Start);
                return;
            case 'U':
                ApplyOperatorToSpan(PendingOperator.Uppercase, span);
                EnterNormalMode(span.Start);
                return;
            case 'p':
            case 'P':
            {
                string pasteText = GetRegisterOrClipboardText();
                if (!span.IsEmpty)
                {
                    string replaced = buffer.Substring(span.Start, span.Length);
                    _host.Replace(span.Start, span.Length, pasteText);
                    SetRegister(replaced, span.Linewise);
                    EnterNormalMode(span.Start + Math.Max(0, pasteText.Length - 1));
                }
                else
                {
                    EnterNormalMode(_visualCursor);
                }
                return;
            }
            case 'i':
                _pendingInner = true;
                return;
            case 'a':
                _pendingAround = true;
                return;
            case 'g':
                _pendingG = true;
                return;
            case 'f':
                _pendingChar = PendingCharAction.FindForward;
                return;
            case 'F':
                _pendingChar = PendingCharAction.FindBackward;
                return;
            case 't':
                _pendingChar = PendingCharAction.TillForward;
                return;
            case 'T':
                _pendingChar = PendingCharAction.TillBackward;
                return;
            case ';':
                if (_lastCharSearch is { } s1) ExecuteCharSearch(s1.Target, s1.Forward, s1.Till);
                return;
            case ',':
                if (_lastCharSearch is { } s2) ExecuteCharSearch(s2.Target, !s2.Forward, s2.Till);
                return;
            default:
                ApplyMotion(ch);
                return;
        }
    }

    private void HandleMiniSurroundCommand(char ch)
    {
        if (Mode is VimMode.Visual or VimMode.VisualLine)
        {
            if (ch == 'a')
            {
                _pendingChar = PendingCharAction.VisualSurroundChar;
                UpdateCursorShapeForPending();
                return;
            }
            ResetPending();
            UpdateCursorShapeForPending();
            return;
        }

        switch (ch)
        {
            case 'a':
                _pendingOp = PendingOperator.SurroundAdd;
                UpdateCursorShapeForPending();
                return;
            case 'd':
                _pendingChar = PendingCharAction.SurroundDelete;
                UpdateCursorShapeForPending();
                return;
            case 'r':
                _pendingChar = PendingCharAction.SurroundChangeFrom;
                UpdateCursorShapeForPending();
                return;
            case 'f':
                _pendingChar = PendingCharAction.SurroundFindRight;
                UpdateCursorShapeForPending();
                return;
            case 'F':
                _pendingChar = PendingCharAction.SurroundFindLeft;
                UpdateCursorShapeForPending();
                return;
            default:
                ResetPending();
                UpdateCursorShapeForPending();
                return;
        }
    }

    private void HandleGCommand(char ch)
    {
        switch (ch)
        {
            case 'g':
                ApplyMotionTarget(0, inclusive: true, linewise: true);
                return;
            case '_':
            {
                var (buffer, cursor) = GetCurrentBufferAndCursor();
                int target = MotionEngine.MoveLastNonBlank(buffer, cursor, EffectiveCount);
                ApplyMotionTarget(target, inclusive: true);
                return;
            }
            case 'j':
            {
                _desiredColumn = null;
                var (buffer, cursor) = GetCurrentBufferAndCursor();
                int target = MotionEngine.MoveDisplayVertical(buffer, cursor, EffectiveCount, _host.GetWindowWidth());
                ApplyMotionTarget(target, inclusive: true);
                return;
            }
            case 'k':
            {
                _desiredColumn = null;
                var (buffer, cursor) = GetCurrentBufferAndCursor();
                int target = MotionEngine.MoveDisplayVertical(buffer, cursor, -EffectiveCount, _host.GetWindowWidth());
                ApplyMotionTarget(target, inclusive: true);
                return;
            }
            case 'e':
            {
                var (buffer, cursor) = GetCurrentBufferAndCursor();
                int target = MotionEngine.MoveWordEndBackward(buffer, cursor, EffectiveCount, bigWord: false);
                ApplyMotionTarget(target, inclusive: true);
                return;
            }
            case 'E':
            {
                var (buffer, cursor) = GetCurrentBufferAndCursor();
                int target = MotionEngine.MoveWordEndBackward(buffer, cursor, EffectiveCount, bigWord: true);
                ApplyMotionTarget(target, inclusive: true);
                return;
            }
            case 'u':
                _pendingOp = PendingOperator.Lowercase;
                UpdateCursorShapeForPending();
                return;
            case 'U':
                _pendingOp = PendingOperator.Uppercase;
                UpdateCursorShapeForPending();
                return;
            case '~':
                _pendingOp = PendingOperator.ToggleCase;
                UpdateCursorShapeForPending();
                return;
            default:
                ResetPending();
                UpdateCursorShapeForPending();
                return;
        }
    }

    private void HandleTextObject(bool inner, char obj)
    {
        var (buffer, cursor) = GetCurrentBufferAndCursor();
        var span = TextObjectEngine.Resolve(buffer, cursor, inner, obj, EffectiveCount);
        if (span is null)
        {
            ResetPending();
            UpdateCursorShapeForPending();
            return;
        }

        if (Mode is VimMode.Visual or VimMode.VisualLine)
        {
            if (!span.Value.IsEmpty)
            {
                Mode = VimMode.Visual;
                _visualAnchor = span.Value.Start;
                _visualCursor = Math.Max(span.Value.Start, span.Value.End - 1);
                _host.SetVisualSelection(_visualAnchor, _visualCursor, false, buffer);
            }
            ResetPending();
            return;
        }

        if (_pendingOp != PendingOperator.None)
        {
            ApplyOperatorToSpan(_pendingOp, span.Value);
            return;
        }

        ResetPending();
    }

    private void ExecuteCharSearch(char target, bool forward, bool till)
    {
        var (buffer, cursor) = GetCurrentBufferAndCursor();
        int? pos = MotionEngine.FindChar(buffer, cursor, target, forward, till, EffectiveCount);
        if (pos is null)
        {
            ResetPending();
            UpdateCursorShapeForPending();
            return;
        }

        ApplyMotionTarget(pos.Value, inclusive: forward);
    }

    private void ApplyMotion(char ch)
    {
        var (buffer, cursor) = GetCurrentBufferAndCursor();
        int count = EffectiveCount;
        bool forOp = _pendingOp != PendingOperator.None;
        bool forChange = _pendingOp == PendingOperator.Change;

        switch (ch)
        {
            case 'h':
                _desiredColumn = null;
                ApplyMotionTarget(MotionEngine.MoveLeft(buffer, cursor, count), inclusive: false);
                return;
            case 'l':
            case ' ':
                _desiredColumn = null;
                ApplyMotionTarget(MotionEngine.MoveRight(buffer, cursor, count, allowPastLineEnd: forOp), inclusive: false);
                return;
            case 'j':
            {
                var (ls, _) = MotionEngine.GetLineBounds(buffer, cursor);
                _desiredColumn ??= cursor - ls;
                int? next = MotionEngine.MoveVertical(buffer, cursor, count, _desiredColumn);
                if (next is null)
                {
                    ResetPending();
                    UpdateCursorShapeForPending();
                }
                else
                {
                    ApplyMotionTarget(next.Value, inclusive: true, linewise: forOp);
                }
                return;
            }
            case 'k':
            {
                var (ls, _) = MotionEngine.GetLineBounds(buffer, cursor);
                _desiredColumn ??= cursor - ls;
                int? prev = MotionEngine.MoveVertical(buffer, cursor, -count, _desiredColumn);
                if (prev is null)
                {
                    ResetPending();
                    UpdateCursorShapeForPending();
                }
                else
                {
                    ApplyMotionTarget(prev.Value, inclusive: true, linewise: forOp);
                }
                return;
            }
            case '0':
                _desiredColumn = null;
                ApplyMotionTarget(MotionEngine.MoveLineStart(buffer, cursor), inclusive: false);
                return;
            case '^':
            case '_':
                _desiredColumn = null;
                ApplyMotionTarget(MotionEngine.MoveFirstNonBlank(buffer, cursor), inclusive: false);
                return;
            case '$':
                _desiredColumn = null;
                ApplyMotionTarget(MotionEngine.MoveLineEnd(buffer, cursor, forOperator: forOp), inclusive: !forOp);
                return;
            case 'w':
                _desiredColumn = null;
                ApplyMotionTarget(MotionEngine.MoveWordForward(buffer, cursor, count, bigWord: false, forChange: forChange), inclusive: false);
                return;
            case 'W':
                _desiredColumn = null;
                ApplyMotionTarget(MotionEngine.MoveWordForward(buffer, cursor, count, bigWord: true, forChange: forChange), inclusive: false);
                return;
            case 'e':
                _desiredColumn = null;
                ApplyMotionTarget(MotionEngine.MoveWordEnd(buffer, cursor, count, bigWord: false), inclusive: true);
                return;
            case 'E':
                _desiredColumn = null;
                ApplyMotionTarget(MotionEngine.MoveWordEnd(buffer, cursor, count, bigWord: true), inclusive: true);
                return;
            case 'b':
                _desiredColumn = null;
                ApplyMotionTarget(MotionEngine.MoveWordBackward(buffer, cursor, count, bigWord: false), inclusive: false);
                return;
            case 'B':
                _desiredColumn = null;
                ApplyMotionTarget(MotionEngine.MoveWordBackward(buffer, cursor, count, bigWord: true), inclusive: false);
                return;
            case '%':
            {
                _desiredColumn = null;
                int? match = MotionEngine.FindMatchingBracket(buffer, cursor);
                if (match is not null)
                    ApplyMotionTarget(match.Value, inclusive: true);
                else
                {
                    ResetPending();
                    UpdateCursorShapeForPending();
                }
                return;
            }
            case 'G':
                _desiredColumn = null;
                ApplyMotionTarget(Math.Max(0, buffer.Length - 1), inclusive: true, linewise: true);
                return;
            default:
                ResetPending();
                UpdateCursorShapeForPending();
                return;
        }
    }

    private void ApplyMotionTarget(int target, bool inclusive, bool linewise = false)
    {
        var (buffer, cursor) = GetCurrentBufferAndCursor();

        if (Mode is VimMode.Visual or VimMode.VisualLine)
        {
            _visualCursor = MotionEngine.ClampNormalCursor(buffer, target);
            _host.SetVisualSelection(_visualAnchor, _visualCursor, Mode == VimMode.VisualLine, buffer);
            ResetPending();
            return;
        }

        if (_pendingOp != PendingOperator.None)
        {
            TextSpan span;
            if (linewise)
            {
                int lo = Math.Min(cursor, target);
                int hi = Math.Max(cursor, target);
                int start = MotionEngine.GetLineBounds(buffer, lo).LineStart;
                int end = MotionEngine.GetLineBounds(buffer, hi).LineEnd;
                span = new TextSpan(start, end, Linewise: true);
            }
            else
            {
                int start = Math.Min(cursor, target);
                int end = Math.Max(cursor, target);
                if (inclusive && target >= cursor && end < buffer.Length)
                {
                    end++;
                }
                span = new TextSpan(start, end, Linewise: false);
            }

            ApplyOperatorToSpan(_pendingOp, span);
            return;
        }

        // Plain Normal-mode cursor move
        int clamped = MotionEngine.ClampNormalCursor(buffer, target);
        _host.SetCursorPosition(clamped);
        ResetPending();
        UpdateCursorShapeForPending();
    }

    private void ApplyOperatorToSpan(PendingOperator op, TextSpan span)
    {
        var (buffer, _) = _host.GetBufferState();
        int start = Math.Clamp(span.Start, 0, buffer.Length);
        int end = Math.Clamp(span.End, start, buffer.Length);
        int length = end - start;

        if (op == PendingOperator.SurroundAdd)
        {
            _pendingOp = PendingOperator.None;
            _pendingSurroundSpan = new TextSpan(start, end, span.Linewise);
            _pendingChar = PendingCharAction.SurroundAddChar;
            UpdateCursorShapeForPending();
            return;
        }

        string text = length > 0 ? buffer.Substring(start, length) : string.Empty;

        switch (op)
        {
            case PendingOperator.Yank:
                SetRegister(text, span.Linewise);
                if (Mode == VimMode.Normal)
                {
                    _host.SetCursorPosition(MotionEngine.ClampNormalCursor(buffer, start));
                }
                ResetPending();
                UpdateCursorShapeForPending();
                break;

            case PendingOperator.Delete:
            {
                SetRegister(text, span.Linewise);
                int delStart = start;
                int delLen = length;
                if (span.Linewise && buffer.Contains('\n'))
                {
                    // Remove trailing newline if present, else leading newline
                    if (end < buffer.Length && buffer[end] == '\r') delLen++;
                    if (delStart + delLen < buffer.Length && buffer[delStart + delLen] == '\n') delLen++;
                    else if (delStart > 0 && buffer[delStart - 1] == '\n')
                    {
                        delStart--;
                        delLen++;
                        if (delStart > 0 && buffer[delStart - 1] == '\r') { delStart--; delLen++; }
                    }
                }
                if (delLen > 0)
                {
                    _host.Delete(delStart, delLen);
                }
                var (newBuf, _) = _host.GetBufferState();
                _host.SetCursorPosition(MotionEngine.ClampNormalCursor(newBuf, delStart));
                RecordMutatingCommand();
                ResetPending();
                UpdateCursorShapeForPending();
                break;
            }

            case PendingOperator.Change:
                SetRegister(text, span.Linewise);
                if (length > 0)
                {
                    _host.Delete(start, length);
                }
                RecordMutatingCommand();
                EnterInsertMode(start);
                break;

            case PendingOperator.Lowercase:
                if (length > 0)
                {
                    _host.Replace(start, length, text.ToLowerInvariant());
                    _host.SetCursorPosition(MotionEngine.ClampNormalCursor(buffer, start));
                    RecordMutatingCommand();
                }
                ResetPending();
                UpdateCursorShapeForPending();
                break;

            case PendingOperator.Uppercase:
                if (length > 0)
                {
                    _host.Replace(start, length, text.ToUpperInvariant());
                    _host.SetCursorPosition(MotionEngine.ClampNormalCursor(buffer, start));
                    RecordMutatingCommand();
                }
                ResetPending();
                UpdateCursorShapeForPending();
                break;

            case PendingOperator.ToggleCase:
                if (length > 0)
                {
                    _host.Replace(start, length, ToggleCase(text));
                    _host.SetCursorPosition(MotionEngine.ClampNormalCursor(buffer, start));
                    RecordMutatingCommand();
                }
                ResetPending();
                UpdateCursorShapeForPending();
                break;
        }
    }

    private void Paste(bool after, int count)
    {
        string text = GetRegisterOrClipboardText();
        if (string.IsNullOrEmpty(text))
        {
            ResetPending();
            return;
        }

        string repeated = count == 1 ? text : string.Concat(Enumerable.Repeat(text, count));
        var (buffer, cursor) = _host.GetBufferState();

        if (_registerLinewise)
        {
            var (ls, le) = MotionEngine.GetLineBounds(buffer, cursor);
            if (after)
            {
                _host.Replace(le, 0, "\n" + repeated);
                _host.SetCursorPosition(le + 1);
            }
            else
            {
                _host.Replace(ls, 0, repeated + "\n");
                _host.SetCursorPosition(ls);
            }
        }
        else
        {
            int insertPos = after && buffer.Length > 0 ? Math.Min(buffer.Length, cursor + 1) : cursor;
            _host.Replace(insertPos, 0, repeated);
            _host.SetCursorPosition(Math.Max(0, insertPos + repeated.Length - 1));
        }

        RecordMutatingCommand();
        ResetPending();
    }

    private void ReplayLastCommand()
    {
        if (_lastMutatingCommand is null || _lastMutatingCommand.Count == 0 || _isReplaying)
        {
            ResetPending();
            return;
        }

        var keys = new List<VimKey>(_lastMutatingCommand);
        ResetPending();
        _isReplaying = true;
        try
        {
            foreach (var k in keys)
            {
                HandleCommandKey(k);
                if (Mode == VimMode.Insert)
                {
                    // Stop replay if the recorded command transitioned into Insert mode
                    break;
                }
            }
        }
        finally
        {
            _isReplaying = false;
        }
    }

    private TextSpan GetVisualSpan(string buffer)
    {
        if (buffer.Length == 0) return new TextSpan(0, 0, Mode == VimMode.VisualLine);
        int lo = Math.Min(_visualAnchor, _visualCursor);
        int hi = Math.Max(_visualAnchor, _visualCursor);

        if (Mode == VimMode.VisualLine)
        {
            int start = MotionEngine.GetLineBounds(buffer, lo).LineStart;
            int end = MotionEngine.GetLineBounds(buffer, hi).LineEnd;
            return new TextSpan(start, end, Linewise: true);
        }

        return new TextSpan(lo, Math.Min(buffer.Length, hi + 1), Linewise: false);
    }

    private static TextSpan GetMultiLineSpan(string buffer, int cursor, int lineCount)
    {
        var (start, end) = MotionEngine.GetLineBounds(buffer, cursor);
        for (int i = 1; i < lineCount; i++)
        {
            int next = end;
            if (next < buffer.Length && buffer[next] == '\r') next++;
            if (next >= buffer.Length || buffer[next] != '\n') break;
            next++;
            (_, end) = MotionEngine.GetLineBounds(buffer, next);
        }
        return new TextSpan(start, end, Linewise: true);
    }

    private (string Buffer, int Cursor) GetCurrentBufferAndCursor()
    {
        var (buffer, cursor) = _host.GetBufferState();
        if (Mode is VimMode.Visual or VimMode.VisualLine)
        {
            return (buffer, Math.Clamp(_visualCursor, 0, Math.Max(0, buffer.Length - 1)));
        }
        return (buffer, cursor);
    }

    private void SetRegister(string text, bool linewise)
    {
        _registerText = text;
        _registerLinewise = linewise;
        if (SyncSystemClipboard && !string.IsNullOrEmpty(text))
        {
            _host.SetClipboardText(text);
        }
    }

    private string GetRegisterOrClipboardText()
    {
        if (!string.IsNullOrEmpty(_registerText)) return _registerText;
        return SyncSystemClipboard ? (_host.GetClipboardText() ?? string.Empty) : string.Empty;
    }

    private static string ToggleCase(string s)
    {
        var chars = s.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (char.IsUpper(chars[i])) chars[i] = char.ToLowerInvariant(chars[i]);
            else if (char.IsLower(chars[i])) chars[i] = char.ToUpperInvariant(chars[i]);
        }
        return new string(chars);
    }
}
