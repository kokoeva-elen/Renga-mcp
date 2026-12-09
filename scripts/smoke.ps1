<#
.SYNOPSIS
  Smoke test against a real Renga (read-only).
.DESCRIPTION
  1. Bridge smoke (RengaMcp.Bridge.exe --smoke): connect -> status -> project info -> elements ->
     properties/parameters/quantities of one element -> unit probe (WallHeight vs NominalHeight).
     With -Launch, Renga is started through COM (documented local-server mode) and, with -Project,
     the given project is opened.
  2. MCP smoke (node server\scripts\smoke.mjs): the same steps through the MCP protocol.
  Reports are written to the current directory. The model is never changed.
.EXAMPLE
  # Renga is already running with a project open:
  powershell -ExecutionPolicy Bypass -File scripts\smoke.ps1
.EXAMPLE
  # Start Renga, open a project, run both smoke tests, leave Renga open:
  powershell -ExecutionPolicy Bypass -File scripts\smoke.ps1 -Launch -Project "C:\Projects\Test.rnp"
#>
[CmdletBinding()]
param(
    [switch]$Launch,
    [string]$Project,
    [switch]$BridgeOnly
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$bridgeExe = @("bridge\bin\RengaMcp.Bridge.exe", "bridge\bin\RengaMcp.Bridge.dll", "release\bridge\RengaMcp.Bridge.dll") | ForEach-Object { Join-Path $Root $_ } | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $bridgeExe) { throw "Bridge not found. Run scripts\build.ps1 first (or keep the prebuilt release folder)." }

$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$bridgeReport = Join-Path (Get-Location) "smoke-bridge-$stamp.jsonl"
$bridgeArgs = @("--smoke")
if ($Launch) { $bridgeArgs += @("--launch", "--keep-open") }
if ($Project) { $bridgeArgs += @("--project", $Project) }

Write-Host "==> Bridge smoke test" -ForegroundColor Cyan
if ($bridgeExe.EndsWith(".dll")) {
    & dotnet $bridgeExe @bridgeArgs | Tee-Object -FilePath $bridgeReport
} else {
    & $bridgeExe @bridgeArgs | Tee-Object -FilePath $bridgeReport
}
$bridgeExit = $LASTEXITCODE
Write-Host "Bridge smoke exit code: $bridgeExit (report: $bridgeReport)"

$mcpExit = 0
if (-not $BridgeOnly) {
    Write-Host "==> MCP smoke test" -ForegroundColor Cyan
    Push-Location (Get-Location)
    try {
        # Source script when server dependencies are installed, otherwise the prebuilt bundle.
        $smokeScript = Join-Path $Root "server\scripts\smoke.mjs"
        if (-not (Test-Path (Join-Path $Root "server\node_modules\@modelcontextprotocol"))) {
            $smokeScript = Join-Path $Root "release\server\renga-mcp-smoke.mjs"
        }
        & node $smokeScript --report (Join-Path (Get-Location) "smoke-mcp-$stamp.json")
        $mcpExit = $LASTEXITCODE
    } finally {
        Pop-Location
    }
}

if ($bridgeExit -eq 0 -and $mcpExit -eq 0) {
    Write-Host "Smoke tests passed." -ForegroundColor Green
    exit 0
}
Write-Host "Smoke tests failed (bridge: $bridgeExit, mcp: $mcpExit)." -ForegroundColor Red
exit 1
