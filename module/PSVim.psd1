@{
    RootModule        = 'PSVim.psm1'
    ModuleVersion     = '0.2.0'
    GUID              = 'b6f5c92e-7b4d-4d62-9e5a-2e8d1a4c9f10'
    Author            = 'chale'
    Description       = 'A fast, C#-backed Vim modal editing layer for PowerShell 7 / PSReadLine with Visual mode, text objects, and surround.'
    PowerShellVersion = '7.0'
    RequiredModules   = @('PSReadLine')
    FunctionsToExport = @('Enable-PSVim', 'Disable-PSVim', 'Get-PSVimMode')
    CmdletsToExport   = @()
    VariablesToExport = @()
    AliasesToExport   = @()
}
