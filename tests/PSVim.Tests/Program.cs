using PSVim;
using PSVim.Tests;

int passed = 0;
int failed = 0;

void RunTest(string name, Action test)
{
    try
    {
        test();
        passed++;
        Console.WriteLine($"  [PASS] {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"  [FAIL] {name}: {ex.Message}");
    }
}

void AssertEqual<T>(T expected, T actual, string? msg = null)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new Exception($"{msg ?? "Assertion failed"}: expected <{expected}>, got <{actual}>");
    }
}

void SendKeys(VimEngine engine, string keys)
{
    foreach (char c in keys)
    {
        engine.HandleCommandKey(new VimKey(ConsoleKey.NoName, c));
    }
}

void SendEsc(VimEngine engine)
{
    engine.HandleCommandKey(new VimKey(ConsoleKey.Escape, '\x1b'));
}

Console.WriteLine("Running PSVim test suite...\n");

// --- 1. Basic motions & counts ---
RunTest("Basic motions: h, l, w, b, e, 0, ^, $, counts", () =>
{
    var host = new FakeVimHost("  git commit -m 'hello world'", 2);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert(); // moves left to 1
    AssertEqual(VimMode.Normal, engine.Mode);
    AssertEqual(1, host.Cursor);

    SendKeys(engine, "^");
    AssertEqual(2, host.Cursor, "^ should jump to 'g'");

    SendKeys(engine, "w");
    AssertEqual(6, host.Cursor, "w should jump to 'commit'");

    SendKeys(engine, "e");
    AssertEqual(11, host.Cursor, "e should jump to end of 'commit'");

    SendKeys(engine, "b");
    AssertEqual(6, host.Cursor, "b should jump back to 'commit'");

    SendKeys(engine, "0");
    AssertEqual(0, host.Cursor, "0 should jump to start of line");

    SendKeys(engine, "$");
    AssertEqual(host.Buffer.Length - 1, host.Cursor, "$ should jump to last char");

    SendKeys(engine, "03l");
    AssertEqual(3, host.Cursor, "03l should land on index 3");
});

// --- 2. f/F/t/T and ;/, ---
RunTest("Char search: f, t, F, T, ;, ,", () =>
{
    var host = new FakeVimHost("alpha-beta-gamma", 0);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "f-");
    AssertEqual(5, host.Cursor);

    SendKeys(engine, ";");
    AssertEqual(10, host.Cursor);

    SendKeys(engine, ",");
    AssertEqual(5, host.Cursor);

    SendKeys(engine, "tg");
    AssertEqual(10, host.Cursor);
});

// --- 3. Text objects: ciw, daw, ci', ci", ci( ---
RunTest("Text object: ciw changes inner word and enters Insert mode", () =>
{
    var host = new FakeVimHost("git checkout main", 7); // inside 'checkout'
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "ciw");
    AssertEqual("git  main", host.Buffer);
    AssertEqual(4, host.Cursor);
    AssertEqual(VimMode.Insert, engine.Mode);
    AssertEqual(true, host.InInsertMode);
});

RunTest("Text object: daw deletes around word including trailing space", () =>
{
    var host = new FakeVimHost("git checkout main", 7);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "daw");
    AssertEqual("git main", host.Buffer);
    AssertEqual(4, host.Cursor);
    AssertEqual(VimMode.Normal, engine.Mode);
});

RunTest("Text object: ci' changes inside single quotes", () =>
{
    var host = new FakeVimHost("git commit -m 'old message'", 20);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "ci'");
    AssertEqual("git commit -m ''", host.Buffer);
    AssertEqual(15, host.Cursor);
    AssertEqual(VimMode.Insert, engine.Mode);
});

RunTest("Text object: ci\" finds forward quotes on same line", () =>
{
    var host = new FakeVimHost("echo \"hello world\"", 0);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "ci\"");
    AssertEqual("echo \"\"", host.Buffer);
    AssertEqual(6, host.Cursor);
    AssertEqual(VimMode.Insert, engine.Mode);
});

