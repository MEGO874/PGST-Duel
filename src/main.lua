-- Native duel. Steam 4150720 / 27263398. Runs on both game threads.
local token=os.getenv("PGST_DUEL_SESSION")
if not token or #token~=32 or token:find("[^a-f0-9]") then return end
local root=os.getenv("PGST_DUEL_DIR") or "."
local function log(s) print("[Native Duel] "..s.."\n") end
local function valid(v) return v and v:IsValid() end
local function same(a,b) return valid(a) and valid(b) and a:GetAddress()==b:GetAddress() end
local function first(cls) local a=FindFirstOf(cls) if valid(a) then return a end end
local function viewport(cls)
    for _,w in ipairs(FindAllOf(cls) or {}) do
        if valid(w) and w:GetFullName():find("/Engine/Transient",1,true) and w:IsInViewport() then return w end
    end
end
local function match()
    local m=first("BCS_MainGameSubsystem")
    if m and valid(m.Player) and valid(m.Bartender) and valid(m.GlassPlacementHandler)
       and valid(m.Player.DrinkerStatus) and valid(m.Bartender.DrinkerStatus) then return m end
end
local ru=true
local function tr(a,b) if ru then return a else return b end end
local function language()
    ru=StaticFindObject("/Script/Engine.Default__KismetInternationalizationLibrary"):GetCurrentLanguage():ToString():sub(1,2)=="ru"
