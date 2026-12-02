namespace PSVim;

/// <summary>
/// Pure-function implementation of Vim motions over a buffer string (supports single-line and multiline buffers).
/// </summary>
public static class MotionEngine
{
    public static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
    public static bool IsWhitespace(char c) => c == ' ' || c == '\t' || c == '\r' || c == '\n';

    private static int CharClass(char c)
    {
        if (IsWhitespace(c)) return 0;
        if (IsWordChar(c)) return 1;
        return 2; // punctuation
    }

    public static (int LineStart, int LineEnd) GetLineBounds(string buffer, int pos)
    {
        if (buffer.Length == 0) return (0, 0);
        int clamped = Math.Clamp(pos, 0, buffer.Length);
        if (clamped == buffer.Length && clamped > 0 && buffer[clamped - 1] != '\n')
        {
            clamped--;
        }

        int start = clamped;
        while (start > 0 && buffer[start - 1] != '\n')
        {
            start--;
        }

        int end = clamped;
        while (end < buffer.Length && buffer[end] != '\n')
        {
            end++;
        }

        // Exclude trailing \r if CRLF
        if (end > start && buffer[end - 1] == '\r')
        {
            end--;
        }

        return (start, end);
    }

    public static int ClampNormalCursor(string buffer, int pos)
    {
        if (buffer.Length == 0) return 0;
        if (pos >= buffer.Length && buffer[^1] == '\n') return buffer.Length;
        int clamped = Math.Clamp(pos, 0, buffer.Length - 1);
        var (lineStart, lineEnd) = GetLineBounds(buffer, clamped);
        if (lineEnd == lineStart) return lineStart;
        return Math.Clamp(clamped, lineStart, lineEnd - 1);
    }

    public static int MoveLeft(string buffer, int cursor, int count)
    {
        var (lineStart, _) = GetLineBounds(buffer, cursor);
        return Math.Max(lineStart, cursor - count);
    }

    public static int MoveRight(string buffer, int cursor, int count, bool allowPastLineEnd = false)
    {
        var (lineStart, lineEnd) = GetLineBounds(buffer, cursor);
        if (lineEnd == lineStart) return lineStart;
        int max = allowPastLineEnd ? lineEnd : lineEnd - 1;
        return Math.Min(max, cursor + count);
    }

    public static int MoveLineStart(string buffer, int cursor) => GetLineBounds(buffer, cursor).LineStart;

    public static int MoveFirstNonBlank(string buffer, int cursor)
    {
        var (lineStart, lineEnd) = GetLineBounds(buffer, cursor);
        int i = lineStart;
        while (i < lineEnd && (buffer[i] == ' ' || buffer[i] == '\t'))
        {
            i++;
        }
        return i < lineEnd ? i : Math.Max(lineStart, lineEnd - 1);
    }

    public static int MoveLineEnd(string buffer, int cursor, bool forOperator = false)
    {
        var (lineStart, lineEnd) = GetLineBounds(buffer, cursor);
        if (forOperator) return lineEnd;
        return lineEnd > lineStart ? lineEnd - 1 : lineStart;
    }

    public static int MoveLastNonBlank(string buffer, int cursor, int count = 1)
    {
        int pos = cursor;
        if (count > 1)
        {
            pos = MoveVertical(buffer, cursor, count - 1) ?? cursor;
        }
        var (lineStart, lineEnd) = GetLineBounds(buffer, pos);
        if (lineEnd == lineStart) return lineStart;
        int i = lineEnd - 1;
        while (i > lineStart && (buffer[i] == ' ' || buffer[i] == '\t'))
        {
            i--;
        }
        return i;
    }

    /// <summary>
    /// Moves up/down within a multiline buffer. Returns null if already on the first/last line
    /// so the caller can delegate to shell history.
    /// </summary>
    public static int? MoveVertical(string buffer, int cursor, int deltaLines, int? desiredColumn = null)
    {
        var (curStart, curEnd) = GetLineBounds(buffer, cursor);
        int col = desiredColumn ?? (cursor - curStart);

        if (deltaLines < 0)
        {
            int lineStart = curStart;
            int moved = 0;
            while (moved < -deltaLines)
            {
                if (lineStart == 0) return moved == 0 ? null : PositionOnLine(buffer, lineStart, col);
                int prevEnd = lineStart - 1; // points to '\n'
                if (prevEnd > 0 && buffer[prevEnd - 1] == '\r') prevEnd--;
                var (prevStart, _) = GetLineBounds(buffer, prevEnd);
                lineStart = prevStart;
                moved++;
            }
            return PositionOnLine(buffer, lineStart, col);
        }
        else if (deltaLines > 0)
        {
            int lineStart = curStart;
            int lineEnd = curEnd;
            int moved = 0;
            while (moved < deltaLines)
            {
                int nextPos = lineEnd;
                if (nextPos < buffer.Length && buffer[nextPos] == '\r') nextPos++;
                if (nextPos >= buffer.Length || buffer[nextPos] != '\n')
                {
                    return moved == 0 ? null : PositionOnLine(buffer, lineStart, col);
                }
                nextPos++; // first char of next line
                var (ns, ne) = GetLineBounds(buffer, nextPos);
                lineStart = ns;
                lineEnd = ne;
                moved++;
            }
            return PositionOnLine(buffer, lineStart, col);
        }

        return cursor;
    }