RunTest("Text object: ci( handles nested parentheses", () =>
{
    var host = new FakeVimHost("foo(bar(baz), qux)", 13); // on space after inner ')'
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "ci(");
    AssertEqual("foo()", host.Buffer);
    AssertEqual(4, host.Cursor);
    AssertEqual(VimMode.Insert, engine.Mode);
});

RunTest("Text object: da( deletes parentheses too", () =>
{
    var host = new FakeVimHost("Write-Host (1 + 2)", 14);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "da(");
    AssertEqual("Write-Host ", host.Buffer);
});

// --- 4. Visual mode (v and V) ---
RunTest("Visual mode: v + motion + d deletes inclusive selection", () =>
{
    var host = new FakeVimHost("hello world", 0);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "ve"); // select "hello" (0..4 inclusive)
    AssertEqual(VimMode.Visual, engine.Mode);
    AssertEqual(0, host.SelectionAnchor);
    AssertEqual(4, host.SelectionCursor);

    SendKeys(engine, "d");
    AssertEqual(" world", host.Buffer);
    AssertEqual(VimMode.Normal, engine.Mode);
    AssertEqual((int?)null, host.SelectionAnchor);
});

RunTest("Visual mode: vi\" + y + p yanks and pastes inside quotes", () =>
{
    var host = new FakeVimHost("echo \"abc\"", 7);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "vi\"y");
    AssertEqual(VimMode.Normal, engine.Mode);
    AssertEqual("abc", host.Clipboard);

    SendKeys(engine, "$p");
    AssertEqual("echo \"abc\"abc", host.Buffer);
});

RunTest("Visual Line mode: V + d deletes whole line in multiline buffer", () =>
{
    var host = new FakeVimHost("line1\nline2\nline3", 8); // on line2
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "Vd");
    AssertEqual("line1\nline3", host.Buffer);
    AssertEqual(VimMode.Normal, engine.Mode);
});

RunTest("Visual mode: Escape cancels selection and returns to Normal", () =>
{
    var host = new FakeVimHost("hello world", 2);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "vll");
    AssertEqual(VimMode.Visual, engine.Mode);
    SendEsc(engine);
    AssertEqual(VimMode.Normal, engine.Mode);
    AssertEqual((int?)null, host.SelectionAnchor);
});

// --- 5. mini.surround (sa, sd, sr, sf, sF, Visual sa) ---
RunTest("mini.surround: saiw\" wraps word in double quotes", () =>
{
    var host = new FakeVimHost("echo hello world", 7);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "saiw\"");
    AssertEqual("echo \"hello\" world", host.Buffer);
    AssertEqual(VimMode.Normal, engine.Mode);
});

RunTest("mini.surround: saiw) wraps tight, saiw( wraps with spaces", () =>
{
    var host1 = new FakeVimHost("echo hello", 7);
    var engine1 = new VimEngine(host1);
    engine1.EnterNormalFromInsert();
    SendKeys(engine1, "saiw)");
    AssertEqual("echo (hello)", host1.Buffer);

    var host2 = new FakeVimHost("echo hello", 7);
    var engine2 = new VimEngine(host2);
    engine2.EnterNormalFromInsert();
    SendKeys(engine2, "saiw(");
    AssertEqual("echo ( hello )", host2.Buffer);
});

RunTest("mini.surround: sr\"' replaces double quotes with single quotes", () =>
{
    var host = new FakeVimHost("echo \"hello\"", 8);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "sr\"'");
    AssertEqual("echo 'hello'", host.Buffer);
});

RunTest("mini.surround: sr(] replaces parens with tight brackets", () =>
{
    var host = new FakeVimHost("foo(bar)", 5);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "sr(]");
    AssertEqual("foo[bar]", host.Buffer);
});

RunTest("mini.surround: sd\" deletes surrounding quotes", () =>
{
    var host = new FakeVimHost("echo \"hello\"", 8);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "sd\"");
    AssertEqual("echo hello", host.Buffer);
});

