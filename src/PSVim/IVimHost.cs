namespace PSVim;

/// <summary>
/// Abstraction over the shell line editor (PSReadLine in production, FakeVimHost in unit tests).
/// </summary>
public interface IVimHost
{
    (string Buffer, int Cursor) GetBufferState();
    void SetCursorPosition(int position);
    void Replace(int start, int length, string replacement);
    void Insert(string text);
    void Delete(int start, int length);

    /// <summary>
    /// Updates the visual selection highlight. When anchor == null, clears any active selection.
    /// Positions are 0-based buffer offsets; <paramref name="cursor"/> is the inclusive Vim cursor cell.
    /// </summary>
    void SetVisualSelection(int? anchor, int cursor, bool linewise, string buffer);

    void EnterViInsertMode();
    void EnterViCommandMode();
    void SetCursorShape(CursorShape shape);
    void OnModeChanged(VimMode mode);
    void ClearModeIndicator();

    void Undo();
    void Redo();
    void PreviousHistory();
    void NextHistory();
    void AcceptLine();
    void CancelLine();

    void SetClipboardText(string text);
    string? GetClipboardText();
    int GetWindowWidth();
}
