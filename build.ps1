# Baut LokalDesk als einzelne .exe nach .\publish\LokalDesk.exe
# Aufruf:  .\build.ps1            (mit Tests)
#          .\build.ps1 -SkipTests

param([switch]$SkipTests)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not $SkipTests) {
    dotnet test tests\LokalDesk.Tests\LokalDesk.Tests.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Die Tests sind fehlgeschlagen. Es wird nichts veröffentlicht.' }
}

dotnet publish src\LokalDesk\LokalDesk.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -o publish --nologo
if ($LASTEXITCODE -ne 0) { throw 'Das Veröffentlichen ist fehlgeschlagen.' }

Get-Item publish\LokalDesk.exe | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
