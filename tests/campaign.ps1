param([switch]$Screens)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$test=Join-Path $root 'local\native-qa'
$world=Join-Path $test ("campaign-"+[Guid]::NewGuid().ToString('N'))
$compiler="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

& "$root\build.ps1" -TestBuild
$sources=@('CampaignStore','CampaignCoordinator','ProgressionRules') |
    ForEach-Object { Join-Path $root "src\$_.cs" }
foreach($name in 'CampaignStoreTests','CampaignCoordinatorTests'){
    $script=Join-Path $PSScriptRoot "$name.cs"
    $output=Join-Path $root "local\$name.exe"
    $data=Join-Path $root ("local\qa-"+[Guid]::NewGuid().ToString('N'))
    & $compiler /nologo /define:TEST /warnaserror /r:System.Runtime.Serialization.dll /out:$output @sources $script
    if($LASTEXITCODE){throw "Compilation failed for $name"}
    & $output $data
    if($LASTEXITCODE){throw "$name failed"}
}
foreach($scenario in 'progression','persist','campaign-drop'){
    & "$PSScriptRoot\game.ps1" -Scenario $scenario -CampaignRoot $world -Screens:$Screens
}