RunTest("mini.surround: sf\" and sF\" jump to right and left surrounding quotes", () =>
{
    var host = new FakeVimHost("echo \"hello\"", 8);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "sf\"");
    AssertEqual(11, host.Cursor);

    SendKeys(engine, "sF\"");
    AssertEqual(5, host.Cursor);
});

RunTest("mini.surround: Visual sa' wraps visual selection in single quotes", () =>
{
    var host = new FakeVimHost("echo hello world", 6);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert(); // cursor at 5 ('h')

    SendKeys(engine, "v$sa'");
    AssertEqual("echo 'hello world'", host.Buffer);
    AssertEqual(VimMode.Normal, engine.Mode);
});

// --- 6. Operators, Undo/Redo, Dot repeat, Multiline history fallback ---
RunTest("Dot repeat: dw followed by . deletes next word", () =>
{
    var host = new FakeVimHost("one two three", 0);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "dw");
    AssertEqual("two three", host.Buffer);

    SendKeys(engine, ".");
    AssertEqual("three", host.Buffer);
});

RunTest("Undo and Redo: u and Ctrl+R", () =>
{
    var host = new FakeVimHost("abcdef", 1);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "x");
    AssertEqual("bcdef", host.Buffer);

    SendKeys(engine, "u");
    AssertEqual("abcdef", host.Buffer);

    engine.HandleCommandKey(new VimKey(ConsoleKey.R, '\x12', Control: true));
    AssertEqual("bcdef", host.Buffer);
});

RunTest("Multiline j/k stays inside buffer; Up/Down arrows navigate shell history", () =>
{
    var host = new FakeVimHost("first\nsecond", 2);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert(); // cursor 1 on line 1

    SendKeys(engine, "j");
    AssertEqual(7, host.Cursor, "j should move to line 2 col 1");
    AssertEqual(0, host.HistoryNextCalls);

    SendKeys(engine, "j");
    AssertEqual(7, host.Cursor, "j on last line should stay on last line");
    AssertEqual(0, host.HistoryNextCalls, "j must not navigate shell history");

    SendKeys(engine, "k");
    AssertEqual(1, host.Cursor, "k should move back to line 1");
    AssertEqual(0, host.HistoryPrevCalls);

    SendKeys(engine, "k");
    AssertEqual(1, host.Cursor, "k on first line should stay on first line");
    AssertEqual(0, host.HistoryPrevCalls, "k must not navigate shell history");

    engine.HandleCommandKey(new VimKey(ConsoleKey.UpArrow, '\0'));
    AssertEqual(1, host.HistoryPrevCalls, "UpArrow should call PreviousHistory");

    engine.HandleCommandKey(new VimKey(ConsoleKey.DownArrow, '\0'));
    AssertEqual(1, host.HistoryNextCalls, "DownArrow should call NextHistory");
});

RunTest("gj and gk move across wrapped display rows", () =>
{
    // 25 chars with window width 10 -> 3 wrapped rows: [0..9], [10..19], [20..24]
    var host = new FakeVimHost("0123456789abcdefghijABCDE", 3) { WindowWidth = 10 };
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert(); // cursor at 2 ('2')

    SendKeys(engine, "gj");
    AssertEqual(12, host.Cursor, "gj should move down one wrapped row (+10)");

    SendKeys(engine, "gj");
    AssertEqual(22, host.Cursor, "second gj should move to third wrapped row (+10)");

    SendKeys(engine, "gk");
    AssertEqual(12, host.Cursor, "gk should move up one wrapped row (-10)");

    SendKeys(engine, "gk");
    AssertEqual(2, host.Cursor, "second gk should move back to first wrapped row (-10)");
});

RunTest("g_ motion and yg_ yank to last non-blank char", () =>
{
    var host = new FakeVimHost("hello world   ", 0);
    var engine = new VimEngine(host);
    engine.EnterNormalFromInsert();

    SendKeys(engine, "yg_");
    AssertEqual("hello world", host.Clipboard);

    SendKeys(engine, "g_");
    AssertEqual(10, host.Cursor, "g_ should land on 'd' before trailing spaces");
});

