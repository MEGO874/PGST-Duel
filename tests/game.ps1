param([ValidateSet('exit','suite','full','early','late','miss','breakfirst','power','coin','kiss','bell','cards','rematch','drop','mutant','timeout','reroll','long','progression','persist','campaign-drop')][string]$Scenario='full',[string]$Hub,[switch]$Screens,[string]$CampaignRoot)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
if(!$Hub){$Hub=Join-Path (Split-Path $root) 'coop-anything'}
$slot=Join-Path $Hub 'tools\gameslot\gameslot.py'
$run=[Guid]::NewGuid().ToString('N')
$lease="pg-native-$run"
$test=Join-Path $root 'local\native-qa'
$log=Join-Path $test $run
$withCampaign=$Scenario -in 'progression','persist','campaign-drop' -or [bool]$CampaignRoot
if($withCampaign){
    if(!$CampaignRoot){$CampaignRoot=Join-Path $log 'campaign'}
    $CampaignRoot=[IO.Path]::GetFullPath($CampaignRoot)
    if(!$CampaignRoot.StartsWith($test+'\',[StringComparison]::OrdinalIgnoreCase)){
        throw 'CampaignRoot must be in the isolated native-qa directory'
    }
    $primary=Join-Path $CampaignRoot '101\campaign.json'
    $before=if(Test-Path -LiteralPath $primary){Get-Content -Raw -LiteralPath $primary | ConvertFrom-Json}else{$null}
    if($Scenario -eq 'persist' -and !$before){throw 'Run the progression match first'}
    $env:PGST_DUEL_PROGRESSION='1'
}else{
    $env:PGST_DUEL_PROGRESSION=$null
}
$env:PGST_TEST_CAMPAIGN_ROOT=$null
$env:PGST_QA_ROOT=$log
$env:PGST_TEST_CODE_FILE="$log\room"
$env:PGST_QA_SCENARIO=$Scenario
$env:PGST_QA_SCREEN=if($Screens){'1'}else{'0'}
$env:SteamAppId='4150720'
$env:SteamGameId='4150720'
$env:PGST_DUEL_DIR='.'
$game='PUKEY_GODDESS_SHOT_TRICK'
$exe="$game-Win64-Shipping.exe"
$cs="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$players=@()
$bridges=@()
$dirs=@{}
function Assert-Duel([bool]$Condition,[string]$Label) {
    if(!$Condition){throw "FAIL $Label"}
}
function Read-DuelLog([string]$Side) {
    if(Test-Path "$log\$Side.log"){return @(Get-Content "$log\$Side.log" -Encoding utf8)}
}
python -I $slot acquire --owner $lease --exclusive --ttl 900
if($LASTEXITCODE){throw 'slot busy'}
try{
    if(Get-Process -Name "*$game*" -ErrorAction SilentlyContinue){throw 'another game is running'}
    New-Item -ItemType Directory -Path $log|Out-Null
    Write-Output "$Scenario $log"
    $sources=@('Bridge','Link','Program','CampaignStore','CampaignCoordinator','ProgressionRules') |
        ForEach-Object { "$root\src\$_.cs" }
    & $cs /nologo /warnaserror /define:TEST /platform:x64 /r:System.Runtime.Serialization.dll /out:"$log\NativeBridge.exe" @sources
    if($LASTEXITCODE){throw 'test bridge compile failed'}
    if($Scenario -eq 'progression'){
        Assert-Duel (!$before) 'progression fixture needs a fresh campaign'
        & "$log\NativeBridge.exe" --seed-campaign $CampaignRoot
        if($LASTEXITCODE){throw 'campaign fixture failed'}
    }
    $bot=Get-Content "$PSScriptRoot\Bot.lua" -Encoding utf8 -Raw
    $mod=Get-Content "$root\local\mod.lua" -Encoding utf8 -Raw
    $gameBuild=(& "$root\local\InstallChecks.exe" "$test\detect" build | Select-Object -Last 1)
    if($LASTEXITCODE -or $gameBuild -notin '27263398','27430232'){throw 'game build detection failed'}
    $env:PGST_TEST_GAME_BUILD=$gameBuild
    if($gameBuild -eq '27430232'){
        $want=@{A='310C3C74097C61D8154B454B923ED5BA65AF61E9291DD42EFB09225C4A1D1800';B='15E1CCBD35FFF856FD4891DC0F2A1A8DFB97F9B3C5CF00BA87E180E5034F2442'}
        $ship='6DC8081B9BF3DD4F99B99236B86041691E0BC76E5DFBF1DE3364CBF8376DFDC8'
        $offset=0x793A568
    }else{
        $want=@{A='8FBD6C0EF4151E1B8268FCEB8FE9A353E9A1ABA23E0AC513B2F9F6F31ADCE906';B='9BE1C3E672B5D89479CEC2E93DEDEDE68E688A80C1B604A02D1001C28912D263'}
        $ship='821412C624816E337F442A91640A2078871C0EA06FFBB06E7F50AE5E1161FC5E'
        $offset=0x793B998
    }
    foreach($side in 'A','B'){
        $data="$test\$gameBuild\$side"
        $bin="$data\Table\$game\Binaries\Win64"
        $dirs[$side]=$bin
        $img="$bin\$exe"
        $backup="$data\stage.exe"
        $lua="$bin\ue4ss\Mods\Duel\Scripts\main.lua"
        if(Test-Path "$data\qa-marker"){
            Assert-Duel ((Get-Content "$data\qa-marker") -eq "Test-only-$side") 'QA marker'
            Assert-Duel ((Get-FileHash $img).Hash -eq $want[$side]) 'previous QA image'
            Copy-Item $lua "$log\previous-$side.lua"
        }else{
            & "$root\local\InstallChecks.exe" $data prepare
            if($LASTEXITCODE){throw 'prepare failed'}
            Assert-Duel ((Get-FileHash $img).Hash -eq $ship) 'isolated image'
            Copy-Item $img $backup
            Copy-Item $lua "$log\before-$side.lua"
            $file=[IO.File]::OpenWrite($img)
            try {
                $file.Position=$offset
                $file.Write([Text.Encoding]::Unicode.GetBytes("PGSTNative"+$side+"1"),0,24)
            } finally {$file.Dispose()}
            Assert-Duel ((Get-FileHash $img).Hash -eq $want[$side]) 'isolated test save path'
            "Test-only-$side" |Set-Content "$data\qa-marker"
        }
        # QA maps only the title Host action to an authenticated loopback room.
        $source=$mod.Replace('if cmd then game,round,restartId=', 'if cmd=="host" then cmd="local" end; if cmd then game,round,restartId=')
        Assert-Duel ($source -ne $mod) 'local network substitution'
        if($Scenario -eq 'mutant' -and $side -eq 'A'){
            $source=$source.Replace('adjust(m,b,p.remote,incoming+','adjust(m,b,p.remote,1+incoming+')
        }
        [IO.File]::WriteAllText($lua,$source+[Environment]::NewLine+$bot)
        'ok'|Set-Content "$log\$side.log"
    }
    foreach($side in 'A','B'){
        $bin=$dirs[$side]
        $env:PGST_QA_SIDE=$side
        if($withCampaign){
            $env:PGST_TEST_CAMPAIGN_ROOT=if($side -eq 'A'){$CampaignRoot}else{Join-Path $log 'guest-world'}
        }
        $env:PGST_DUEL_SESSION=[Guid]::NewGuid().ToString('N')
        $bridges+=Start-Process "$log\NativeBridge.exe" -ArgumentList ('--bridge "'+$bin+'" '+$env:PGST_DUEL_SESSION) -PassThru -WindowStyle Hidden
        $params='-nosteam -NoSplash -NoSound -NoScreenMessages -NoCrashDialog -NoMovies -windowed -ResX=960 -ResY=540 -ForceRes -Unattended -UserDir="'+$log+'\profile'+$side+'" -ExecCmds="t.MaxFPS 30"'
        $p=Start-Process "$bin\$exe" -WorkingDirectory $bin -ArgumentList $params -WindowStyle Hidden -PassThru
        $players+=$p
        python -I $slot register-pid --owner $lease --pid $p.Id
        if($LASTEXITCODE){throw 'slot registration failed'}
    }
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $cut=$false
    $limit=if($Scenario -in 'rematch','long','suite','progression','persist'){600}else{220}
    while($timer.Elapsed.TotalSeconds -lt $limit){
        Start-Sleep -Milliseconds 300
        foreach($p in $players){Assert-Duel (!$p.HasExited) 'game exited'}
        foreach($p in $bridges){Assert-Duel (!$p.HasExited -or $cut) 'companion exited'}
        $ha=@(Read-DuelLog A)
        $gb=@(Read-DuelLog B)
        if($Scenario -eq "exit" -and ($ha -match "^hidden") -and ($gb -match "^hidden")){Write-Output "RESULT PASS title exit"; return}
        $errors=@(($ha+$gb) -match '^FAIL')
        if($errors.Count){throw ($errors -join ',')}
        $a=@($ha -match '^drink ')
        $b=@($gb -match '^drink ')
        if($withCampaign -and ($ha+$gb) -match '^saved '){
            Assert-Duel (!(Test-Path -LiteralPath "$log\guest-world")) 'guest wrote a campaign'
        }
        if($Scenario -eq 'campaign-drop'){
            if(!$cut -and ($ha -match '^ready ')){
                Assert-Duel (Test-Path -LiteralPath $primary) 'host opened the campaign'
                $atCut=(Get-FileHash -LiteralPath $primary).Hash
                $bridges[1].Kill()
                $cut=$true
            }
            if($cut -and ($ha -match '^released')){
                Assert-Duel ((Get-FileHash -LiteralPath $primary).Hash -eq $atCut) 'aborted duel changed the campaign'
                Assert-Duel (!(Test-Path -LiteralPath "$log\guest-world")) 'guest wrote a campaign'
                Write-Output 'RESULT PASS disconnect before settlement preserved host progress'
                return
            }
            continue
        }
        if($Scenario -in 'progression','persist'){
            $profilesA=@($ha -match '^profile ')
            $profilesB=@($gb -match '^profile ')
            $savedA=@($ha -match '^saved ')
            $savedB=@($gb -match '^saved ')
            if($Scenario -eq 'progression' -and ($profilesA.Count -lt 2 -or $profilesB.Count -lt 2 -or $savedA.Count -lt 1 -or $savedB.Count -lt 1)){continue}
            if($Scenario -eq 'persist' -and ($profilesA.Count -lt 1 -or $profilesB.Count -lt 1)){continue}
            $i=if($Scenario -eq 'progression'){1}else{0}
            $first=$profilesA[$i].Split(' ')
            $second=$profilesB[$i].Split(' ')
            $doc=Get-Content -Raw -LiteralPath $primary | ConvertFrom-Json
            Assert-Duel ($first[2] -eq $second[2] -and [long]$first[2] -eq $doc.revision) 'same loaded revision'
            Assert-Duel ([int]$first[3] -eq $doc.players.'101'.xp -and [int]$second[3] -eq $doc.players.'102'.xp) 'own XP from host disk'
            Assert-Duel ($first[5] -eq $second[7] -and $second[5] -eq $first[7]) 'asymmetric limits mirror correctly'
            Assert-Duel (!(Test-Path -LiteralPath "$log\guest-world")) 'guest created a campaign'
            if($Scenario -eq 'persist'){
                Assert-Duel ($doc.revision -eq $before.revision) 'reconnect changed the save'
            }else{
                Assert-Duel ($first[5] -ne $second[5]) 'expected distinct limits after rematch'
                Assert-Duel ($a.Count -eq $b.Count -and (($a|Sort-Object) -join ',') -eq (($b|Sort-Object) -join ',')) 'real drink traces'
            }
            Write-Output "RESULT PASS ${Scenario}: $($profilesA -join '; ') / $($profilesB -join '; ') / $savedA / $savedB"
            return
        }
        if($Scenario -eq 'drop'){
            if(!$cut -and ($ha -match '^ready ')){
                $bridges[1].Kill()
                $cut=$true
            }
            if($cut -and ($ha -match '^released') -and $a.Count -eq 2){
                Write-Output 'RESULT PASS disconnect resumed native selection'
                return
            }
            continue
        }
        if($a.Count -ne $b.Count -or $a.Count -lt 2 -or $a.Count%2){continue}
        $same=(($a|Sort-Object) -join ',') -eq (($b|Sort-Object) -join ',')
        if($Scenario -eq 'mutant'){
            Assert-Duel (!$same) 'mutation not detected'
            Write-Output 'RESULT PASS caught wrong drink'
            return
        }
        Assert-Duel $same "different native drinks $a vs $b"
        if($Scenario -eq 'suite'){
            if($a.Count -lt 14){
                if(($ha+$gb) -match '^end '){throw "suite ended early $a"}
                continue
            }
            $left=@($ha -match '^settled ')
            $right=@($gb -match '^settled ')
            Assert-Duel ($left.Count -ge 6 -and (($left -join ',') -eq ($right -join ','))) 'actual score divergence'
            foreach($i in 1..7){
                $leader=if($i%2){$ha}else{$gb}
                Assert-Duel ([bool]($leader -match "^deal $i ")) "initiative $i"
            }
            foreach($trace in $ha,$gb){
                Assert-Duel (@($trace -match '^number 1 [12] 1$').Count -eq 2) "missed bell"
                Assert-Duel ([bool]($trace -match '^drink 2 2 10$')) "late change"
                Assert-Duel ([bool]($trace -match '^number 4 1 2$')) "two hands"
                Assert-Duel ([bool]($trace -match '^number 5 1 0$')) "break"
                Assert-Duel ([bool]($trace -match '^number 6 2 2$')) "bell"
                Assert-Duel ([bool]($trace -match '^drink 7 1 0$')) "transfer"
            }
            Write-Output "RESULT PASS seven rounds $a"
            return
        }
        if($Scenario -eq 'timeout'){
            Assert-Duel ($timer.Elapsed.TotalSeconds -ge 30 -and !($gb -match '^guest ')) 'early fallback'
            Write-Output "RESULT PASS timeout $a"
            return
        }
        if($Scenario -eq 'power'){Assert-Duel ([bool]($a -match '^drink 1 1 10$')) 'late edit was lost'}
        if($Scenario -in 'early','late','miss','breakfirst'){
            if($Scenario -eq 'early' -or $Scenario -eq 'late'){
                $seat=if($Scenario -eq 'early'){2}else{1}
                foreach($trace in $ha,$gb){
                    Assert-Duel ([bool]($trace -match "^number 1 $seat 2$")) "bell failed for seat $seat"
                }
            }
            if($Scenario -eq 'miss'){
                foreach($trace in $ha,$gb){
                    Assert-Duel (@($trace -match "^number 1 [12] 1$").Count -eq 2) 'bell miss'
                }
            }
            Write-Output "RESULT PASS $Scenario $a"
            return
        }
        if($Scenario -in 'power','coin','kiss','bell'){
            $id=@{power=3;bell=5;coin=7;kiss=9}[$Scenario]
            Assert-Duel (($ha -match "^card $id$") -and ($gb -match "^card $($id+1)$")) 'wrong card pair'
            if($Scenario -eq 'coin'){Assert-Duel ([bool]($gb -match '^flip')) 'missing coin press'}
            if($Scenario -eq 'kiss'){Assert-Duel ([bool]($a -match '^drink 1 1 0$')) 'transfer not applied'}
            Write-Output "RESULT PASS $Scenario $a"
            return
        }
        if($Scenario -eq 'cards'){
            Assert-Duel (($ha -match '^target ') -and ($gb -match '^guest ').Count -eq 2) 'missing trick'
            Write-Output "RESULT PASS native tricks $a"
            return
        }
        if($Scenario -eq 'reroll'){
            Assert-Duel ([bool]($ha -match '^deal 1 2 ')) 'reroll'
            Write-Output "RESULT PASS reroll $a"
            return
        }
        $end=@($ha -match '^end ')
        $remote=@($gb -match '^end ')
        $required=if($Scenario -eq 'rematch'){2}else{1}
        if($end.Count -ge $required -and $remote.Count -ge $required){
            Assert-Duel (($end -join ',') -eq ($remote -join ',')) 'score or winner mismatch'
            Assert-Duel (($ha -match '^linked 1').Count -ge $required -and ($gb -match '^linked 2').Count -ge $required) 'wrong mode'
            Assert-Duel (($ha -match '^host ').Count*2 -eq $a.Count -and ($gb -match '^guest ').Count*2 -eq $b.Count) 'missing player choice'
            if($Scenario -eq 'long'){
                Assert-Duel ((($ha+$gb) -match '^deal 5 ') -and ($gb -match '^discard ')) 'discard and Double'
            }
            Write-Output "RESULT PASS $($a.Count/2) native pairs, same scores and winners $end"
            return
        }
    }
    throw 'FAIL timeout'
}finally{
    foreach($p in $players){if(!$p.HasExited){$null=$p.CloseMainWindow()}}
    foreach($p in $players){if(!$p.HasExited -and !$p.WaitForExit(3500)){$p.Kill();$p.WaitForExit()}}
    foreach($p in $bridges){if(!$p.HasExited){$p.Kill();$p.WaitForExit()}}
    foreach($side in $dirs.Keys){
        $ue="$($dirs[$side])\ue4ss\UE4SS.log"
        if(Test-Path $ue){Copy-Item $ue "$log\$side-UE4SS.log"}
    }
    if(Test-Path "$log\room"){Remove-Item -LiteralPath "$log\room"}
    python -I $slot release --owner $lease
}
