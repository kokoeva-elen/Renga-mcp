<#
.SYNOPSIS
  Checks the environment of the Renga MCP server and prints a report.
.DESCRIPTION
  Checks: Windows, .NET runtime/SDK, Node.js, Renga installation and COM registration,
  running Renga instances, built bridge and server, COM self-test of the bridge, Claude configuration.
  Does not change anything.
#>
[CmdletBinding()]
param([string]$Name = "renga")

$ErrorActionPreference = "Continue"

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
$Root = Split-Path -Parent $PSScriptRoot
$problems = 0

function Show([string]$Label, [bool]$Ok, [string]$Detail) {
    $mark = "OK  "
    $color = "Green"
    if (-not $Ok) { $mark = "FAIL"; $color = "Red"; $script:problems++ }
    Write-Host ("[{0}] {1}: {2}" -f $mark, $Label, $Detail) -ForegroundColor $color
}

function Info([string]$Label, [string]$Detail) { Write-Host ("[INFO] {0}: {1}" -f $Label, $Detail) }

Write-Host "Renga MCP diagnostics ($(Get-Date -Format s))" -ForegroundColor Cyan
Info "Windows" ([System.Environment]::OSVersion.VersionString)
Info "PowerShell" $PSVersionTable.PSVersion.ToString()

# .NET
$runtimes = ""
if (Get-Command dotnet -ErrorAction SilentlyContinue) { $runtimes = (& dotnet --list-runtimes) -join "; " }
Show ".NET 8+ runtime (Microsoft.NETCore.App)" ($runtimes -match "Microsoft\.NETCore\.App (8|9|1\d)\.") $runtimes
$sdks = ""
if (Get-Command dotnet -ErrorAction SilentlyContinue) { $sdks = (& dotnet --list-sdks) -join "; " }
Info ".NET SDKs (needed only to build)" $sdks

# Node
$nodeVersion = ""
if (Get-Command node -ErrorAction SilentlyContinue) { $nodeVersion = (& node --version) }
Show "Node.js 20+" ($nodeVersion -match "^v(2\d|[3-9]\d)\.") $nodeVersion

# Renga installation (registry keys documented in "Implementing a plugin")
$keys = @{
    "Renga Professional" = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{AD5DA106-F1CF-453A-9E44-510164E2F932}";
    "Renga Standard"     = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{5129DC7E-FC1E-45DD-B9C9-82940798C85E}"
}
$found = $false
foreach ($product in $keys.Keys) {
    $item = Get-ItemProperty -Path $keys[$product] -ErrorAction SilentlyContinue
    if ($item) {
        $found = $true
        Info $product ("version {0}, {1}" -f $item.DisplayVersion, $item.InstallLocation)
    }
}
Show "Renga installed" $found "registry uninstall keys"

$clsid = (Get-ItemProperty -Path "Registry::HKEY_CLASSES_ROOT\Renga.Application.1\CLSID" -ErrorAction SilentlyContinue).'(default)'
Show "COM ProgID Renga.Application.1 registered" ([bool]$clsid) "$clsid"

$processes = @(Get-Process -Name Renga -ErrorAction SilentlyContinue)
Info "Running Renga processes" ((@($processes | ForEach-Object { "pid $($_.Id)" }) -join ", ") + $(if ($processes.Count -eq 0) { "none (start Renga and open a project to use the tools)" } else { "" }))

# Builds
$bridgeExe = @("bridge\bin\RengaMcp.Bridge.exe", "bridge\bin\RengaMcp.Bridge.dll", "release\bridge\RengaMcp.Bridge.dll") | ForEach-Object { Join-Path $Root $_ } | Where-Object { Test-Path $_ } | Select-Object -First 1
$serverEntry = @("server\dist\index.js", "release\server\renga-mcp-server.mjs") | ForEach-Object { Join-Path $Root $_ } | Where-Object { Test-Path $_ } | Select-Object -First 1
Show "Bridge available (built or prebuilt)" ([bool]$bridgeExe) "$bridgeExe"
Show "Server available (built or prebuilt)" ([bool]$serverEntry) "$serverEntry"

if ($bridgeExe) {
    Write-Host "--- Bridge COM self-test ---" -ForegroundColor Cyan
    if ($bridgeExe.EndsWith(".dll")) { $output = & dotnet $bridgeExe --selftest 2>$null } else { $output = & $bridgeExe --selftest 2>$null }
    $selfTestExit = $LASTEXITCODE
    $output | ForEach-Object { Write-Host "    $_" }
    Show "Bridge COM self-test" ($selfTestExit -eq 0) "exit code $selfTestExit"
}

# Claude configuration
foreach ($desktopConfig in (Get-ClaudeDesktopConfigPaths "" -ExistingOnly)) {
    $servers = @(([System.IO.File]::ReadAllText($desktopConfig) | ConvertFrom-Json).mcpServers.PSObject.Properties.Name)
    Info "Claude Desktop config" ("{0} (servers: {1}; '{2}' configured: {3})" -f $desktopConfig, ($servers -join ", "), $Name, ($servers -contains $Name))
    Info "Claude Desktop MCP logs" (Join-Path (Split-Path -Parent $desktopConfig) "logs")
}
if (Get-Command claude -ErrorAction SilentlyContinue) {
    $get = & claude mcp get $Name 2>&1
    Info "Claude Code" (($get | Select-Object -First 3) -join " | ")
}
$journal = Join-Path $env:LOCALAPPDATA "RengaMcp\changes.jsonl"
Info "Change journal" ("{0} (exists: {1})" -f $journal, (Test-Path $journal))
Info "Renga application log" (Join-Path $env:LOCALAPPDATA "Renga Software\Renga\AecApp.log")

Write-Host ""
if ($problems -eq 0) { Write-Host "No problems found." -ForegroundColor Green } else { Write-Host "$problems problem(s) found. See docs\troubleshooting.md." -ForegroundColor Yellow }
exit $problems
