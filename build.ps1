param([string]$LoaderArchive, [switch]$TestBuild)
$ErrorActionPreference='Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
New-Item -ItemType Directory -Force -Path local,release|Out-Null
if(!$LoaderArchive){$LoaderArchive=Join-Path $PSScriptRoot 'local\UE4SS_v4.0.0.zip'}
if(!(Test-Path -LiteralPath $LoaderArchive)){
    Invoke-WebRequest 'https://github.com/UE4SS-RE/RE-UE4SS/releases/download/v4.0.0/UE4SS_v4.0.0.zip' -OutFile $LoaderArchive
}
if((Get-FileHash -LiteralPath $LoaderArchive).Hash -ne '251ad0d1381a241750e036f5918cbf2b5d7ec58ebc608cb2dd09d459d0c81e45'){throw 'Unexpected UE4SS archive hash'}
$extracted=Join-Path $PSScriptRoot 'local\loader'
Expand-Archive -LiteralPath $LoaderArchive -DestinationPath $extracted -Force
if((Get-FileHash -LiteralPath "$extracted\ue4ss\UE4SS.dll").Hash -ne '3843D81A8280096B0DE3C750EEBF15507E374C250DC551CBF07E7BE7ACC1E2BA'){throw 'Wrong DLL'}
$scripts = @('src\widgets.lua', 'src\progression.lua', 'src\main.lua')
$mod = ($scripts | ForEach-Object { Get-Content -LiteralPath $_ -Raw -Encoding utf8 }) -join [Environment]::NewLine
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'local\mod.lua'), $mod)
$resources=@(
    '/resource:local\loader\dwmapi.dll,proxy',
    '/resource:local\loader\ue4ss\UE4SS.dll,loader',
    '/resource:local\loader\ue4ss\LICENSE,license',
    '/resource:local\loader\ue4ss\UE4SS-settings.ini,settings',
    '/resource:local\loader\ue4ss\UE4SS_SDK_Backends\UE4SS.json,backend',
    '/resource:src\mods.txt,enabled',
    '/resource:local\mod.lua,duel',
    '/resource:src\build27263398.txt,manifest27263398',
    '/resource:src\build27430232.txt,manifest27430232'
)
$cs="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$sources=Get-ChildItem -LiteralPath src -File -Filter *.cs |Select-Object -ExpandProperty FullName
if($TestBuild) {
    & $cs /nologo /codepage:65001 /r:Microsoft.CSharp.dll /r:System.Runtime.Serialization.dll /warnaserror /platform:x64 /target:exe /main:InstallChecks /out:local\InstallChecks.exe /optimize+ @resources @sources tests\InstallChecks.cs
} else {
    & $cs /nologo /codepage:65001 /r:Microsoft.CSharp.dll /r:System.Runtime.Serialization.dll /warnaserror /platform:x64 /target:winexe /out:release\PGST-Native.exe /optimize+ @resources @sources
}
if($LASTEXITCODE){throw 'Compile failed.'}
if(!$TestBuild){
    $digest=(Get-FileHash -LiteralPath release\PGST-Native.exe).Hash
    Copy-Item release\PGST-Native.exe release\PGST-Setup.exe -Force
    "$digest  PGST-Setup.exe"|Set-Content release\SHA256.txt -Encoding ascii
    Write-Output "Built PGST-Native.exe $digest"
}
} finally { Pop-Location }