end
local progressionEnabled=os.getenv("PGST_DUEL_PROGRESSION")=="1"
local progress={phase=0,generation=0,epoch="0"}
local progressSequence,progressAction=0,nil
local function readProgress()
    if not progressionEnabled then return end
    local f=io.open(root.."/progress.in","rb")
    if not f then return end
    local data=f:read(2048) or ""
    f:close()
    local epoch,csv=data:match("^"..token.."|([a-f0-9]+)|([%d,%-]+)$")
    if not csv then return end
    local a={}
    for value in csv:gmatch("%-?%d+") do a[#a+1]=tonumber(value) end
    if a[1]~=5 or not a[3] then return end
    if epoch~=progress.epoch then progressAction=nil end
    progress={epoch=epoch,generation=a[2],phase=a[3],revision=a[4],award=a[17],
        oldLevel=a[18],oldLimit=a[19],oldHand=a[20],oldDraw=a[21]}
    if #a~=21 then return end
    progress.mine={xp=a[5],level=a[7],limit=a[8],hand=a[9],draw=a[10],nextXp=a[11]}
    progress.other={xp=a[6],level=a[12],limit=a[13],hand=a[14],draw=a[15],nextXp=a[16]}
end
local function writeProgress(kind,values)
    local row=kind..","..progress.generation
    if values then row=row..","..table.concat(values,",") end
    if progressAction==row then return true end
    local f=io.open(root.."/progress.out","wb")
    if not f then return end
    progressSequence=progressSequence+1
    f:write(table.concat({token,progress.epoch,progressSequence,row},"|"),"\n")
    if f:close() then progressAction=row return true end
end
local function progressMessage(isHost)
    if progress.phase==5 then return tr("Сохраняем прогресс","Saving progress") end
    if progress.phase==7 then
        if isHost then return tr("Ошибка сохранения · F9 Повторить · F8 Выйти","Save failed · F9 Retry · F8 Exit") end
        return tr("Хост не сохранил прогресс · F8 Выйти","Host could not save progress · F8 Exit")
    end
    if progress.phase==8 then return tr("Ошибка прогресса · F8 Меню","Progress error · F8 Menu") end
    if progress.phase==9 and isHost then
        return tr("Резервная копия №","Backup revision ")..(progress.revision or 0)..
            tr(" · F9 Восстановить · F8 Отмена"," · F9 Restore · F8 Cancel")
    end
    if progress.phase==9 then return tr("Хост восстанавливает сейв","Host is restoring the save") end
end
local function glasses(m)
    local h=m.GlassPlacementHandler
    return {h:GetGlassLeft(),h:GetGlassCenter(),h:GetGlassRight()}
end
-- A single cumulative snapshot is safe to resend. No input packets are executed
-- as code or object paths. Committed positions identify shared targets.
-- Hover, unopened-card UI and private hand contents stay local.
local seq,command,status,role,peer=0,"idle",0,0,{}
local beat,seen,prev,sent=-1,0,"",0
local game,round,pending
local menuKey,exitKey,againKey,restartId
local function action(which)
    command,seq,peer,prev=which,seq+1,{},""
    role,status=0,0
end
local function read()
    local f=io.open(root.."/in.txt","rb")
    if f then
        local data=f:read(520) or ""
        f:close()
        local n,r,s,msg=data:match("^"..token.."|(%d+)|([012])|(%d+)|([%d,]+)$")
        if n and tonumber(n)>beat then
            beat,seen=tonumber(n),os.clock()
            role,status,peer=tonumber(r),tonumber(s),{}
            for v in msg:gmatch("%d+") do peer[#peer+1]=tonumber(v) end
        end
    end
    if os.clock()-seen>5 then status,peer=4,{} end
end
-- Table rules use display positions 1..3, never the live array indices
-- (the engine uses center, left, right and compacts that array on removal).
local function opener(n) return 1+(n-1)%2 end
local function bit(i) return 1 << (i-1) end
local function has(mask,i) return mask & bit(i) ~= 0 end
local function count(mask)
    return (mask&1)+((mask>>1)&1)+((mask>>2)&1)
end
local function validate(t)
    if not t or not t.mask or t.mask<0 or t.mask>7 or count(t.mask)>2
       or (t.bell~=0 and t.bell~=1) or t.current>500 or t.limit<1 or t.limit>100 then return end
    local live=0
    for i=1,3 do
        local d=t[i]
        if not d or d.id<0 or d.id>120 or d.id%10~=0 or d.alc<0 or d.alc>500
            or d.mul<0 or d.mul>10000 then return end
        if d.id~=0 then live=live | bit(i)
        elseif d.alc~=0 or d.mul~=0 then return end
    end
    if t.mask & live ~= t.mask then return end
    return live
end
local function resolveTable(first,last)
    local before,live=validate(first),validate(last)
    if not before or not live or live & before ~= live or (first.mask & last.mask)~=0 then return end
    local a,b=first.mask & live,last.mask
    -- A successful bell forces the other seat to take a second glass.
    -- Give priority to the first cast. Skip and broken glasses stay gone.
    local free=live & ~(a | b)
    if first.bell==1 and count(b)==1 and free~=0 then
        b=b | (free & -free)
        free=live & ~(a | b)
    end
    if last.bell==1 and count(a)==1 and free~=0 then a=a | (free & -free) end
    return a,b
end
local function digest(t,a,b)
    local h=a*8+b
    for i=1,3 do
        local d=t[i]
        h=(((h*131+d.id)*509+d.alc)*10009+d.mul)%999999937
    end
    return h
end
local function decode(v)
    if v[8]~=1 then return end
    local t={current=v[12],limit=v[13],mask=v[16],bell=v[17]}
    for i=1,3 do
        local k=19+3*(i-1)
        t[i]={id=v[k],alc=v[k+1],mul=v[k+2]}
    end
    if validate(t) then return t end
end
local function pack()
    local g,q=game,round
    if not g or g.lost then return "0" end
    if not q then return tostring(g.id)..",0" end
    local d,t,v=q.deal or {},q.lock or {},q.reveal or {}
    local fields={g.id,q.turn,q.dealNo,d[1] or 0,d[2] or 0,d[3] or 0,
        q.play and 1 or 0,q.lock and 1 or 0,q.reveal and 1 or 0,
        v.delta and v.delta+1000 or 0,v.gift and v.gift+1000 or 0,t.current or 0,t.limit or 0,
        q.done and 1 or 0,g.again and 1 or 0,t.mask or 0,t.bell or 0,opener(q.turn)}
    for i=1,3 do
        local x=t[i] or {}
        fields[#fields+1]=x.id or 0
        fields[#fields+1]=x.alc or 0
        fields[#fields+1]=x.mul or 0
    end
    fields[28]=v.digest or 0
    return table.concat(fields,",")
end
local function publish()
    local row=table.concat({token,seq,command,pack()},"|")
    if row==prev and os.clock()-sent<1 then return end
    local f=io.open(root.."/out.txt","wb")
    if f then
        f:write(row)
        if f:close() then prev,sent=row,os.clock() end
    end
end
local function paired(q)
    return game and not game.lost and status==3 and #peer==28 and peer[18]==opener(q.turn) and peer[1]==game.id and peer[2]==q.turn
end
local function dealId(id) return id==10 or id==20 end
local function checkSet(ids)
    return dealId(ids[1]) and dealId(ids[2]) and dealId(ids[3])
end
local function sorted(ids)
    local a={ids[1],ids[2],ids[3]}
    table.sort(a)
    return a
end
local function identical(a,b)
    return a and b and a[1]==b[1] and a[2]==b[2] and a[3]==b[3]
end
local function tableIds(group)
    local ids={}
    for i=1,3 do
        local g=group[i]
        if not valid(g) or not valid(g.DrinkData) then return end
        ids[i]=g.DrinkData.DrinkID
    end
    return ids
end
local function turn(m)
    local n=m.CurrentTurn+1
    if not round or round.turn~=n then
        round={turn=n,first=game.role==opener(n),dealNo=0,changed=os.clock()}
        log("turn "..n)
    end
    return round
end
local function getpc() return first("PlayerController") end
local function selection() return first("BCS_ActorSelectionSubsystem") end
local function enable(w,on)
    if valid(w) and w:GetIsEnabled()~=on then w:SetIsEnabled(on) end
end

local function running(class)
    for _,a in ipairs(FindAllOf(class) or {}) do
        if valid(a) and a.bIsActive then return a end
    end
end

-- Keep the game's own player, hand, camera, input subsystem and selection
-- animations local on BOTH machines. Only suspend the opponent's AI delay.
local function fallback()
    local p=pending
    pending=nil
    if p and valid(p.ability) and p.ability.bIsActive then
        p.ability:OnFinish_7256BA67498F20B43B33E483222479BB()
    end
end
local function unlockOffer(q)
    if q and q.locked then
        enable(q.locked,true)
        q.locked=nil
    end
end
local restoreGlass
local function releaseInputs()
    unlockOffer(round)
    restoreGlass(round)
end
local function leave(reason)
    if not game or game.lost then return end
    game.lost=reason
    log(reason)
    pcall(releaseInputs)
    pcall(fallback)
    if progressionEnabled then nativeClearProfile() end
    action("leave")
end
local function guarded(fn)
    return function(...)
        local ok,err=pcall(fn,...)
        if not ok then
            log(tostring(err))
            leave("native state unavailable")
        end
    end
end
local function active()
    return game and game.seated and not game.lost and not game.finished
end
local function skill(id)
    local n=string.format("DA_SkillItemV2_%04d",id)
    local a=StaticFindObject("/Game/Bacchus/Gameplay/MainGame/SkillItem/"..n.."."..n)
    if valid(a) and a.SkillItemID==id then return a end
end
-- The story's first encounter only rolls cards 1..3. Supplement its regular
-- draw without changing unlock flags, the save, or passive bonus draws.
local function nextCard()
    local pool=game.pool
    if #pool==0 then for i=1,10 do pool[i]=i end end
    return skill(table.remove(pool,math.random(#pool)))
end
local function prepare(m,profile)
    if game.pool then return end
    local s=first("BCS_PlayerProgressSubsystem")
    if not s or not skill(1) or not skill(10) then return end
    game.pool={}
    local b,p=m.Bartender.DrinkerStatus,m.Player.DrinkerStatus
    if not profile then b:SetAlcoholMax(p.AlcoholMax) end
    -- A first-turn trick requires at least one point, most require two.
    p:SetCurrentAlcohol(2,false)
    b:SetCurrentAlcohol(2,false)
    s:ClearCurrentSkillItems()
    local firstId=math.random(1,2)
    s:AddCurrentSkillItem(skill(firstId))
    for i=1,10 do if i~=firstId then table.insert(game.pool,i) end end
    for i=2,profile and profile.draw or 2 do s:AddCurrentSkillItem(nextCard()) end
    log("private hand "..#s.CurrentSkillItems)
    return true
end
RegisterHook("/Script/Bacchus.BCS_DrinkDataAsset:GetAdditionalSkillRandom",function() end,function()
    if active() and game.pool and round and round.done then
        local a=nextCard()
        if a then log("regular draw") return a end
    end
end)

local function board(m)
    local a=m.GlassPlacementHandler.GlassesOnBoard
    local slots={}
    for i=1,#a do
        local g=a[i]
        if valid(g) and valid(g.DrinkData) then slots[#slots+1]=g end
    end
    return slots
end
local function capture(q,m)
    local s=m.Player.DrinkerStatus
    local t={mask=0,current=s.AlcoholCurrent,limit=s.AlcoholMax,
        bell=running("GA_SkillEffect_SelectGlassTwice_Fam_C") and 1 or 0}
    local live={}
    for _,g in ipairs(board(m)) do live[g:GetAddress()]=true end
    for i=1,3 do
        local g=q.slots[i]
        if valid(g) and live[g:GetAddress()] then
            if same(g.SelectedBy,m.Player) then t.mask=t.mask | bit(i) end
            local d=g.DrinkData
            t[i]={id=d.DrinkID,alc=d.Alcohol,mul=math.floor(g.EffectToDrink.Multiplier*1000+0.5)}
        else t[i]={id=0,alc=0,mul=0} end
    end
    assert(validate(t),"invalid local drink data")
    return t
end
local function updateDrink(m,g,x)
    local src=g.DrinkData
    if src.DrinkID~=x.id then
        local name=string.format("DA_Drink_%04d",x.id)
        src=StaticFindObject("/Game/Bacchus/Gameplay/MainGame/Drink/"..name.."."..name)
        assert(valid(src) and src.DrinkID==x.id,"unavailable drink")
    end
    if not same(src,g.DrinkData) or src.Alcohol~=x.alc then
        local d=m:MakeDuplicatedDrinkDataAsset(src)
        assert(valid(d),"drink copy failed")
        d.Alcohol=x.alc
        g.DrinkData=d
    end
    g.EffectToDrink.Multiplier=x.mul/1000
end
local function applyTable(m,q,t)
    local own=capture(q,m)
    for i=1,3 do
        local x,g=t[i],q.slots[i]
        if x.id==0 then
            if own[i].id~=0 then
                assert(m.GlassPlacementHandler:RemoveGlassFromBoard(g),"removal failed")
            end
            q.slots[i]=false
        else
            assert(own[i].id~=0,"cannot restore removed slot")
            if own[i].id~=x.id or own[i].alc~=x.alc or own[i].mul~=x.mul then
                updateDrink(m,g,x)
                g["Update Text"](g)
            end
        end
    end
end
local function mirrorScore(m,t)
    local b=m.Bartender.DrinkerStatus
    if b.AlcoholMax~=t.limit then b:SetAlcoholMax(t.limit) end
    if b.AlcoholCurrent~=t.current then b:SetCurrentAlcohol(t.current,false) end
end
local function syncShuffle(m,q)
    if q.slots then return end
    local list=glasses(m)
    if not tableIds(list) then return end
    q.slots=list
    if not q.first then
        assert(q.opening,"missing opening table")
        applyTable(m,q,q.opening)
        mirrorScore(m,q.opening)
        q.reserved=q.opening.mask
    end
    log("table "..q.turn.." seat "..game.role.." starts "..opener(q.turn))
end
local function reserved(q,g)
    if not q or not q.slots or not q.reserved or not q.choosing or q.ready then return false end
    for i=1,3 do
        if has(q.reserved,i) and same(q.slots[i],g) then return true end
    end
    return false
end
restoreGlass=function(q)
    if q and q.blocked then
        for i,was in pairs(q.blocked) do
            local g=q.slots[i]
            if valid(g) then
                g.bSelectableByScript=was.script
                g:SetActorEnableCollision(was.collide)
            end
        end
        q.blocked=nil
        q.choosing=nil
    end
end
local function gateGlass(m,q)
    -- The opening pick is still a legal trick target. Reserve it only
    -- once the second player is choosing a drink, not when inspecting cards.
    if q.first or q.ready or not q.slots or not q.reserved then return end
    if not running("GA_MainGameState_SelectGlassPlayer_C") then restoreGlass(q) return end
    q.choosing=true
    local focus
    for i=1,3 do
        local g=q.slots[i]
        if valid(g) and has(q.reserved,i) then
            q.blocked=q.blocked or {}
            if not q.blocked[i] then
                q.blocked[i]={script=g.bSelectableByScript,collide=g:GetActorEnableCollision()}
                g:SetActorEnableCollision(false)
                focus=true
            end
            g.bSelectableByScript=false
        end
    end
    if focus then
        m.GlassPlacementHandler:RefreshGlassSelectionNeighbors()
        for i=1,3 do
            local g=q.slots[i]
            if valid(g) and not reserved(q,g) and g:CanSelect() and not valid(g.SelectedBy) then
                local nav=selection()
                if nav then nav:SetSelectedActor(g) end
                break
            end
        end
    end
end
-- Two Hands cannot start a two-pick ability with a single legal glass.
local denyDouble=false
RegisterHook("/Script/Bacchus.BCS_MainGameSubsystem:CanUseTrick",function(_,item)
    denyDouble=false
    local q=round
    if not active() or not q or q.first or q.ready or not q.opening then return end
    local card=item:get()
    if valid(card) and card.SkillItemID==2 then
        local available=validate(q.opening) & ~q.opening.mask
        denyDouble=count(available)<2
    end
end,function()
    if denyDouble then denyDouble=false return false end
end)
local function onFam(ctx)
    if not active() or pending then return end
    local m=match()
    if not m then return end
    local q=turn(m)
    local a=ctx:get()
    local task
    a.ActiveTasks:ForEach(function(_,v)
        local t=v:get()
        if valid(t) and t:GetClass():GetFName():ToString()=="AbilityTask_WaitDelay" then task=t end
    end)
    if not task then leave("no bartender delay") return end
    pending={ability=a,at=os.clock()}
    task:EndTask()
    if q.done then
        pending.again=true
        return
    end
    restoreGlass(q)
    assert(q.slots,"missing shuffle")
    q.lock=capture(q,m)
    q.ready=true
    log("lock "..q.turn.." slots "..q.lock.mask.." bell "..q.lock.bell)
    publish()
end
local function chosen(q,mask)
    local list={}
    for i=1,3 do
        if has(mask,i) then
            assert(valid(q.slots[i]),"missing selection")
            list[#list+1]=q.slots[i]
        end
    end
    return list
end
local function preview(s,list)
    if #list==0 then return 0 end
    local drinks,mods={},{}
    for i,g in ipairs(list) do
        drinks[i]=g.DrinkData
        mods[i]={Multiplier=g.EffectToDrink.Multiplier}
    end
    return s:PreviewAlcoholDelta(drinks,mods)
end
local function finalPreview(m,q,p,other)
    local first,last=q.lock,other
    if not q.first then first,last=other,q.lock end
    local a,b=resolveTable(first,last)
    assert(a,"conflicting selections")
    if q.first then applyTable(m,q,last) end
    mirrorScore(m,other)
    local stamp=digest(last,a,b)
    assert(digest(capture(q,m),a,b)==stamp,"table did not converge")
    p.own=chosen(q,q.first and a or b)
    p.remote=chosen(q,q.first and b or a)
    local s=m.Player.DrinkerStatus
    -- Deferred until the responder finishes. This reads the actual selected
    -- actors again, including changes to the first pick and both multipliers.
    local delta=preview(s,p.own)
    local gift=0
    for i=1,#s.DrinkResultEffects do
        local e=s.DrinkResultEffects[i]
        if valid(e) and e:GetClass():GetFName():ToString()=="BCS_DrinkResultEffect_GiveDeltaAlcohol" then
            gift=#p.own>0 and e.DeltaAlcohol or 0
            p.transfer=true
        end
    end
    q.reveal={delta=delta,gift=gift,digest=stamp}
    log("final table "..q.turn.." "..a.." "..b.." "..stamp)
    publish()
end
local function adjust(m,s,list,target)
    -- Only an owner's private modifiers can make a mirror differ. Preserve
    -- drink identities and count, and distribute any difference just once.
    if preview(s,list)==target then return end
    if #list==0 then
        if target~=0 then s:SetCurrentAlcohol(math.max(0,s.AlcoholCurrent+target),true) end
        return
    end
    local left=target
    for i,g in ipairs(list) do
        local part=i==#list and left or math.max(left-99,math.min(left,preview(s,{g})))
        updateDrink(m,g,{id=g.DrinkData.DrinkID,alc=part,mul=1000})
        left=left-part
    end
    assert(preview(s,list)==target,"drink correction failed")
end
-- The normal story only skips the protagonist. In a duel a remote
-- Breakthrough also completes the choice, with no drink for that seat.
RegisterHook("/Script/Bacchus.BCS_GlassPlacementHandler:IsSelectedByPlayerAndBartender",function() end,function(ctx)
    if active() and round and round.done and round.skip then
        local m=match()
        if m and same(m.GlassPlacementHandler,ctx:get()) then return true end
    end
end)
local function finishAbility(m,p,g)
    assert(valid(p.ability) and p.ability.bIsActive,"stale bartender")
    if g then
        assert(valid(g) and not valid(g.SelectedBy),"drink unavailable")
        p.ability:Select(g)
        assert(same(g.SelectedBy,m.Bartender),"selection rejected")
    end
    pending=nil
    p.ability:K2_EndAbility()
end
local function processPending(m,p)
    local q=round
    if p.again then
        local second=q.second
        q.second=nil
        finishAbility(m,p,second)
        return
    end
    if not paired(q) or peer[3]~=q.dealNo or peer[8]~=1 then return end
    if not q.reveal then
        local other=decode(peer)
        assert(other,"invalid other hand")
        finalPreview(m,q,p,other)
        return
    end
    if peer[9]~=1 then return end
    local v=q.reveal
    local incoming,gift=peer[10]-1000,peer[11]-1000
    assert(peer[28]==v.digest and math.abs(incoming)<=300 and math.abs(gift)<=300,"different final tables")
    local s,b=m.Player.DrinkerStatus,m.Bartender.DrinkerStatus
    if p.transfer or gift~=0 then
        -- Both engines would otherwise apply the same transfer a second time.
        s.DrinkResultEffects:Empty()
    end
    adjust(m,s,p.own,v.delta+gift)
    adjust(m,b,p.remote,incoming+v.gift)
    -- A bell cast after the other player locked also needs a second real
    -- selection on their screen. The first hand may already be raised.
    for _,g in ipairs(p.own) do
        if not valid(g.SelectedBy) then
            g:Select(m.Player)
            if not valid(g.SelectedBy) then g.SelectedBy=m.Player end
        end
        assert(same(g.SelectedBy,m.Player),"local drink lost")
    end
    if #p.remote==2 then
        if q.lock.bell==1 then q.second=p.remote[2]
        else
            local extra=p.remote[2]
            extra:Select(m.Bartender)
            if not valid(extra.SelectedBy) then extra.SelectedBy=m.Bartender end
        end
    end
    q.skip=#p.remote==0 or #p.own==0
    if progressionEnabled then nativeTrackRound(m,q,#p.own,#p.remote) end
    q.done=true
    q.seconds=nil
    publish()
    log("resolved "..q.turn.." "..(v.delta+gift).." "..(incoming+v.gift))
    finishAbility(m,p,p.remote[1])
end
local offerPath="/Game/Bacchus/Gameplay/MainGame/State/GA_MainGameState_PlayDrinkToBoard.GA_MainGameState_PlayDrinkToBoard_C:"
local famPath="/Game/Bacchus/Gameplay/Character/Fam/Ability/GA_Fam_SelectGlass.GA_Fam_SelectGlass_C:K2_ActivateAbility"
local choosePath="/Game/Bacchus/Art/UI/Choice/WB_Choise.WB_Choise_C:"
local play="BndEvt__WB_Choise_NavButtonRight_K2Node_ComponentBoundEvent_6_OnPressedEvent__DelegateSignature"
local reroll="BndEvt__WB_Choise_NavButtonLeft_K2Node_ComponentBoundEvent_7_OnPressedEvent__DelegateSignature"
local hooked={}
local function hook(path,fn)
    if not hooked[path] or not valid(hooked[path]) then
        local obj=StaticFindObject(path)
        if not valid(obj) then return end
        RegisterHook(path,guarded(fn))
        hooked[path]=obj
    end
end
local function linkGameplay()
    hook(famPath,onFam)
    local path="/Game/Bacchus/Gameplay/Prop/Glass/BP_Glass.BP_Glass_C:CanSelect"
    if not valid(hooked[path]) then
        local fn=StaticFindObject(path)
        if valid(fn) then
            RegisterHook(path,function(ctx)
                if active() and reserved(round,ctx:get()) then return false end
            end)
            hooked[path]=fn
        end
    end
    hook(choosePath..play,function(ctx)
        if not active() or not round or not round.first or not round.deal or round.play then return end
        if same(round.offer,ctx:get()) then round.play=true publish() end
    end)
    hook(offerPath.."Accept",function()
        if active() and round and round.first then round.play=true publish() end
    end)
end
RegisterHook("/Script/Bacchus.BCS_GlassPlacementHandler:Shuffle",guarded(function(ctx)
    if not active() then return end
    local m=match()
    if not m or not same(m.GlassPlacementHandler,ctx:get()) then return end
    local q=turn(m)
    local ids=tableIds(glasses(m))
    if not ids or not checkSet(ids) or not identical(q.deal,sorted(ids)) then leave("different drink mix") return end
    q.shuffled=os.clock()
    q.play=true
    log("native shuffle "..q.turn)
    publish()
end))
local function offer(m)
    if #m.DrinkDeck~=3 then return end
    local ids={}
    for j=1,3 do
        local d=m.DrinkDeck[j]
        if not valid(d) then return end
        ids[j]=d.DrinkID
    end
    if checkSet(ids) then return sorted(ids) end
end
local function setOffer(m,ids,ability)
    local have=offer(m)
    if not have or not checkSet(ids) then return end
    if identical(have,ids) then return true end
    local drinks={}
    for j=1,3 do
        local name=ids[j]==10 and "DA_Drink_0010" or "DA_Drink_0020"
        local asset=StaticFindObject("/Game/Bacchus/Gameplay/MainGame/Drink/"..name.."."..name)
        if not valid(asset) or asset.DrinkID~=ids[j] then return end
        drinks[j]=m:MakeDuplicatedDrinkDataAsset(asset)
        if not valid(drinks[j]) then return end
    end
    for j=1,3 do m.DrinkDeck[j]=drinks[j] end
    local board=ability and ability["Drink Board"]
    if valid(board) and #board["Spawned Drinks"]>0 then
        board:Hide()
        board:Show()
    end
    local bonus=viewport("WB_MainGame_DrinkDeckBonus_C")
    if bonus then bonus:Construct() end
    return identical(offer(m),ids)
end
local function deal(m,q)
    local w=viewport("WB_Choise_C")
    if not w then return end
    local a
    for _,candidate in ipairs(FindAllOf("GA_MainGameState_PlayDrinkToBoard_C") or {}) do
        if valid(candidate) and candidate.bIsActive and same(w,candidate["WB Choise"]) then
            a=candidate
            break
        end
    end
    if not a then return end
    local id=w:GetFullName()
    -- The first-level reroll can reuse its WB_Choise instance.
    if q.lastId~=id or q.dealNo~=a.RerollCount+1 then
        q.lastId=id
        q.dealNo=a.RerollCount+1
        q.changed=os.clock()
        q.deal=nil
        q.offer=w
        q.clicked=nil
    end
    if q.dealNo>1 and os.clock()-q.changed<0.58 then return end
    if q.first then
        q.deal=offer(m)
        return
    end
    if q.clicked then return end
    enable(w,false)
    q.locked=w
    if not paired(q) or peer[3]<q.dealNo or peer[3]>100 then return end
    local ids={peer[4],peer[5],peer[6]}
    if not checkSet(ids) then return end
    local event
    if peer[3]>q.dealNo then
        event=reroll
    else
        if not identical(q.deal,ids) or not identical(offer(m),ids) then
            if not setOffer(m,ids,a) then return end
            q.deal=ids
            log("synced offer "..table.concat(ids,","))
        end
        if peer[7]==1 and peer[8]==1 then
            q.opening=decode(peer)
            assert(q.opening,"invalid opening hand")
            event=play
        end
    end
    if event and os.clock()-q.changed>=0.32 then
        q.clicked=true
        unlockOffer(q)
        if event==play then q.play=true end
        w[event](w)
    end
end
-- Only time out a genuine glass selection, never a card target or discard.
local function clockPick(m,q,now)
    if not running("GA_MainGameState_SelectGlassPlayer_C") then q.deadline=nil return end
    local free={}
    for _,g in ipairs(board(m)) do if not reserved(q,g) and not valid(g.SelectedBy) and g:CanSelect() then free[#free+1]=g end end
    if #free==0 then return end
    q.deadline=q.deadline or now+30
    q.seconds=math.max(0,math.ceil(q.deadline-now))
    if q.seconds==0 then
        local g=free[math.random(#free)]
        local s=selection()
        g:ReceiveActorBeginCursorOver()
        if s then s:SetSelectedActor(g) end
        g:ReceiveActorOnClicked({KeyName=FName("LeftMouseButton")})
        q.deadline=nil
    end
    return q.seconds
end
-- The single-player suggestion can roll a different rule on each machine.
-- Select the same existing Double asset before the proposal UI is constructed.
-- Leave unrelated story rolls and other modes alone.
RegisterHook("/Script/Bacchus.BCS_MainGameSubsystem:SelectRandomFamSkillItem",function() end,function(ctx)
    if not active() or not round or not round.done or round.result then return end
    local m=ctx:get()
    if not valid(m) or not same(m,match()) then return end
    local asset=StaticFindObject("/Game/Bacchus/Gameplay/MainGame/SkillItem/FamSkill/DA_FamSkillItem_0001.DA_FamSkillItem_0001")
    if valid(asset) and asset.SkillItemID==1 then
        m.LastSuggestedFamSkill=asset
        m.LastSuggestedFamSkillPartner=nil
        log("opening rule Double")
        return asset
    end
end)

local function afterDrink(q,now)
    if q.result then return end
    if q.accepted or not viewport("WB_MainGame_SuggestFamRule_C") then return end
    local button=viewport("WB_Choise_C")
    if not button then return end
    for _,a in ipairs(FindAllOf("GA_MainGameState_SuggestChangeRules_C") or {}) do
        if valid(a) and a.bIsActive and same(a.WB_Choise,button) then
            local skill=a["Fam Skill Data"]
            if not valid(skill) then return end
            if skill.SkillItemID~=1 then leave("unexpected bartender rule "..tostring(skill.SkillItemID)) return end
            -- Keep the opening Double rule and all its native effects. Avoid
            -- independent rerolls that would apply different rules on each PC.
            enable(button,false)
            q.locked=button
            q.ruleAt=q.ruleAt or now+1.75
            if now>=q.ruleAt then
                enable(button,true)
                q.locked=nil
                q.accepted=true
                button[play](button)
                log("accepted Double "..q.turn)
            end
            return
        end
    end
end
local function seat(m)
    if game.seated then return end
    -- Returning profiles can take the vanilla shortcut directly to the first
    -- fight. Only the opening story command owns this prompt on this build.
    -- Never accept a save, settings or other generic confirmation dialog.
    if viewport("WB_Choise_C") and viewport("WB_MainGame_DrinkDeckBonus_C") then
        game.seated=true
        log("joined native deal")
        return
    end
    local confirm=viewport("WB_Setting_Confirm_C")
    if confirm and not game.intro then
        local message=confirm.MessageText:GetText():ToString()
        local intro=message:find("Пропустить сюжетные сцены",1,true) or
            (message:lower():find("skip",1,true) and message:lower():find("first",1,true))
        if intro then
            for _,cmd in ipairs(FindAllOf("BCS_ChobiCommand_WaitConfirm") or {}) do
                if valid(cmd) and same(cmd.ActiveDialog,confirm) then
                    game.intro=true
                    confirm:SubmitAnswer(true)
                    break
                end
            end
        end
        return
    end
    local skip=first("BCS_ChobiComicSkipSubsystem")
    if skip and skip:CanSkip() then skip:RequestSkip() return end
    if viewport("WB_ComicEvent_C") then return end
    if not viewport("WB_SearchMode_C") then return end
    if not game.sitAt then game.sitAt=os.clock()+1.8 return end
    if os.clock()<game.sitAt then return end
    local player=first("BP_Player_Search_C")
    if not player then return end
    player["End Search Mode"](player)
    game.seated=true
    if not m:Start(false) then leave("cannot start the duel") return end
    log("seated")
end
local function hud(h,phase,sec)
    if h then nativeUI(nil,h,"",game.role==1 and "Host" or "Bartender",phase,sec) end
end
local function backToTitle(newId)
    local pc=getpc()
    if not pc then return end
    releaseInputs()
    if progressionEnabled then nativeClearProfile() end
    restartId=newId
    menuKey,exitKey,againKey=nil,nil,nil
    if not newId then action("leave") end
    game,round,pending=nil,nil,nil
    StaticFindObject("/Script/Engine.Default__GameplayStatics"):OpenLevel(pc,FName("/Game/Bacchus/Maps/Boot"),true,"")
end
local function profileStatus()
    local p=progress.mine
    if not p then return "" end
    local xp=p.nextXp>=0 and (p.xp.." / "..(p.xp+p.nextXp).." XP") or (p.xp.." XP · "..tr("макс.","max"))
    return tr("Ур. ","Lv. ")..p.level.." · "..xp.." · "..tr("лимит ","limit ")..p.limit
end
local function savedStatus()
    local p=progress.mine
    if not p or not progress.oldLevel then return "" end
    local caption=tr("Сохранено · +","Saved · +")..progress.award.." XP"
    if p.level~=progress.oldLevel then caption=caption..tr(" · Ур. "," · Lv. ")..progress.oldLevel.." → "..p.level end
    if p.limit~=progress.oldLimit then caption=caption..tr(" · Лимит "," · Limit ")..progress.oldLimit.." → "..p.limit end
    if p.hand~=progress.oldHand then caption=caption..tr(" · Рука "," · Hand ")..progress.oldHand.." → "..p.hand end
    return caption
end
local function prepareProgress(m,q,h)
    local w=viewport("WB_Choise_C")
    if w and viewport("WB_MainGame_DrinkDeckBonus_C") then
        enable(w,false)
        q.locked=w
    end
    if progress.phase==1 then
        local rules=nativeProgressRules()
        if rules then writeProgress("rules",rules) end
    elseif progress.phase==2 and w and q.locked then
        if not game.pool and nativeApplyProfile(m,progress.mine,progress.other) and prepare(m,progress.mine) then
            local a,b=m.Player.DrinkerStatus,m.Bartender.DrinkerStatus
            if game.role==2 then a,b=b,a end
            local s=first("BCS_PlayerProgressSubsystem")
            game.applied={a.AlcoholMax,b.AlcoholMax,s:GetHandLimit(),#s.CurrentSkillItems}
            log("profile "..progress.generation.." "..progress.revision.." "..progress.mine.xp.." "..progress.mine.level.." "..progress.mine.limit.." "..progress.other.level.." "..progress.other.limit)
        end
        if game.applied then writeProgress("applied",game.applied) end
    elseif progress.phase==3 and game.pool then
        game.profileReady=true
        unlockOffer(q)
        return true
    end
    hud(h,progressMessage(game.role==1) or tr("Загружаем прогресс","Loading progression"))
end
local function run(m,h)
    local now=os.clock()
    if exitKey then
        if progressionEnabled and progress.phase==7 and not game.exitWithoutSave then
            exitKey=false
            game.exitWithoutSave=true
        else
            backToTitle()
            return
        end
    end
    if game.lost then
        hud(h,tr("Нет связи  F8  Меню","Offline  F8  Menu"))
        return
    end
    if game.finished then
        if progressionEnabled then
            if progress.epoch==game.progressEpoch and progress.generation~=game.generation and progress.phase==1 then
                backToTitle(game.id+1)
                return
            end
            if status~=3 then
                hud(h,tr("Связь потеряна · F8 Меню","Disconnected · F8 Menu"))
                return
            end
            if againKey then
                againKey=nil
                if progress.phase==6 then
                    if writeProgress("next") then game.again=true end
                elseif progress.phase==7 then
                    progressAction=nil
                    writeProgress("retry")
                end
            end
            local caption=progressMessage(game.role==1)
            if game.resultIncomplete then
                caption=tr("Не удалось подтвердить итог · F8 Меню","Could not confirm result · F8 Menu")
            end
            if progress.phase==7 and game.exitWithoutSave then
                caption=tr("F8 ещё раз, чтобы выйти без сохранения","Press F8 again to exit without saving")
            end
            if not caption and progress.phase==6 then
                caption=(game.resultLabel or "").." · "..savedStatus().."\n"..(game.again and tr("Ждём друга · F8 Меню","Waiting · F8 Menu") or
                    tr("F9 Реванш · F8 Меню","F9 Rematch · F8 Menu"))
            end
            hud(h,caption or tr("Сверяем результат","Checking result"))
            return
        end
        if status~=3 then leave("disconnected") return end
        if againKey then game.again=true againKey=nil end
        if game.again and peer[1]==game.id and peer[15]==1 then
            -- Both sides keep the ready snapshot on the wire through map load.
            -- Wait for the new host epoch before accepting picks for a rematch.
            publish()
            if not game.restartAt then game.restartAt=now+0.5 end
        end
        if game.again and (peer[1]==game.id+1 or (game.restartAt and now>=game.restartAt)) then
            backToTitle(game.id+1)
            return
        end
        if now-game.finished>4 then
            hud(h,game.again and tr("Ждём друга   F8  Меню","Waiting   F8  Menu") or
                tr("F9  Реванш   F8  Меню","F9  Rematch   F8  Menu"))
        end
        return
    end
    if status~=3 or role~=game.role then leave("disconnected") return end
    if not m then return end
    if not game.seated then seat(m) return end
    linkGameplay()
    if not game.renamed and (not progressionEnabled or game.profileReady) and valid(m.Board) and valid(m.Board.Widget) then
        local board=m.Board.Widget:GetUserWidgetObject()
        if valid(board) and valid(board.Score_Fam) and valid(board.Score_Fam.TextBlock_Name) then
            local name=game.role==1 and tr("Бармен","Bartender") or tr("Хост","Host")
            if progressionEnabled then name=name..tr(" · Ур. "," · Lv. ")..progress.other.level end
            board.Score_Fam.TextBlock_Name:SetText(FText(name))
            m.Board.Widget:RequestRenderUpdate()
            game.renamed=true
        end
    end
    local tut=viewport("BCS_TutorialDialogWidget")
    if tut and (not game.tutAt or now>game.tutAt) then
        game.tutAt=now+0.75
        tut:Confirm()
    end
    local q=turn(m)
    local p,b=m.Player.DrinkerStatus,m.Bartender.DrinkerStatus
    if progressionEnabled then
        if progress.epoch~=game.progressEpoch or progress.generation~=game.generation then leave("progress session changed") return end
        if not game.profileReady and not prepareProgress(m,q,h) then return end
    elseif not game.pool and viewport("WB_MainGame_DrinkDeckBonus_C") then
        prepare(m)
    end
    local hp,bp=p,b
    if game.role==2 then hp,bp=b,p end
    q.p,q.b,q.pmax,q.bmax=hp.AlcoholCurrent,bp.AlcoholCurrent,hp.AlcoholMax,bp.AlcoholMax
    if q.done and (p.bBusted or b.bBusted) then
        q.result=hp.bBusted and (bp.bBusted and 3 or 2) or 1
        -- The drink animations update the two scores on different frames.
        if not q.endAt then q.endAt=now+1.6 end
        if progressionEnabled and now>q.endAt+30 and not nativeFinishReady(m,q) then
            game.resultIncomplete=true
            game.finished=now
            log("terminal drink settlement timed out")
            return
        end
        if now>=q.endAt and (not progressionEnabled or nativeFinishReady(m,q)) then
            if progressionEnabled then
                local facts={q.turn,q.dealNo,q.reveal.digest,q.p,q.b,q.pmax,q.bmax,q.result,
                    hp.TotalAlcoholConsumed,bp.TotalAlcoholConsumed}
                if not writeProgress("final",facts) then return end
            end
            log("final "..q.p.." "..q.b.." winner "..q.result)
            game.finished=now
            local result=q.result==3 and tr("Ничья","Draw") or
                (q.result==game.role and tr("Победа","Victory") or tr("Поражение","Defeat"))
            game.resultLabel=result
            hud(h,result)
            return
        end
    end
    local label,seconds=""
    if pending then
        processPending(m,pending)
        if pending then label=q.first and (game.role==1 and tr("Ход бармена","Bartender’s turn") or tr("Ход хоста","Host’s turn")) or tr("Подсчёт","Resolving") end
    elseif q.done then afterDrink(q,now)
    elseif not q.play then
        deal(m,q)
        if not q.first then label=game.role==2 and tr("Ход хоста","Host’s turn") or tr("Ход бармена","Bartender’s turn")
        elseif q.deal then label=tr("Ваша раздача","Your deal") end
        if progressionEnabled and q.turn==1 then label=label.."\n"..profileStatus() end
    elseif q.shuffled then
        syncShuffle(m,q)
        gateGlass(m,q)
        seconds=clockPick(m,q,now)
        if seconds then
            label=tr("Выбирай","Choose a glass")
            if q.reserved and q.reserved~=0 then
                local open={}
                for i=1,3 do
                    if valid(q.slots[i]) and not has(q.reserved,i) and not valid(q.slots[i].SelectedBy) then open[#open+1]=i end
                end
                if #open>0 then label=tr("Свободно ","Available ")..table.concat(open,", ") end
            end
        end
    end
    hud(h,label,seconds)
end
local function message()
    if status==1 then return tr("Ожидание соперника\nКод в буфере обмена","Waiting for a friend\nCode copied")
    elseif status==2 then return tr("Подключение…","Connecting…")
    elseif status==3 then return tr("Соперник найден","Opponent connected")
    elseif status==4 then return tr("Связь прервана","Disconnected")
    elseif status==5 then return tr("Скопируй код комнаты","Copy a room code first")
    elseif status==6 then return tr("Проверь Steam и сеть","Check Steam and network")
    elseif status==7 then return tr("Буфер обмена занят","Clipboard unavailable")
    elseif status==8 then return tr("Нужна та же версия мода и игры","Use the same mod and game build")
    elseif status==9 then return tr("Добавьте хоста в друзья Steam","Add the host as a Steam friend")
    elseif status==10 then return tr("Войдите с другого аккаунта Steam","Use a different Steam account") end
    return ""
end
local function title(t)
    language()
    local caption=progressionEnabled and status==3 and (progressMessage(role==1) or tr("Загружаем прогресс","Loading progression")) or message()
    local click,visible=nativeUI(t,nil,caption)
    if progressionEnabled and againKey and role==1 and (progress.phase==9 or progress.phase==7) then
        againKey=nil
        progressAction=nil
        writeProgress(progress.phase==9 and "recover" or "retry")
    end
    local cmd=click or menuKey
    menuKey=nil
    if not visible and not restartId then return end
    if cmd then game,round,restartId=nil,nil,nil action(cmd) return end
    if status~=3 or (role~=1 and role~=2) then return end
    local id=restartId or (role==1 and tonumber(token:sub(1,7),16)+1 or peer[1])
    if not id or id<1 or id>300000000 then return end
    if progressionEnabled and (progress.phase<1 or progress.phase>3) then return end
    if not game then
        game={id=id,role=role,generation=progress.generation,progressEpoch=progress.epoch}
        publish()
        log("linked "..role)
    end
    if not game.started and ((role==2 and not restartId) or peer[1]==id) then
        restartId=nil
        game.started=os.clock()
        nativeUI(nil,nil)
        t:OnDifficultySelected(0)
    end
end
local function tick()
    read()
    readProgress()
    local t=viewport("WB_Title_C")
    if game and game.started and t and os.clock()-game.started>10 then
        if progressionEnabled then nativeClearProfile() end
        game,round,pending=nil,nil,nil
        action("leave")
    elseif t and not (game and game.started) then
        title(t)
    elseif game and game.started then
        run(match(),viewport("WB_MainGame_C"))
    end
    if game or not restartId then publish() end
end
RegisterKeyBind(Key.F9,function()
    if (game and game.finished) or (progressionEnabled and role==1 and (progress.phase==9 or progress.phase==7)) then againKey=true end
end)
for k,v in pairs({F5="host",F6="join",F8="leave"}) do
    RegisterKeyBind(Key[k],function()
        if not (game and game.started) then menuKey=v
        elseif v=="leave" then exitKey=true end
    end)
end
-- UE4SS 4 supports a recurring callback on EngineTick. Keep Lua/UMG state
-- exclusively on that thread, including map transitions and disposal.
local update=guarded(tick)
LoopInGameThreadWithDelay(42,function()
    update()
    return false
end)
