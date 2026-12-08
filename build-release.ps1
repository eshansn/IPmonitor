param([switch]$CleanBuildArtifacts, [string]$OutputFolder = 'release')

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path -LiteralPath $PSScriptRoot).Path
if ($OutputFolder -cnotmatch '^release(?:-[0-9]+(?:\.[0-9]+)*)?$') {
    throw 'The output folder must be release or a versioned release folder.'
}
$releasePath = [IO.Path]::GetFullPath((Join-Path $projectRoot $OutputFolder))
$expectedReleasePath = Join-Path $projectRoot $OutputFolder
if ($releasePath -ne $expectedReleasePath -or -not $releasePath.StartsWith($projectRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The release output path is outside the project.'
}

$innoCandidates = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe'
)
$innoCompiler = $innoCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $innoCompiler) {
    $innoCommand = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($innoCommand) { $innoCompiler = $innoCommand.Source }
}
if (-not $innoCompiler) { throw 'Inno Setup 6 is required. Install JRSoftware.InnoSetup with winget.' }

if (Test-Path -LiteralPath $releasePath) {
    Remove-Item -LiteralPath $releasePath -Recurse -Force
}
New-Item -ItemType Directory -Path $releasePath | Out-Null

& dotnet publish (Join-Path $projectRoot 'IPPingMonitor.Desktop\IPPingMonitor.Desktop.csproj') `
    -c Release -r win-x64 --self-contained true -o $releasePath `
    /p:PublishSingleFile=true /p:DebugType=None
if ($LASTEXITCODE -ne 0) { throw 'Publishing the application failed.' }

& $innoCompiler "/DOutputFolder=..\$OutputFolder" (Join-Path $projectRoot 'installer\IP-Ping-Monitor.iss')
if ($LASTEXITCODE -ne 0) { throw 'Building the installer failed.' }

if ($CleanBuildArtifacts) {
    foreach ($projectName in @('IPPingMonitor.Core', 'IPPingMonitor.Desktop', 'IPPingMonitor.Tests')) {
        foreach ($folderName in @('bin', 'bin_tests', 'obj')) {
            $target = [IO.Path]::GetFullPath((Join-Path $projectRoot "$projectName\$folderName"))
            $expected = Join-Path (Join-Path $projectRoot $projectName) $folderName
            if ($target -ne $expected -or -not $target.StartsWith($projectRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Refusing to remove unexpected path: $target"
            }
            if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
        }
    }
}

Write-Host "Release ready: $releasePath"
