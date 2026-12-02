namespace PSVim;

/// <summary>
/// Static entry point invoked by PSVim.psm1 key handlers.
/// </summary>
public static class PSVimRuntime
{
    private static PSReadLineHost? _host;
    private static VimEngine? _engine;

    public static VimMode CurrentMode => _engine?.Mode ?? VimMode.Insert;

    public static void Initialize(
        bool enableCursorShape = true,
        bool syncClipboard = true,
        ModeIndicatorStyle modeIndicator = ModeIndicatorStyle.Osc,
        Action<VimMode>? onModeChange = null)
    {
        _host = new PSReadLineHost
        {
            EnableCursorShape = enableCursorShape,
            ModeIndicator = modeIndicator,
            ModeChangeCallback = onModeChange
        };
        _engine = new VimEngine(_host) { SyncSystemClipboard = syncClipboard };
        _host.OnModeChanged(VimMode.Insert);
    }

    public static void Shutdown()
    {
        _host?.EmitClearOsc();
    }

    public static void HandleCommandKey(ConsoleKeyInfo? key, object? arg)
    {
        if (_engine is null || key is null) return;
        _engine.HandleCommandKey(VimKey.FromConsoleKeyInfo(key.Value));
    }

    public static void HandleInsertEscape(ConsoleKeyInfo? key, object? arg)
    {
        _engine?.EnterNormalFromInsert();
    }

    public static void HandleInsertDeleteWord(ConsoleKeyInfo? key, object? arg)
    {
        _engine?.DeleteWordBeforeCursorInInsert();
    }

    public static void HandlePromptReset()
    {
        _engine?.ResetToInsertForNextPrompt();
    }
}
