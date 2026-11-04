param(
    [string]$DotNetPath,
    [switch]$SkipDesktopSmoke
)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $DotNetPath) {
    $installed = Get-Command dotnet -ErrorAction SilentlyContinue
    $localSdk = Join-Path $env:LOCALAPPDATA 'FluentSendBuildTools\dotnet\dotnet.exe'
    if ($installed) { $DotNetPath = $installed.Source }
    elseif (Test-Path -LiteralPath $localSdk) { $DotNetPath = $localSdk }
    else { throw 'Install .NET SDK 10.0.403 or pass -DotNetPath with the path to a compatible dotnet.exe.' }
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_NOLOGO = '1'
function Invoke-DotNet {
    param([string[]]$Arguments)
    & $DotNetPath @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet command failed with exit code $LASTEXITCODE" }
}
Push-Location $repoRoot
try {
    Invoke-DotNet -Arguments @('build', 'FluentSend.Windows.slnx', '-c', 'Release', '--verbosity', 'minimal')
    Invoke-DotNet -Arguments @('test', 'tests/FluentSend.Core.Tests/FluentSend.Core.Tests.csproj', '-c', 'Release', '--no-build', '--verbosity', 'minimal')
    if (-not $SkipDesktopSmoke) {
        Invoke-DotNet -Arguments @('run', '--project', 'tests/FluentSend.Desktop.SmokeTests', '-c', 'Release', '--no-build', '--', 'artifacts/screenshots')
    }
    # Local build only: this command does not deploy, publish, package an installer or contact an application backend.
    Invoke-DotNet -Arguments @('build', 'src/FluentSend.Desktop/FluentSend.Desktop.csproj', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-o', 'artifacts/local-win-x64', '--verbosity', 'minimal')
    Write-Host "Local executable: $(Join-Path $repoRoot 'artifacts\local-win-x64\FluentSend.exe')"
}
finally { Pop-Location }
