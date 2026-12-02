namespace PSVim;

/// <summary>
/// mini.surround style operations:
/// - sa{motion/textobj}{char} (Normal) / sa{char} (Visual): add surrounding
/// - sd{char}: delete surrounding
/// - sr{old}{new}: replace surrounding
/// - sf{char} / sF{char}: find right / left surrounding
/// </summary>
public static class SurroundEngine
{
    public static (string Left, string Right) GetPair(char ch) => ch switch
    {
        '(' => ("( ", " )"),
        ')' or 'b' => ("(", ")"),
        '[' => ("[ ", " ]"),
        ']' => ("[", "]"),
        '{' => ("{ ", " }"),
        '}' or 'B' => ("{", "}"),
        '<' => ("< ", " >"),
        '>' => ("<", ">"),
        _ => (ch.ToString(), ch.ToString())
    };

    public static bool FindSurroundPosition(IVimHost host, char target, bool findRight)
    {
        var (buffer, cursor) = host.GetBufferState();
        var found = FindSurround(buffer, cursor, target);
        if (found is null) return false;

        int dest = findRight ? found.Value.Close : found.Value.Open;
        host.SetCursorPosition(dest);
        return true;
    }

    public static (int Open, int Close)? FindSurround(string buffer, int cursor, char target)
    {
        if (buffer.Length == 0) return null;
        int pos = Math.Clamp(cursor, 0, buffer.Length - 1);

        if (target is '"' or '\'' or '`')
        {
            var span = TextObjectEngine.Resolve(buffer, pos, inner: false, target);
            if (span is null) return null;
            // Find exact quote indices inside the resolved span
            int open = -1;
            int close = -1;
            for (int i = span.Value.Start; i < span.Value.End; i++)
            {
                if (buffer[i] == target)
                {
                    if (open < 0) open = i;
                    else close = i;
                }
            }
            return open >= 0 && close > open ? (open, close) : null;
        }

        var pair = target switch
        {
            '(' or ')' or 'b' => ('(', ')'),
            '[' or ']' => ('[', ']'),
            '{' or '}' or 'B' => ('{', '}'),
            '<' or '>' => ('<', '>'),
            _ => (target, target)
        };

        if (pair.Item1 == pair.Item2)
        {
            // Generic symmetric delimiter on current line
            var (lineStart, lineEnd) = MotionEngine.GetLineBounds(buffer, pos);
            int left = -1;
            for (int i = pos; i >= lineStart; i--)
            {
                if (buffer[i] == target) { left = i; break; }
            }
            if (left < 0) return null;
            int right = -1;
            for (int i = Math.Max(pos, left + 1); i < lineEnd; i++)
            {
                if (buffer[i] == target) { right = i; break; }
            }
            return right > left ? (left, right) : null;
        }

        return TextObjectEngine.FindEnclosingPair(buffer, pos, pair.Item1, pair.Item2);
    }

    public static bool DeleteSurround(IVimHost host, char target)
    {
        var (buffer, cursor) = host.GetBufferState();
        var found = FindSurround(buffer, cursor, target);
        if (found is null) return false;

        var (open, close) = found.Value;
        string inner = buffer.Substring(open + 1, close - open - 1);
        host.Replace(open, close - open + 1, inner);
        host.SetCursorPosition(Math.Min(open, Math.Max(0, buffer.Length - 3)));
        return true;
    }

    public static bool ChangeSurround(IVimHost host, char oldTarget, char newTarget)
    {
        var (buffer, cursor) = host.GetBufferState();
        var found = FindSurround(buffer, cursor, oldTarget);
        if (found is null) return false;

        var (open, close) = found.Value;
        var (left, right) = GetPair(newTarget);
        string inner = buffer.Substring(open + 1, close - open - 1);
        host.Replace(open, close - open + 1, left + inner + right);
        host.SetCursorPosition(open);
        return true;
    }

    public static bool AddSurround(IVimHost host, TextSpan span, char surroundChar)
    {
        var (buffer, _) = host.GetBufferState();
        if (span.Start < 0 || span.End > buffer.Length || span.End < span.Start) return false;

        var (left, right) = GetPair(surroundChar);
        string inner = buffer.Substring(span.Start, span.Length);
        host.Replace(span.Start, span.Length, left + inner + right);
        host.SetCursorPosition(span.Start);
        return true;
    }
}
