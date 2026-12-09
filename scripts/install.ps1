<#
.SYNOPSIS
  Registers the Renga MCP server in Claude Code and/or Claude Desktop.
.DESCRIPTION
  No Renga plugin is installed: the server connects to a running Renga through its official
  COM API (Running Object Table). Run scripts\build.ps1 first.

  By default the server is READ-ONLY. Use -AllowWrites to enable tools that change the model.
.PARAMETER ClaudeCode
  Register with Claude Code (uses the 'claude mcp add' CLI).
.PARAMETER ClaudeDesktop
  Add the server to claude_desktop_config.json (a backup is created). Both the classic location
  (%APPDATA%\Claude) and the Microsoft Store build (%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude)
  are detected.
.PARAMETER DesktopConfigPath
  Explicit path to claude_desktop_config.json (Claude Desktop: Settings > Developer > Edit Config shows it).
.PARAMETER AllowWrites
  Enable model-changing tools (RENGA_MCP_ALLOW_WRITES=1).
.PARAMETER ExportDir
  Absolute directory for file exports (RENGA_MCP_EXPORT_DIR). Without it, exports are inline only.
.PARAMETER RulesDir
  Absolute directory with audit rule files (RENGA_MCP_RULES_DIR).
.PARAMETER IfcMappingDir
  Absolute directory with Renga IFC mapping files used by renga_export_ifc (RENGA_MCP_IFC_MAPPING_DIR).
  IFC export itself also needs -ExportDir.
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\install.ps1 -ClaudeDesktop
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\install.ps1 -ClaudeCode -AllowWrites -ExportDir "C:\RengaExports"
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\install.ps1 -ClaudeDesktop -ExportDir "C:\RengaExports" -IfcMappingDir "C:\RengaIfcMapping"
#>
[CmdletBinding()]
param(
    [switch]$ClaudeCode,
    [switch]$ClaudeDesktop,
    [switch]$AllowWrites,
    [string]$ExportDir,
    [string]$RulesDir,
    [string]$IfcMappingDir,
    [string]$DesktopConfigPath,
    [ValidateSet("user", "local", "project")]
    [string]$Scope = "user",
    [string]$Name = "renga"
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
$Root = Split-Path -Parent $PSScriptRoot
# Local build (scripts\build.ps1) first, then the prebuilt package in .\release.
$ServerEntry = @("server\dist\index.js", "release\server\renga-mcp-server.mjs") | ForEach-Object { Join-Path $Root $_ } | Where-Object { Test-Path $_ } | Select-Object -First 1
$BridgeExe = @("bridge\bin\RengaMcp.Bridge.exe", "bridge\bin\RengaMcp.Bridge.dll", "release\bridge\RengaMcp.Bridge.dll") | ForEach-Object { Join-Path $Root $_ } | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $ServerEntry) { throw "Server not found: run scripts\build.ps1 (or keep the prebuilt release folder)." }
if (-not $BridgeExe) { throw "Bridge not found: run scripts\build.ps1 (or keep the prebuilt release folder)." }
Write-Host "Server: $ServerEntry"
Write-Host "Bridge: $BridgeExe"
if ($BridgeExe.EndsWith(".dll") -and -not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "The bridge DLL needs the 'dotnet' host (.NET 8 runtime) in PATH: https://dotnet.microsoft.com/download/dotnet/8.0"
}
$node = (Get-Command node -ErrorAction Stop).Source

foreach ($dir in @($ExportDir, $RulesDir, $IfcMappingDir)) {
    if ($dir -and -not [System.IO.Path]::IsPathRooted($dir)) { throw "Directory paths must be absolute: $dir" }
}

$envVars = [ordered]@{ RENGA_MCP_BRIDGE_PATH = $BridgeExe }
if ($AllowWrites) { $envVars["RENGA_MCP_ALLOW_WRITES"] = "1" }
if ($ExportDir) { New-Item -ItemType Directory -Force -Path $ExportDir | Out-Null; $envVars["RENGA_MCP_EXPORT_DIR"] = $ExportDir }
if ($RulesDir) { $envVars["RENGA_MCP_RULES_DIR"] = $RulesDir }
if ($IfcMappingDir) {
    if (-not (Test-Path $IfcMappingDir -PathType Container)) { throw "IFC mapping directory not found: $IfcMappingDir" }
    $envVars["RENGA_MCP_IFC_MAPPING_DIR"] = $IfcMappingDir
}

