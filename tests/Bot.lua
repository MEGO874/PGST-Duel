-- Appended only to both disposable game copies by tests/game.ps1.
local side=os.getenv("PGST_QA_SIDE")
local qaDir=os.getenv("PGST_QA_ROOT").."/"
local scenario=os.getenv("PGST_QA_SCENARIO")
local host=side=="A"
local startedAt,menuStep,boot,when,played,picked,asked,check,rotated,pass,duels
local function record(...)
    local f=assert(io.open(qaDir..side..".log","a"))
    f:write(table.concat({...}," ").."\n")
    f:close()
end
local function shot()
    local pc=getpc()
    if os.getenv("PGST_QA_SCREEN")=="1" and pc then
        StaticFindObject("/Script/Engine.Default__KismetSystemLibrary"):ExecuteConsoleCommand(pc,"shot showui",pc)
    end
end
local function pressMenu(t,index)
    local rootPanel=t.WidgetTree.RootWidget
    local pos=rootPanel:GetChildrenCount()-5+index
    local w=rootPanel:GetChildAt(pos)
    assert(w:IsVisible() and w:GetIsEnabled(),"menu button unreachable")
    record("menu",index,w.NavText:GetText():ToString())
    w:OnButtonPressed()
    w:OnButtonReleased()
end
local fixture=({cards=1,power=3,bell=5,coin=7,kiss=9,early=5,late=5,miss=5,breakfirst=6})[scenario]
local sequence={{5,1},{3,4},{7,8},{1,2},{6,1},{1,5},{9,10}}
local finalStatus
local function checkMatch()
    if not game then
        local w=viewport("WB_LanguageSelect_C")
        if w then
            first("BCS_UserSettingsSubsystem"):SaveCurrentLanguageIfNotSaved()
            w:RemoveFromParent()
            first("BCS_AsyncAction_FirstLanguageSelect"):HandleLanguageDecided()
            return
        end
        w=viewport("WB_Boot_C")
        if w and not boot then boot=true w:OnLogoMovieFinished(true) return end
        local t=viewport("WB_Title_C")
        if not t or menuStep==2 then return end
        if not startedAt then startedAt=os.clock()+0.8 return end
        if os.clock()<startedAt then return end
        if not menuStep then
            pressMenu(t,0)
            menuStep=1
            startedAt=os.clock()+0.65
            return
        end
        if scenario=="exit" then
            if menuStep==1 then
                menuStep=3
                t.Button_Exit:OnButtonPressed()
                t.Button_Exit:OnButtonReleased()
                local event
                pcall(function() t:GetClass():ForEachFunction(function(fn)
                    local name=fn:GetFName():ToString()
                    if name:find("Exit") or name:find("Quit") then record("event",name) end
                    if name:find("Button_Exit") and (name:find("OnPressed") or name:find("OnClicked")) then event=name end
                end) end)
                if event then t[event](t) else t.Button_Exit:OnButtonClicked() end
                startedAt=os.clock()+1.25
                return
            end
            local confirm=viewport("WB_Setting_Confirm_C")
            if confirm then
                local msg=confirm.MessageText:GetText():ToString()
                record("confirm",msg)
                assert(msg:find("выйти") or msg:find("Выйти") or msg:lower():find("quit") or msg:lower():find("exit"),"unknown dialog")
                confirm:SubmitAnswer(true) startedAt=os.clock()+1.25 return
            end
            local panel=t.WidgetTree.RootWidget
            for i=1,5 do assert(not panel:GetChildAt(panel:GetChildrenCount()-i):IsVisible(),"visible on exit") end
            shot()
            menuStep=2
            record("hidden")
            return
        end
        if not host then
            local f=io.open(os.getenv("PGST_TEST_CODE_FILE"),"r")
            if not f then return end
            local value=f:read("*a") f:close()
            if #value<30 then return end
        end
        shot()
        pressMenu(t,host and 1 or 2)
        menuStep=2
        return
    end
    if game.lost then
        if (scenario=="drop" or scenario=="campaign-drop") and not pending then
            if not check then record("released") check=true end
        else error("connection lost "..game.lost) end
        return
    end
    if not game.seated or not round then return end
    local m=match()
    if not m then return end
    local q=round
    if finalStatus and finalStatus.id==game.id and (q.turn>finalStatus.turn or game.finished) then
        local h,b=m.Player.DrinkerStatus,m.Bartender.DrinkerStatus
        if not host then h,b=b,h end
        record("settled",finalStatus.turn,h.AlcoholCurrent,b.AlcoholCurrent)
        finalStatus=nil
    end
    if q.done and not q.tracked then
        q.tracked=true
        finalStatus={id=game.id,turn=q.turn}
    end
    if not duels or game.id~=duels then
        assert(status==3 and game.role==(host and 1 or 2),"wrong seats")
        assert(m:GetFullName():find("LV_Sandbox_MainGame",1,true),"wrong map")
        record("linked",game.role)
        duels=game.id
        played,picked,asked,check,rotated,when,pass=0,0,0,nil,nil,nil,nil
    end
    if game.finished and not pass then
        record("end",q.turn,q.p,q.pmax,q.b,q.bmax,q.result)
        shot()
        pass=true
        if scenario=="rematch" then againKey=true end
        return
    end
    if game.finished then
        if scenario=="progression" and progress.phase==6 and not game.qaSaved then
            game.qaSaved=true
            record("saved",progress.revision,progress.mine.xp,progress.mine.level,progress.mine.limit,progress.award)
            againKey=true
        end
        return
    end
    if progressionEnabled and game.pool and not game.qaProfile then
        game.qaProfile=true
        record("profile",game.generation,progress.revision,progress.mine.xp,progress.mine.level,
            progress.mine.limit,progress.other.level,progress.other.limit)
    end
    if progressionEnabled and not game.profileReady then return end
    if paired(q) and not q.ready then
        assert(peer[9]==0 and peer[10]==0 and peer[11]==0,"premature preview")
        if peer[8]==0 then
            for k=16,27 do if k~=18 then assert(peer[k]==0,"hover or slot leak") end end
        end
    end
    if not q.first and q.shuffled then assert(q.opening,"out of turn") end
    if q.ready and not q.reported then
        q.reported=true
        record("ready",q.turn,q.lock.mask,q.lock.bell)
        for i=1,3 do local d=q.lock[i] record("slot",q.turn,i,d.id,d.alc,d.mul) end
    end
    local s=first("BCS_PlayerProgressSubsystem")
    local pair=scenario=="suite" and sequence[q.turn]
    if pair then fixture=pair[1] end
    if (q.turn==1 or pair) and q.deal and not q.play and not q.arranged and fixture then
        q.arranged=true
        local id=host and fixture or fixture+1
        if scenario=="early" or scenario=="miss" then id=host and 5 or 1 end
        if scenario=="late" then id=host and 1 or 5 end
        if scenario=="breakfirst" then id=host and 6 or 1 end
        if pair then
            id=pair[q.first and 1 or 2]
            record("fixture",q.turn,id)
            m.Player.DrinkerStatus:SetAlcoholMax(60)
        end
        if id==5 and scenario~="bell" then
            for _,e in ipairs(FindAllOf("BP_SkillEffect_SelectGlassTwice_Fam_C") or {}) do
                if valid(e) and e:GetFullName():find("DA_SkillItemV2_0005",1,true) then
                    e.RandomPercent=(scenario=="miss" or pair and q.turn==1) and 0 or 100
                    record("bell chance",e.RandomPercent)
                end
            end
        end
        m.Player.DrinkerStatus:SetCurrentAlcohol(pair and id==9 and 59 or (pair and id==3 and 8 or (fixture==9 and 14 or 10)),false)
        s:ClearCurrentSkillItems()
        s:AddCurrentSkillItem(skill(id))
        if id==10 then s:AddCurrentSkillItem(skill(3)) end
    end
    if scenario~="rematch" and not game.accelerated then
        StaticFindObject("/Script/Engine.Default__GameplayStatics"):SetGlobalTimeDilation(getpc(),3)
        game.accelerated=true
    end
    if q.first and (scenario=="power" or scenario=="long" or scenario=="progression" or pair) and q.deal and not q.play and not q.fixture and os.clock()-q.changed>0.4 then
        local a=running("GA_MainGameState_PlayDrinkToBoard_C")
        if a and same(a["WB Choise"],q.offer) then
            local ids=(scenario=="power" or scenario=="progression" or (pair and q.turn==2)) and {20,20,20} or {10,10,10}
            assert(setOffer(m,ids,a),"offer fixture")
            q.fixture=true q.deal=ids
        end
    end
    if q.first then
        if q.deal and not q.play and played~=q.turn and os.clock()-q.changed>1.3 and not viewport("BCS_TutorialDialogWidget") then
            local w=viewport("WB_Choise_C")
            if not w then return end
            if scenario=="reroll" and not rotated then
                rotated=true
                w[reroll](w)
                record("reroll")
                return
            end
            if scenario=="reroll" and q.turn==1 and q.dealNo==1 then return end
            record("deal",q.turn,q.dealNo,table.concat(q.deal,","))
            w[play](w)
            played=q.turn
        end
    end
    local w=viewport("WB_MainGame_BeforeStart_V2_C")
    if w and w.bDiscardMode and viewport("WB_MainGame_DrawCard_C") then
        local d=w.DiscardSelection
        if not valid(d) or #d.AvailableItems==0 then return end
        q.discardAt=q.discardAt or os.clock()+0.8
        if os.clock()<q.discardAt then return end
        if not d:CanConfirm() then
            for i=1,#d.AvailableItems do
                local card=d.AvailableItems[i]
                if valid(card) and not d:IsSelected(card) then d:Toggle(card) w:RefreshDiscardVisuals() break end
            end
        end
        if d:CanConfirm() and w:ConfirmDiscard() then record("discard",q.turn) end
        return
    end
    if q.done and not q.logged1 then
        q.observed=q.observed or os.clock()
        if os.clock()-q.observed>3 and not q.traced then
            q.traced=true
            local names={}
            for _,ac in ipairs(FindAllOf("GameplayAbility") or {}) do
                if valid(ac) and ac.bIsActive and ac:GetFullName():find("MainGame") then names[#names+1]=ac:GetClass():GetFName():ToString() end
            end
            record("stall",table.concat(names,",")) shot()
        end
    end
    if not q.shuffled or pending or q.done or os.clock()-q.shuffled<1.6 then return end
    local a=running("GA_MainGameState_SelectTrickCard_C")
    if a and not q.passed and w then
        q.passed=true
        shot()
        if fixture and (q.turn==1 or pair) then
            local c=s.CurrentSkillItems[1]
            assert(m:CanUseTrick(c,{}),"cannot play card")
            if c.SkillItemID==10 then q.targeted=true q.clickedAt=os.clock() end
            record("card",c.SkillItemID)
            a:OnSelected_Card(c)
        else
            w["BndEvt__WB_MainGame_BeforeStart_V2_WB_ChoiseHandItem_Right_K2Node_ComponentBoundEvent_1_OnPressedRight__DelegateSignature"](w)
            record("pass",q.turn,#s.CurrentSkillItems)
        end
        return
    end
    if not host and (scenario=="timeout" or scenario=="drop" or scenario=="campaign-drop") then return end
    if not q.slots then return end
    if q.choosing and not q.checked then
        for i=1,3 do
            local prop=q.slots[i]
            if valid(prop) and reserved(q,prop) then
                record("reserved",q.turn,i,tostring(prop:CanSelect()))
                assert(not prop:CanSelect(),"reserved drink still available")
            end
        end
        q.checked=true
    end
    if q.clickedAt and os.clock()-q.clickedAt<1.1 then return end
    if a and q.targeted then
        if os.clock()-q.clickedAt>4 and w then
            shot()
            q.clickedAt=os.clock()
            local desc=""
            for _,ui in ipairs(FindAllOf("UserWidget") or {}) do
                if valid(ui) and ui:IsInViewport() and ui:IsVisible() then desc=desc.." "..ui:GetClass():GetFName():ToString() end
            end
            record("follow",#s.CurrentSkillItems,desc)
            local flip=viewport("WB_CoinFlip_C")
            if flip and not q.flipped then
                local effect=running("GA_SkillEffect_SelectGlass_ChangeDrinkByCoinflip_C")
                if not effect or not same(effect["WB CoinFlip"],flip) then return end
                q.flipped=true
                effect:OnNext_10400D394E25648B290DC0BE82B7438F()
                record("flip")
                return
            end
            if #s.CurrentSkillItems>0 and not viewport("WB_MainGame_RunSkill_C") then
                w["BndEvt__WB_MainGame_BeforeStart_V2_WB_ChoiseHandItem_Right_K2Node_ComponentBoundEvent_1_OnPressedRight__DelegateSignature"](w)
            end
        end
        return
    end
    if not running("GA_MainGameState_SelectGlassPlayer_C") and not (a and q.passed) then return end
    for j=0,2 do
        local start=a and 0 or (q.first and 0 or 1)
        if (q.attempts or 0)>1 then start=start+1 end
        if scenario=="bell" and a and not q.first then start=2 end
        local i=(start+j)%3+1
        local g=q.slots[i]
        if valid(g) and g:CanSelect() and not reserved(q,g) and not valid(g.SelectedBy) then
            if a and q.targeted then return end
            if q.hover~=i then
                q.hover=i
                g:ReceiveActorBeginCursorOver()
                selection():SetSelectedActor(g)
                shot()
                q.clickedAt=os.clock()-0.65
                return
            end
            selection():SetSelectedActor(g)
            if q.attempts then record("click",i,tostring(g.bIsFocusing),tostring(g.WaitSelectForSkill),tostring(g.bSelectableByScript),tostring(selection():IsSelectionEnabled())) end
            g:ReceiveActorOnClicked({KeyName=FName("LeftMouseButton")})
            if a then q.targeted=true end
            q.attempts=(q.attempts or 0)+1
            q.clickedAt=os.clock()
            if q.attempts<=4 then shot() end
            record(a and "target" or (host and "host" or "guest"),q.turn,i)
            return
        end
    end
end
RegisterHook("/Script/Bacchus.BCS_GlassPlacementHandler:TakeSelectedGlass",function(self,who)
    local m=match()
    if not m or not round then return end
    local d=who:get()
    local role=same(m.Player,d) and game.role or 3-game.role
    if round["logged"..role] then return end
    round["logged"..role]=true
    local drinks,mods={},{}
    for _,g in ipairs(board(m)) do
        if same(g.SelectedBy,d) then
            drinks[#drinks+1]=g.DrinkData
            mods[#mods+1]={Multiplier=g.EffectToDrink.Multiplier}
        end
    end
    local delta=#drinks>0 and d.DrinkerStatus:PreviewAlcoholDelta(drinks,mods) or 0
    record("drink",round.turn,role,delta)
    record("number",round.turn,role,#drinks)
end)
local real=update
local fail
update=function()
    real()
    if fail then return end
    local ok,err=pcall(checkMatch)
    if not ok then fail=true record("FAIL",tostring(err)) end
end
