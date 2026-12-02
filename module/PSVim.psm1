#Requires -Version 7.0

$script:PSVimDll = Join-Path $PSScriptRoot 'PSVim.dll'
if (-not (Test-Path $script:PSVimDll)) {
    $devDll = Join-Path $PSScriptRoot '..\src\PSVim\bin\Release\net8.0\PSVim.dll'
    if (Test-Path $devDll) {
        $script:PSVimDll = $devDll
    } else {
        $devDll = Join-Path $PSScriptRoot '..\src\PSVim\bin\Debug\net8.0\PSVim.dll'
        if (Test-Path $devDll) {
            $script:PSVimDll = $devDll
        }
    }
}

if (-not (Test-Path $script:PSVimDll)) {
    throw "PSVim.dll not found. Build the project first with 'dotnet build -c Release'."
}

if (-not ('PSVim.PSVimRuntime' -as [type])) {
    # Load from memory bytes so running PowerShell sessions do not lock PSVim.dll on disk
    [void][System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($script:PSVimDll))
}

function Get-PSVimCommandChords {
    $chords = [System.Collections.Generic.List[string]]::new()

    # Letters a-z and A-Z
    foreach ($code in 97..122) {
        $lower = [char]$code
        $upper = [char]($code - 32)
        $chords.Add($lower.ToString())
        $chords.Add($upper.ToString())
    }

    # Digits 0-9
    foreach ($d in 0..9) {
        $chords.Add($d.ToString())
    }

    # Printable punctuation & symbols
    $symbols = @(
        'Spacebar', '!', '"', '#', '$', '%', '&', "'", '(', ')', '*', '+', ',', '-', '.', '/',
        ':', ';', '<', '=', '>', '?', '@', '[', '\', ']', '^', '_', '`', '{', '|', '}', '~'
    )
    foreach ($s in $symbols) {
        $chords.Add($s)
    }

    # Control & navigation keys
    foreach ($special in @(
        'Escape', 'Ctrl+[', 'Ctrl+r', 'Ctrl+c',
        'Enter', 'Backspace', 'Delete',
        'LeftArrow', 'RightArrow', 'UpArrow', 'DownArrow', 'Home', 'End'
    )) {
        $chords.Add($special)
    }

    return $chords.ToArray()
}

$script:CursorShapeEnabled = $true

function Enable-PSVim {
    [CmdletBinding()]
    param(
        [switch]$NoCursorShape,
        [switch]$NoClipboardSync,
        [switch]$DisableBell,
        [ValidateSet('Osc', 'Title', 'Both', 'None')]
        [string]$ModeIndicator = 'Osc',
        [scriptblock]$OnModeChange
    )

    Import-Module PSReadLine -ErrorAction Stop

    Set-PSReadLineOption -EditMode Vi
    if ($DisableBell) {
        Set-PSReadLineOption -BellStyle None
    }

    $script:CursorShapeEnabled = -not $NoCursorShape
    $indicatorEnum = [PSVim.ModeIndicatorStyle]::$ModeIndicator
    $callback = $null
    if ($OnModeChange) {
        $sb = $OnModeChange
        $callback = [System.Action[PSVim.VimMode]]{ param($m) & $sb $m }
    }

    [PSVim.PSVimRuntime]::Initialize($script:CursorShapeEnabled, (-not $NoClipboardSync), $indicatorEnum, $callback)

    # Bind Insert -> Normal transition
    $insertEscHandler = {
        param($key, $arg)
        [PSVim.PSVimRuntime]::HandleInsertEscape($key, $arg)
    }
    Set-PSReadLineKeyHandler -ViMode Insert -Chord 'Escape' -BriefDescription 'PSVimNormal' -ScriptBlock $insertEscHandler
    Set-PSReadLineKeyHandler -ViMode Insert -Chord 'Ctrl+[' -BriefDescription 'PSVimNormal' -ScriptBlock $insertEscHandler

    # Ctrl+W deletes the word before the cursor (readline / PSReadLine style)
    Set-PSReadLineKeyHandler -ViMode Insert -Chord 'Ctrl+w' -BriefDescription 'PSVimDeleteWord' -ScriptBlock {
        param($key, $arg)
        [PSVim.PSVimRuntime]::HandleInsertDeleteWord($key, $arg)
    }

    # Reset cursor/mode and clear badge when submitting or canceling from Insert mode
    Set-PSReadLineKeyHandler -ViMode Insert -Chord 'Enter' -BriefDescription 'PSVimAcceptLine' -ScriptBlock {
        param($key, $arg)
        [PSVim.PSVimRuntime]::HandlePromptReset()
        [Microsoft.PowerShell.PSConsoleReadLine]::AcceptLine($key, $arg)
    }
    Set-PSReadLineKeyHandler -ViMode Insert -Chord 'Ctrl+c' -BriefDescription 'PSVimCancelLine' -ScriptBlock {
        param($key, $arg)
        [PSVim.PSVimRuntime]::HandlePromptReset()
        [Microsoft.PowerShell.PSConsoleReadLine]::CancelLine($key, $arg)
    }

    # Remove built-in Vi Command-mode multi-key chords (e.g. <d,w>, <c,h>, <y,y>)
    # so single-key PSVim dispatch handles d/c/y/g/f/t without chord conflicts.
    $existingMultiChords = Get-PSReadLineKeyHandler -Bound |
        Where-Object { $_.Key -like '<*,*>' } |
        ForEach-Object { $_.Key.Trim('<', '>') } |
        Select-Object -Unique

    foreach ($mc in $existingMultiChords) {
        try {
            Remove-PSReadLineKeyHandler -ViMode Command -Chord $mc -ErrorAction SilentlyContinue
        } catch {
            Write-Verbose "PSVim: could not remove chord '$mc': $_"
        }
    }

    # Bind all Command-mode keys to the C# VimEngine dispatcher
    $commandHandler = {
        param($key, $arg)
        [PSVim.PSVimRuntime]::HandleCommandKey($key, $arg)
    }

    foreach ($chord in (Get-PSVimCommandChords)) {
        try {
            Set-PSReadLineKeyHandler -ViMode Command -Chord $chord `
                -BriefDescription 'PSVimDispatch' `
                -LongDescription 'PSVim command mode dispatcher' `
                -ScriptBlock $commandHandler
        } catch {
            Write-Verbose "PSVim: skipped unsupported chord '$chord': $_"
        }
    }

    # Start with bar cursor in Insert mode
    if (-not $NoCursorShape) {
        [Console]::Write("`e[6 q")
    }
}

function Disable-PSVim {
    [CmdletBinding()]
    param(
        [ValidateSet('Windows', 'Emacs', 'Vi')]
        [string]$RestoreEditMode = 'Windows'
    )

    Set-PSReadLineOption -EditMode $RestoreEditMode
    [PSVim.PSVimRuntime]::Shutdown()
    if ($script:CursorShapeEnabled) {
        [Console]::Write("`e[0 q")
    }
}

function Get-PSVimMode {
    [CmdletBinding()]
    param()
    [PSVim.PSVimRuntime]::CurrentMode
}

Export-ModuleMember -Function Enable-PSVim, Disable-PSVim, Get-PSVimMode