    /// <summary>
    /// Moves up/down by wrapped display rows (gj / gk) given the terminal window width.
    /// Moves within a wrapped logical line by +/- windowWidth first, then crosses to adjacent logical lines.
    /// </summary>
    public static int MoveDisplayVertical(string buffer, int cursor, int deltaRows, int windowWidth)
    {
        if (buffer.Length == 0 || deltaRows == 0) return cursor;
        int width = Math.Max(1, windowWidth);
        int pos = ClampNormalCursor(buffer, cursor);
        int steps = Math.Abs(deltaRows);
        int dir = deltaRows > 0 ? 1 : -1;

        for (int s = 0; s < steps; s++)
        {
            var (lineStart, lineEnd) = GetLineBounds(buffer, pos);
            int lineLen = lineEnd - lineStart;

            if (dir > 0)
            {
                int next = pos + width;
                if (next < lineEnd)
                {
                    pos = next;
                }
                else if (lineLen > width && (pos - lineStart) / width < (lineLen - 1) / width)
                {
                    // There is a shorter final wrapped row on this same logical line
                    pos = lineEnd - 1;
                }
                else
                {
                    // Move to next logical line at matching wrapped column
                    int visualCol = (pos - lineStart) % width;
                    int? nextLine = MoveVertical(buffer, pos, 1, visualCol);
                    if (nextLine is null) break;
                    pos = nextLine.Value;
                }
            }
            else
            {
                int prev = pos - width;
                if (prev >= lineStart)
                {
                    pos = prev;
                }
                else
                {
                    // Move to previous logical line's last wrapped row at matching visual column
                    int visualCol = (pos - lineStart) % width;
                    int? prevLine = MoveVertical(buffer, pos, -1, 0);
                    if (prevLine is null) break;
                    var (pStart, pEnd) = GetLineBounds(buffer, prevLine.Value);
                    int pLen = pEnd - pStart;
                    if (pLen == 0)
                    {
                        pos = pStart;
                    }
                    else
                    {
                        int lastRowStart = pStart + ((pLen - 1) / width) * width;
                        pos = Math.Min(pEnd - 1, lastRowStart + visualCol);
                    }
                }
            }
        }

        return pos;
    }

    private static int PositionOnLine(string buffer, int lineStart, int col)
    {
        var (s, e) = GetLineBounds(buffer, lineStart);
        if (e == s) return s;
        return Math.Min(s + col, e - 1);
    }

    public static int MoveWordForward(string buffer, int cursor, int count, bool bigWord, bool forChange = false)
    {
        if (buffer.Length == 0) return 0;
        int pos = Math.Clamp(cursor, 0, buffer.Length);

        for (int step = 0; step < count; step++)
        {
            if (pos >= buffer.Length) break;

            bool isLastStepForChange = forChange && step == count - 1;
            int startClass = bigWord ? (IsWhitespace(buffer[pos]) ? 0 : 1) : CharClass(buffer[pos]);

            if (startClass != 0)
            {
                while (pos < buffer.Length)
                {
                    int cls = bigWord ? (IsWhitespace(buffer[pos]) ? 0 : 1) : CharClass(buffer[pos]);
                    if (cls != startClass) break;
                    pos++;
                }
            }

            if (isLastStepForChange)
            {
                // In Vim, 'cw' behaves like 'ce' (does not consume trailing whitespace)
                break;
            }

            while (pos < buffer.Length && IsWhitespace(buffer[pos]))
            {
                pos++;
            }
        }

        return pos;
    }

    public static int MoveWordEnd(string buffer, int cursor, int count, bool bigWord)
    {
        if (buffer.Length == 0) return 0;
        int pos = Math.Clamp(cursor, 0, buffer.Length - 1);

        for (int step = 0; step < count; step++)
        {
            if (pos >= buffer.Length - 1) break;
            pos++;

            while (pos < buffer.Length && IsWhitespace(buffer[pos]))
            {
                pos++;
            }
            if (pos >= buffer.Length) return buffer.Length - 1;

            int cls = bigWord ? 1 : CharClass(buffer[pos]);
            while (pos + 1 < buffer.Length)
            {
                int nextCls = bigWord ? (IsWhitespace(buffer[pos + 1]) ? 0 : 1) : CharClass(buffer[pos + 1]);
                if (nextCls != cls) break;
                pos++;
            }
        }

        return Math.Clamp(pos, 0, buffer.Length - 1);
    }

