# Builds dist\HeftSetup.exe. Needs the .NET 10 SDK and Inno Setup 6:
#   winget install Microsoft.DotNet.SDK.10
#   winget install JRSoftware.InnoSetup
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$version = ([xml](Get-Content Heft\Heft.csproj)).Project.PropertyGroup.Version
$iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found.' }
if (Test-Path dist) { Remove-Item dist -Recurse -Force }
dotnet publish Heft\Heft.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -p:DebugType=none -o dist\app --nologo -v quiet
if ($LASTEXITCODE) { throw 'The app did not build.' }
& $iscc /Qp "/DAppVersion=$version" installer\Heft.iss
if ($LASTEXITCODE) { throw 'The installer did not build.' }
Get-Item dist\HeftSetup.exe
