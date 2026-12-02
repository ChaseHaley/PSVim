namespace PSVim;

/// <summary>
/// Resolves Vim text objects (iw, aw, iW, aW, i", a", i', a', i`, a`, i(, a(, i[, a[, i{, a{, i&lt;, a&lt;, ib, ab, iB, aB).
/// </summary>
public static class TextObjectEngine
{
    public static bool IsTextObjectTarget(char c) =>
        c is 'w' or 'W' or '"' or '\'' or '`' or '(' or ')' or 'b' or '[' or ']' or '{' or '}' or 'B' or '<' or '>';

    public static TextSpan? Resolve(string buffer, int cursor, bool inner, char obj, int count = 1)
    {
        if (buffer.Length == 0) return null;
        int pos = Math.Clamp(cursor, 0, buffer.Length - 1);

        return obj switch
        {
            'w' => ResolveWord(buffer, pos, inner, bigWord: false, count),
            'W' => ResolveWord(buffer, pos, inner, bigWord: true, count),
            '"' or '\'' or '`' => ResolveQuote(buffer, pos, inner, obj),
            '(' or ')' or 'b' => ResolvePair(buffer, pos, inner, '(', ')', count),
            '[' or ']' => ResolvePair(buffer, pos, inner, '[', ']', count),
            '{' or '}' or 'B' => ResolvePair(buffer, pos, inner, '{', '}', count),
            '<' or '>' => ResolvePair(buffer, pos, inner, '<', '>', count),
            _ => null
        };
    }

    private static TextSpan? ResolveWord(string buffer, int pos, bool inner, bool bigWord, int count)
    {
        int Kind(char c)
        {
            if (MotionEngine.IsWhitespace(c)) return 0;
            if (bigWord) return 1;
            return MotionEngine.IsWordChar(c) ? 1 : 2;
        }

        int kind = Kind(buffer[pos]);
        int start = pos;
        int end = pos + 1;

        while (start > 0 && Kind(buffer[start - 1]) == kind) start--;
        while (end < buffer.Length && Kind(buffer[end]) == kind) end++;

        // Support count > 1 (e.g., c2iw)
        for (int c = 1; c < count && end < buffer.Length; c++)
        {
            int nextKind = Kind(buffer[end]);
            while (end < buffer.Length && Kind(buffer[end]) == nextKind) end++;
        }

        if (!inner)
        {
            if (kind == 0)
            {
                // Cursor on whitespace: 'aw' includes following non-whitespace word
                if (end < buffer.Length)
                {
                    int nextKind = Kind(buffer[end]);
                    while (end < buffer.Length && Kind(buffer[end]) == nextKind) end++;
                }
            }
            else
            {
                // Include trailing horizontal whitespace if present; otherwise leading horizontal whitespace
                int trail = end;
                while (trail < buffer.Length && (buffer[trail] == ' ' || buffer[trail] == '\t')) trail++;
                if (trail > end)
                {
                    end = trail;
                }
                else
                {
                    while (start > 0 && (buffer[start - 1] == ' ' || buffer[start - 1] == '\t')) start--;
                }
            }
        }

        return new TextSpan(start, end);
    }