if (-not $ClaudeCode -and -not $ClaudeDesktop) {
    $ClaudeCode = [bool](Get-Command claude -ErrorAction SilentlyContinue)
    $ClaudeDesktop = (Test-Path (Join-Path $env:APPDATA "Claude")) -or @(Get-ChildItem (Join-Path $env:LOCALAPPDATA "Packages") -Directory -Filter "Claude_*" -ErrorAction SilentlyContinue).Count -gt 0
    if (-not $ClaudeCode -and -not $ClaudeDesktop) {
        throw "Neither the Claude Code CLI nor a Claude Desktop configuration folder was found. Use -ClaudeCode or -ClaudeDesktop explicitly."
    }
}

if ($ClaudeCode) {
    if (-not (Get-Command claude -ErrorAction SilentlyContinue)) { throw "The 'claude' CLI was not found in PATH." }
    Write-Host "==> Registering '$Name' in Claude Code (scope: $Scope)" -ForegroundColor Cyan
    & claude mcp remove $Name --scope $Scope 2>$null | Out-Null
    $cliArgs = @("mcp", "add", "--scope", $Scope)
    foreach ($key in $envVars.Keys) { $cliArgs += @("-e", "$key=$($envVars[$key])") }
    # --transport separates the -e pairs from the server name (see Claude Code MCP docs).
    $cliArgs += @("--transport", "stdio", $Name, "--", $node, $ServerEntry)
    & claude @cliArgs
    if ($LASTEXITCODE -ne 0) { throw "claude mcp add failed (exit code $LASTEXITCODE)." }
    Write-Host "    Registered. Check with: claude mcp get $Name" -ForegroundColor Green
}

if ($ClaudeDesktop) {
  foreach ($configPath in (Get-ClaudeDesktopConfigPaths $DesktopConfigPath)) {
    $configDir = Split-Path -Parent $configPath
    Write-Host "==> Updating Claude Desktop configuration: $configPath" -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $configDir | Out-Null
    $config = [pscustomobject]@{}
    if (Test-Path $configPath) {
        $backup = "$configPath.bak-$(Get-Date -Format yyyyMMdd-HHmmss)"
        Copy-Item $configPath $backup
        Write-Host "    Backup: $backup"
        $text = [System.IO.File]::ReadAllText($configPath)
        if ($text.Trim().Length -gt 0) { $config = $text | ConvertFrom-Json }
    }
    if (-not ($config.PSObject.Properties.Name -contains "mcpServers")) {
        $config | Add-Member -NotePropertyName mcpServers -NotePropertyValue ([pscustomobject]@{})
    }
    $others = @($config.mcpServers.PSObject.Properties.Name | Where-Object { $_ -ne $Name })
    if ($others.Count -gt 0) { Write-Host "    Other servers kept: $($others -join ', ')" }
    $entry = [pscustomobject]@{ command = $node; args = @($ServerEntry); env = [pscustomobject]$envVars }
    if ($config.mcpServers.PSObject.Properties.Name -contains $Name) {
        $config.mcpServers.PSObject.Properties.Remove($Name)
    }
    $config.mcpServers | Add-Member -NotePropertyName $Name -NotePropertyValue $entry
    $json = $config | ConvertTo-Json -Depth 20
    # UTF-8 without BOM.
    [System.IO.File]::WriteAllText($configPath, $json, (New-Object System.Text.UTF8Encoding($false)))
  }
  Write-Host "    Done. Fully quit Claude Desktop (also from the system tray) and start it again." -ForegroundColor Green
  Write-Host "    If the server does not appear: Claude Desktop > Settings > Developer > Edit Config shows the file it reads;"
  Write-Host "    re-run with -DesktopConfigPath <that file>."
}

Write-Host ""
if ($AllowWrites) {
    Write-Host "Model editing is ENABLED. Changes are logged to %LOCALAPPDATA%\RengaMcp\changes.jsonl." -ForegroundColor Yellow
} else {
    Write-Host "The server is READ-ONLY. Re-run with -AllowWrites to enable model editing."
}
