# PSVim

A fast, C#-backed Vim modal editing layer for **PowerShell 7 / PSReadLine**.

Built on top of `PSReadLine` so you keep PowerShell syntax highlighting, tab completion, Predictive IntelliSense, and history search—while replacing PSReadLine's limited Vi command mode with a real Vim state machine.

## Features

- **Modes:** `Insert`, `Normal`, `Visual` (`v`), `Visual Line` (`V`), single-char `Replace` (`r`)
- **Insert mode:** `Ctrl+W` deletes the word before the cursor (readline / PSReadLine style)
- **Cursor shapes:** Bar (`Insert`), Block (`Normal`/`Visual`), Underline (`Operator-pending`/`Replace`)
- **Motions & counts:** `h j k l`, `w W b B e E ge gE`, `0 ^ $`, `f F t T ; ,`, `%`, `gg G`, numeric counts (`3w`, `2dw`)
- **Operators:** `d`, `c`, `y`, `gu`, `gU`, `g~`, plus `D`, `C`, `Y`, `x`, `X`, `s`, `S`, `~`, `J`, `p`, `P`, `u`, `Ctrl+R`, `.`
- **Text objects** (work in both Operator-Pending and Visual modes):
  - Words: `iw`, `aw`, `iW`, `aW`
  - Quotes: `i"`, `a"`, `i'`, `a'`, ``i` ``, ``a` ``
  - Brackets: `i(`, `a(`, `ib`, `ab`, `i[`, `a[`, `i{`, `a{`, `iB`, `aB`, `i<`, `a<`
- **Surround** (`mini.surround` style):
  - `sa<motion/textobj><char>` (e.g., `saiw"`, `saiw)`, `saiw(`, `sa_"`) — add surrounding (`(` adds spaces, `)` is tight)
  - Visual `sa<char>` (e.g., `viwsa"`, `v$sa'`) — surround visual selection
  - `sd<char>` (e.g., `sd"`, `sd(`) — delete surrounding
  - `sr<old><new>` (e.g., `sr"'`, `sr(]`) — replace surrounding
  - `sf<char>` / `sF<char>` — jump to right / left surrounding delimiter

## Build & Test

```powershell
dotnet build src\PSVim\PSVim.csproj -c Release
dotnet run --project tests\PSVim.Tests\PSVim.Tests.csproj -c Release
```

`./package.ps1` builds, tests and zips the module into `dist\`. Releases come from pushing a `v<ModuleVersion>` tag, which runs the same script in GitHub Actions and attaches the zip and its SHA-256.

```powershell
./package.ps1
```

## Install / Load in PowerShell 7

### Inside AIODev (bundled)

AIODev prepends its bundled `modules\` directory to `PSModulePath`, so no cloning or hardcoded path is needed—just add to your `$PROFILE`:

```powershell
Import-Module PSVim
Enable-PSVim -NoCursorShape -DisableBell
```

### Standalone (any terminal)

Clone and build (`dotnet build src\PSVim\PSVim.csproj -c Release`), or extract a GitHub Release zip into `$HOME\Documents\PowerShell\Modules\PSVim\`, then add to your `$PROFILE`:

```powershell
Import-Module PSVim
Enable-PSVim -NoCursorShape -DisableBell
```

### Options

- `-NoCursorShape`: Keep your terminal's own cursor style (do not override with bar/block/underline).
- `-ModeIndicator <Osc|Title|Both|None>`: Report active mode (`INSERT` / `NORMAL` / `VISUAL` / `V-LINE`). Defaults to `Osc` (emits OSC 7502 for AIODev's native mode badge; safely ignored by other terminals).
- `-OnModeChange { param($mode) ... }`: Optional callback invoked on every mode transition (`Insert`, `Normal`, `Visual`, `VisualLine`).
- `-DisableBell`: Silences PSReadLine's terminal bell (`Set-PSReadLineOption -BellStyle None`).
- `-NoClipboardSync`: Keep yank/paste internal to PSVim without touching the system clipboard.

To temporarily disable it:

```powershell
Disable-PSVim
```
