<#
.SYNOPSIS
  Builds the Renga MCP server: the .NET bridge (RengaMcp.Bridge.exe) and the TypeScript MCP server.
.DESCRIPTION
  Requirements: .NET SDK 8 or newer, Node.js 20 or newer. No NuGet packages are needed for the bridge.
  Output:
    bridge\bin\RengaMcp.Bridge.exe   - bridge executable (framework-dependent, needs .NET 8 runtime)
    server\dist\index.js             - MCP server entry point
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\build.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -SkipTests
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$SkipBridge,
    [switch]$SkipServer,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot

function Write-Step([string]$Message) { Write-Host "==> $Message" -ForegroundColor Cyan }

function Assert-Tool([string]$Name, [string]$Hint) {
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "'$Name' was not found in PATH. $Hint"
    }
}

function Invoke-Checked([string]$What, [scriptblock]$Command) {
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$What failed (exit code $LASTEXITCODE)." }
}

if (-not $SkipBridge) {
    Assert-Tool "dotnet" "Install the .NET 8 SDK: https://dotnet.microsoft.com/download/dotnet/8.0"
    $sdks = (& dotnet --list-sdks) -join "`n"
    if ($sdks -notmatch "(?m)^(8|9|1\d)\.") {
        throw ".NET SDK 8 or newer is required (found: $sdks). Install it from https://dotnet.microsoft.com/download/dotnet/8.0"
    }

    Write-Step "Building the bridge ($Configuration)"
    Invoke-Checked "Bridge build" { dotnet publish "$Root\bridge\src\RengaMcp.Bridge\RengaMcp.Bridge.csproj" -c $Configuration -o "$Root\bridge\bin" --nologo }

    if (-not $SkipTests) {
        Write-Step "Running bridge unit tests (no Renga required)"
        Invoke-Checked "Bridge tests" { dotnet run --project "$Root\bridge\tests\RengaMcp.Bridge.Tests\RengaMcp.Bridge.Tests.csproj" -c $Configuration }
    }
}

if (-not $SkipServer) {
    Assert-Tool "node" "Install Node.js 20 LTS or newer: https://nodejs.org/"
    $nodeVersion = (& node --version).TrimStart("v")
    if ([int]($nodeVersion.Split(".")[0]) -lt 20) {
        throw "Node.js 20 or newer is required (found $nodeVersion)."
    }

    Push-Location "$Root\server"
    try {
        Write-Step "Installing server dependencies (npm ci)"
        if (Test-Path "package-lock.json") {
            Invoke-Checked "npm ci" { npm ci --no-audit --no-fund }
        } else {
            Invoke-Checked "npm install" { npm install --no-audit --no-fund }
        }

        Write-Step "Building the MCP server"
        Invoke-Checked "Server build" { npm run build }

        if (-not $SkipTests) {
            Write-Step "Running server tests (no Renga required)"
            Invoke-Checked "Server tests" { npm test }
        }
    } finally {
        Pop-Location
    }
}

Write-Host ""
Write-Host "Build completed." -ForegroundColor Green
Write-Host "  Bridge : $Root\bridge\bin\RengaMcp.Bridge.exe"
Write-Host "  Server : $Root\server\dist\index.js"
Write-Host "Next: scripts\diagnose.ps1 (environment check), then scripts\install.ps1 (register in Claude)."