    private static TextSpan? ResolveQuote(string buffer, int pos, bool inner, char quote)
    {
        var (lineStart, lineEnd) = MotionEngine.GetLineBounds(buffer, pos);

        // Collect all unescaped quote positions on the current line
        var positions = new List<int>();
        for (int i = lineStart; i < lineEnd; i++)
        {
            if (buffer[i] == quote && !IsEscaped(buffer, i))
            {
                positions.Add(i);
            }
        }

        if (positions.Count < 2) return null;

        // Pair quotes sequentially: (0,1), (2,3), ...
        // First look for a pair containing pos; if none, look for the next pair after pos on the same line (Vim behavior!)
        int openIdx = -1;
        int closeIdx = -1;

        for (int i = 0; i + 1 < positions.Count; i += 2)
        {
            int a = positions[i];
            int b = positions[i + 1];
            if (pos >= a && pos <= b)
            {
                openIdx = a;
                closeIdx = b;
                break;
            }
        }

        if (openIdx < 0)
        {
            // Look for next pair forward on the line
            for (int i = 0; i + 1 < positions.Count; i += 2)
            {
                int a = positions[i];
                int b = positions[i + 1];
                if (a > pos)
                {
                    openIdx = a;
                    closeIdx = b;
                    break;
                }
            }
        }

        if (openIdx < 0) return null;

        if (inner)
        {
            return new TextSpan(openIdx + 1, closeIdx);
        }

        int aroundStart = openIdx;
        int aroundEnd = closeIdx + 1;
        // Vim's a" includes trailing spaces if any, else leading spaces
        int trail = aroundEnd;
        while (trail < lineEnd && (buffer[trail] == ' ' || buffer[trail] == '\t')) trail++;
        if (trail > aroundEnd)
        {
            aroundEnd = trail;
        }
        else
        {
            int lead = aroundStart;
            while (lead > lineStart && (buffer[lead - 1] == ' ' || buffer[lead - 1] == '\t')) lead--;
            aroundStart = lead;
        }

        return new TextSpan(aroundStart, aroundEnd);
    }

    private static bool IsEscaped(string buffer, int index)
    {
        // PowerShell uses backtick ` as escape char; backslash \ is also common in strings/regex
        if (index <= 0) return false;
        char prev = buffer[index - 1];
        return prev == '\\';
    }

    private static TextSpan? ResolvePair(string buffer, int pos, bool inner, char open, char close, int count)
    {
        // Find enclosing pair (supporting nesting and count for outer pairs).
        // If not inside one, also look for a pair starting forward on the current line (like Vim's ci().
        int openIdx = -1;
        int closeIdx = -1;

        int searchFrom = pos;
        for (int level = 0; level < count; level++)
        {
            var found = FindEnclosingPair(buffer, searchFrom, open, close);
            if (found is null)
            {
                if (level == 0)
                {
                    // Try finding next opening delimiter on the same line
                    var (_, lineEnd) = MotionEngine.GetLineBounds(buffer, pos);
                    for (int i = pos; i < lineEnd; i++)
                    {
                        if (buffer[i] == open)
                        {
                            found = FindEnclosingPair(buffer, i, open, close);
                            break;
                        }
                    }
                }
                if (found is null) return null;
            }

            (openIdx, closeIdx) = found.Value;
            searchFrom = openIdx - 1;
            if (searchFrom < 0 && level + 1 < count) return null;
        }

        if (openIdx < 0 || closeIdx < 0) return null;

        return inner
            ? new TextSpan(openIdx + 1, closeIdx)
            : new TextSpan(openIdx, closeIdx + 1);
    }

    public static (int Open, int Close)? FindEnclosingPair(string buffer, int pos, char open, char close)
    {
        if (pos < 0 || pos >= buffer.Length) return null;

        int openIdx = -1;
        if (buffer[pos] == open)
        {
            openIdx = pos;
        }
        else
        {
            int depth = 0;
            int i = buffer[pos] == close ? pos - 1 : pos;
            for (; i >= 0; i--)
            {
                if (buffer[i] == close) depth++;
                else if (buffer[i] == open)
                {
                    if (depth == 0)
                    {
                        openIdx = i;
                        break;
                    }
                    depth--;
                }
            }
        }

        if (openIdx < 0) return null;

        int closeDepth = 0;
        for (int i = openIdx; i < buffer.Length; i++)
        {
            if (buffer[i] == open) closeDepth++;
            else if (buffer[i] == close)
            {
                closeDepth--;
                if (closeDepth == 0)
                {
                    return (openIdx, i);
                }
            }
        }

        return null;
    }
}