RunTest("Visual backward delete from last char of multiline buffer (Video 1 & 2)", () =>
{
    // Video 1: v on last char 'd', move left to 'a', press d -> leaves empty line 4
    var host1 = new FakeVimHost("foo\nbar\nbaz\nabcd", 16);
    var engine1 = new VimEngine(host1);
    engine1.EnterNormalFromInsert(); // cursor at 15 ('d')
    SendKeys(engine1, "vhhhd");
    AssertEqual("foo\nbar\nbaz\n", host1.Buffer);
    AssertEqual(12, host1.Cursor, "Cursor should remain on empty line 4");

    // Video 2: v on last char 'd', press k, press 0, press d -> leaves foo\nbar\n with cursor on empty line 3
    var host2 = new FakeVimHost("foo\nbar\nbaz\nabcd", 16);
    var engine2 = new VimEngine(host2);
    engine2.EnterNormalFromInsert(); // cursor at 15 ('d')
    SendKeys(engine2, "vk0d");
    AssertEqual("foo\nbar\n", host2.Buffer);
    AssertEqual(8, host2.Cursor, "Cursor should remain on empty line 3");
});

RunTest("Mode indicator callbacks fire on Normal, Visual, VisualLine, Insert and clear on reset", () =>
{
    var host = new FakeVimHost("hello", 2);
    var engine = new VimEngine(host);

    engine.EnterNormalFromInsert();
    SendKeys(engine, "vV");
    SendEsc(engine);
    SendKeys(engine, "i");
    engine.ResetToInsertForNextPrompt();

    AssertEqual(5, host.ModeTransitions.Count);
    AssertEqual(VimMode.Normal, host.ModeTransitions[0]);
    AssertEqual(VimMode.Visual, host.ModeTransitions[1]);
    AssertEqual(VimMode.VisualLine, host.ModeTransitions[2]);
    AssertEqual(VimMode.Normal, host.ModeTransitions[3]);
    AssertEqual(VimMode.Insert, host.ModeTransitions[4]);
    AssertEqual(1, host.ClearIndicatorCalls);
});

RunTest("Insert Ctrl+W deletes word before cursor (trailing space, punctuation, mid-line, single char)", () =>
{
    var host = new FakeVimHost("git commit -m foo  ", 19);
    var engine = new VimEngine(host);

    engine.DeleteWordBeforeCursorInInsert();
    AssertEqual("git commit -m ", host.Buffer, "deletes trailing spaces and the word");
    AssertEqual(14, host.Cursor);

    engine.DeleteWordBeforeCursorInInsert();
    AssertEqual("git commit -", host.Buffer, "deletes word chars only, stops at punctuation");

    engine.DeleteWordBeforeCursorInInsert();
    AssertEqual("git commit ", host.Buffer, "deletes punctuation run");

    var host2 = new FakeVimHost("foo b", 5);
    new VimEngine(host2).DeleteWordBeforeCursorInInsert();
    AssertEqual("foo ", host2.Buffer, "single-char word at end of buffer");

    var host3 = new FakeVimHost("cd src/bar", 6);
    var engine3 = new VimEngine(host3);
    engine3.DeleteWordBeforeCursorInInsert();
    AssertEqual("cd /bar", host3.Buffer, "mid-line keeps text after cursor");
    AssertEqual(3, host3.Cursor);
    AssertEqual(VimMode.Insert, engine3.Mode);

    engine3.DeleteWordBeforeCursorInInsert();
    engine3.DeleteWordBeforeCursorInInsert();
    AssertEqual("/bar", host3.Buffer);
    AssertEqual(0, host3.Cursor);
    engine3.DeleteWordBeforeCursorInInsert();
    AssertEqual("/bar", host3.Buffer, "no-op at start of buffer");
});

Console.WriteLine($"\nResult: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
