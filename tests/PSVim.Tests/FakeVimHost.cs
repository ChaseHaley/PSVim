using PSVim;

namespace PSVim.Tests;

internal sealed class FakeVimHost : IVimHost
{
    private readonly Stack<(string Buffer, int Cursor)> _undoStack = new();
    private readonly Stack<(string Buffer, int Cursor)> _redoStack = new();

    public string Buffer { get; set; }
    public int Cursor { get; set; }
    public bool InInsertMode { get; private set; } = true;
    public CursorShape LastCursorShape { get; private set; } = CursorShape.Bar;

    public int? SelectionAnchor { get; private set; }
    public int SelectionCursor { get; private set; }
    public bool SelectionLinewise { get; private set; }

    public int HistoryPrevCalls { get; private set; }
    public int HistoryNextCalls { get; private set; }
    public int AcceptLineCalls { get; private set; }
    public int CancelLineCalls { get; private set; }
    public string? Clipboard { get; set; }
    public int WindowWidth { get; set; } = 80;
    public List<VimMode> ModeTransitions { get; } = new();
    public int ClearIndicatorCalls { get; private set; }

    public FakeVimHost(string initialBuffer = "", int initialCursor = 0)
    {
        Buffer = initialBuffer;
        Cursor = initialCursor;
    }

    private void PushUndo()
    {
        _undoStack.Push((Buffer, Cursor));
        _redoStack.Clear();
    }

    public (string Buffer, int Cursor) GetBufferState() => (Buffer, Cursor);

    public void SetCursorPosition(int position) => Cursor = Math.Clamp(position, 0, Buffer.Length);

    public void Replace(int start, int length, string replacement)
    {
        PushUndo();
        Buffer = Buffer.Remove(start, length).Insert(start, replacement);
    }

    public void Insert(string text)
    {
        PushUndo();
        Buffer = Buffer.Insert(Cursor, text);
        Cursor += text.Length;
    }

    public void Delete(int start, int length)
    {
        PushUndo();
        Buffer = Buffer.Remove(start, length);
    }

    public void SetVisualSelection(int? anchor, int cursor, bool linewise, string buffer)
    {
        SelectionAnchor = anchor;
        SelectionCursor = cursor;
        SelectionLinewise = linewise;
    }

    public void EnterViInsertMode() => InInsertMode = true;
    public void EnterViCommandMode() => InInsertMode = false;
    public void SetCursorShape(CursorShape shape) => LastCursorShape = shape;
    public void OnModeChanged(VimMode mode) => ModeTransitions.Add(mode);
    public void ClearModeIndicator() => ClearIndicatorCalls++;

    public void Undo()
    {
        if (_undoStack.Count == 0) return;
        _redoStack.Push((Buffer, Cursor));
        (Buffer, Cursor) = _undoStack.Pop();
    }

    public void Redo()
    {
        if (_redoStack.Count == 0) return;
        _undoStack.Push((Buffer, Cursor));
        (Buffer, Cursor) = _redoStack.Pop();
    }

    public void PreviousHistory() => HistoryPrevCalls++;
    public void NextHistory() => HistoryNextCalls++;
    public void AcceptLine() => AcceptLineCalls++;
    public void CancelLine() => CancelLineCalls++;
    public void SetClipboardText(string text) => Clipboard = text;
    public string? GetClipboardText() => Clipboard;
    public int GetWindowWidth() => WindowWidth;
}
