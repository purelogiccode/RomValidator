[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Rid,
    [Parameter(Mandatory)] [string] $Arch,
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $PublishDirectory,
    [Parameter(Mandatory)] [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'

$scriptDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Resolve-Path (Join-Path $scriptDirectory '..\..')
$issPath = Join-Path $repoRoot 'installer\windows\RomValidator.iss'

$isccCandidates = [System.Collections.Generic.List[string]]::new()
if (${env:ProgramFiles(x86)}) {
    $isccCandidates.Add((Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'))
}
if ($env:ProgramFiles) {
    $isccCandidates.Add((Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'))
}
$isccCommand = Get-Command iscc -ErrorAction SilentlyContinue
if ($isccCommand) {
    $isccCandidates.Add($isccCommand.Source)
}

$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    throw 'Inno Setup 6 (ISCC.exe) was not found.'
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

& $iscc `
    "/DMyAppVersion=$Version" `
    "/DMyArch=$Arch" `
    "/DSourceDir=$PublishDirectory" `
    "/O$OutputDirectory" `
    $issPath
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compilation failed for $Rid with exit code $LASTEXITCODE."
}

$expected = Join-Path $OutputDirectory "release_${Version}_win-${Arch}.Setup.exe"
if (-not (Test-Path $expected)) {
    throw "Expected installer was not created: $expected"
}