    public static int MoveWordBackward(string buffer, int cursor, int count, bool bigWord)
    {
        if (buffer.Length == 0) return 0;
        int pos = Math.Clamp(cursor, 0, buffer.Length - 1);

        for (int step = 0; step < count; step++)
        {
            if (pos <= 0) break;
            pos--;

            while (pos > 0 && IsWhitespace(buffer[pos]))
            {
                pos--;
            }

            int cls = bigWord ? (IsWhitespace(buffer[pos]) ? 0 : 1) : CharClass(buffer[pos]);
            while (pos > 0)
            {
                int prevCls = bigWord ? (IsWhitespace(buffer[pos - 1]) ? 0 : 1) : CharClass(buffer[pos - 1]);
                if (prevCls != cls) break;
                pos--;
            }
        }

        return pos;
    }

    /// <summary>
    /// Start of the region deleted by Insert-mode Ctrl+W: whitespace before the cursor, then the
    /// preceding run of word characters or punctuation. Unlike <see cref="MoveWordBackward"/>,
    /// <paramref name="cursor"/> is an Insert-mode gap position and may equal <c>buffer.Length</c>.
    /// </summary>
    public static int FindWordDeleteStart(string buffer, int cursor)
    {
        int pos = Math.Clamp(cursor, 0, buffer.Length);
        while (pos > 0 && IsWhitespace(buffer[pos - 1]))
        {
            pos--;
        }

        if (pos == 0) return 0;

        int cls = CharClass(buffer[pos - 1]);
        while (pos > 0 && CharClass(buffer[pos - 1]) == cls)
        {
            pos--;
        }

        return pos;
    }

    public static int MoveWordEndBackward(string buffer, int cursor, int count, bool bigWord)
    {
        if (buffer.Length == 0) return 0;
        int pos = Math.Clamp(cursor, 0, buffer.Length - 1);

        for (int step = 0; step < count; step++)
        {
            if (pos <= 0) break;
            int cls = bigWord ? (IsWhitespace(buffer[pos]) ? 0 : 1) : CharClass(buffer[pos]);
            while (pos > 0)
            {
                int prevCls = bigWord ? (IsWhitespace(buffer[pos - 1]) ? 0 : 1) : CharClass(buffer[pos - 1]);
                if (prevCls != cls) break;
                pos--;
            }
            if (pos > 0) pos--;
            while (pos > 0 && IsWhitespace(buffer[pos]))
            {
                pos--;
            }
        }

        return pos;
    }

    public static int? FindChar(string buffer, int cursor, char target, bool forward, bool till, int count)
    {
        if (buffer.Length == 0) return null;
        var (lineStart, lineEnd) = GetLineBounds(buffer, cursor);
        int pos = cursor;
        int found = 0;

        if (forward)
        {
            for (int i = pos + 1; i < lineEnd; i++)
            {
                if (buffer[i] == target)
                {
                    found++;
                    if (found == count)
                    {
                        return till ? Math.Max(cursor, i - 1) : i;
                    }
                }
            }
        }
        else
        {
            for (int i = pos - 1; i >= lineStart; i--)
            {
                if (buffer[i] == target)
                {
                    found++;
                    if (found == count)
                    {
                        return till ? Math.Min(cursor, i + 1) : i;
                    }
                }
            }
        }

        return null;
    }

    public static int? FindMatchingBracket(string buffer, int cursor)
    {
        if (buffer.Length == 0 || cursor < 0 || cursor >= buffer.Length) return null;

        var (lineStart, lineEnd) = GetLineBounds(buffer, cursor);
        int start = cursor;

        // If cursor isn't on a bracket, scan forward on the current line to find one (Vim behavior)
        if (!IsBracket(buffer[start]))
        {
            int idx = -1;
            for (int i = cursor; i < lineEnd; i++)
            {
                if (IsBracket(buffer[i]))
                {
                    idx = i;
                    break;
                }
            }
            if (idx < 0) return null;
            start = idx;
        }

        char ch = buffer[start];
        (char match, int dir) = ch switch
        {
            '(' => (')', 1),
            ')' => ('(', -1),
            '[' => (']', 1),
            ']' => ('[', -1),
            '{' => ('}', 1),
            '}' => ('{', -1),
            '<' => ('>', 1),
            '>' => ('<', -1),
            _ => ('\0', 0)
        };

        if (dir == 0) return null;

        int depth = 0;
        for (int i = start; i >= 0 && i < buffer.Length; i += dir)
        {
            if (buffer[i] == ch) depth++;
            else if (buffer[i] == match)
            {
                depth--;
                if (depth == 0) return i;
            }
        }

        return null;
    }

    private static bool IsBracket(char c) => c is '(' or ')' or '[' or ']' or '{' or '}' or '<' or '>';
}
