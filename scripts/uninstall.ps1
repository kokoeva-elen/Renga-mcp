<#
.SYNOPSIS
  Removes the Renga MCP server registration from Claude Code and/or Claude Desktop.
.DESCRIPTION
  Nothing was installed into Renga, so Renga itself is not touched. Built files stay in place;
  delete the project folder to remove them. Use -RemoveJournal to delete the change journal.
#>
[CmdletBinding()]
param(
    [switch]$ClaudeCode,
    [switch]$ClaudeDesktop,
    [ValidateSet("user", "local", "project")]
    [string]$Scope = "user",
    [string]$Name = "renga",
    [switch]$RemoveJournal
)

$ErrorActionPreference = "Stop"

# Claude Desktop keeps its configuration in %APPDATA%\Claude for the classic installer, but the
# Microsoft Store (MSIX) build redirects it to %LOCALAPPDATA%\Packages\Claude_<id>\LocalCache\Roaming\Claude.
function Get-ClaudeDesktopConfigPaths([string]$Explicit, [switch]$ExistingOnly) {
    if ($Explicit) { return @($Explicit) }
    $paths = @()
    $packages = Join-Path $env:LOCALAPPDATA "Packages"
    if (Test-Path $packages) {
        foreach ($pkg in @(Get-ChildItem $packages -Directory -Filter "Claude_*" -ErrorAction SilentlyContinue)) {
            $paths += Join-Path $pkg.FullName "LocalCache\Roaming\Claude\claude_desktop_config.json"
        }
    }
    $classic = Join-Path $env:APPDATA "Claude\claude_desktop_config.json"
    if ($paths.Count -eq 0 -or (Test-Path $classic)) { $paths += $classic }
    if ($ExistingOnly) { $paths = @($paths | Where-Object { Test-Path $_ }) }
    return $paths
}
# Windows PowerShell 5.1: without this, ConvertTo-Json may write arrays as {"value":[...],"Count":n}.
Remove-TypeData System.Array -ErrorAction SilentlyContinue
if (-not $ClaudeCode -and -not $ClaudeDesktop) { $ClaudeCode = $true; $ClaudeDesktop = $true }

if ($ClaudeCode -and (Get-Command claude -ErrorAction SilentlyContinue)) {
    Write-Host "==> Removing '$Name' from Claude Code (scope: $Scope)" -ForegroundColor Cyan
    & claude mcp remove $Name --scope $Scope
    if ($LASTEXITCODE -ne 0) { Write-Warning "claude mcp remove returned $LASTEXITCODE (the server may not have been registered in this scope)." }
}

if ($ClaudeDesktop) {
    foreach ($configPath in (Get-ClaudeDesktopConfigPaths "" -ExistingOnly)) {
        $config = [System.IO.File]::ReadAllText($configPath) | ConvertFrom-Json
        if ($config.mcpServers -and ($config.mcpServers.PSObject.Properties.Name -contains $Name)) {
            $backup = "$configPath.bak-$(Get-Date -Format yyyyMMdd-HHmmss)"
            Copy-Item $configPath $backup
            $config.mcpServers.PSObject.Properties.Remove($Name)
            [System.IO.File]::WriteAllText($configPath, ($config | ConvertTo-Json -Depth 20), (New-Object System.Text.UTF8Encoding($false)))
            Write-Host "==> Removed '$Name' from $configPath (backup: $backup). Restart Claude Desktop." -ForegroundColor Cyan
        } else {
            Write-Host "Claude Desktop ($configPath): '$Name' is not configured."
        }
    }
}

if ($RemoveJournal) {
    $journalDir = Join-Path $env:LOCALAPPDATA "RengaMcp"
    if (Test-Path $journalDir) {
        Remove-Item -Recurse -Force $journalDir
        Write-Host "Removed $journalDir"
    }
}
