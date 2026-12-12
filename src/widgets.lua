-- Loaded in the same game-thread script as the duel state machine.
-- Each widget belongs to the active native title or table. No viewport overlay.
local nativeUI
do
    local menu, board
    local function ok(w) return w and w:IsValid() end
    local function show(w,visible)
        local v=visible and 0 or 1
        if w:GetVisibility()~=v then w:SetVisibility(v) end
    end
    local function attach(parent,widget,ax,ay,x,y)
        local s=parent:AddChildToCanvas(widget)
        s:SetAnchors({Minimum={X=ax,Y=ay},Maximum={X=ax,Y=ay}})
        s:SetAlignment({X=ax,Y=0})
        s:SetPosition({X=x,Y=y})
        return s
    end
    local function text(owner,source,size)
        local w=StaticConstructObject(StaticFindObject("/Script/UMG.TextBlock"),owner.WidgetTree)
        w:SetFont(source.Font)
        w:SetFontSize(size)
        w:SetColorAndOpacity(source.ColorAndOpacity)
        w:SetVisibility(3) -- HitTestInvisible, including when the cursor is over the text.
        return w
    end
    local function isRussian()
        local lib=StaticFindObject("/Script/Engine.Default__KismetInternationalizationLibrary")
        return lib:GetCurrentLanguage():ToString():sub(1,2)=="ru"
    end
    -- Read a component event only for the new, separately constructed widgets.
    -- None of the original buttons or their handlers are rebound.
    RegisterHook("/Script/UINavigation.UINavComponent:OnButtonPressed",function(self)
        if not menu or not menu.active then return end
        local button=self:get()
        if not ok(button) then return end
        if button:GetAddress()==menu.exit then
            menu.exiting=true
            menu.active=false
            for _,w in ipairs(menu.buttons) do show(w,false) end
            show(menu.label,false)
            return
        end
        local cmd=menu.actions[button:GetAddress()]
        if cmd and button:IsVisible() then menu.pressed=cmd end
    end)
    local function panelVisible(title)
        if not title:IsVisible() or not title.Button_NewGame:GetIsEnabled() then return false end
        local w=title.Button_Exit
        while ok(w) do
            if not w:IsVisible() or w:GetRenderOpacity()<0.02 then return false end
            w=w:GetParent()
        end
        return not (ok(title.FadeOut) and title:IsAnimationPlaying(title.FadeOut))
    end
    local function createMenu(title)
        local root=title.WidgetTree.RootWidget
        local source=title.Button_Discord
        local style=title.Button_DeleteSaveGame
        local ui=StaticFindObject("/Script/UMG.Default__WidgetBlueprintLibrary")
        local cls=StaticFindObject("/Game/Bacchus/Art/UI/UINav/WB_UINavButton_Text.WB_UINavButton_Text_C")
        local pc=title:GetOwningPlayer()
        if not (ok(root) and ok(source) and ok(style) and ok(cls) and ok(pc)) then return end
        local m={id=title:GetFullName(),exit=title.Button_Exit:GetAddress(),buttons={},actions={},open=false}
        local width,height=style["In Width Override"],style["In Height Override"]
        for i,cmd in ipairs({"duel","host","join","leave"}) do
            local w=ui:Create(pc,cls,pc)
            w["In Width Override"]=width
            w["In Height Override"]=height
            local slot=attach(root,w,1,0.5,-160,-44+76*(i-1))
            slot:SetSize({X=width,Y=height})
            w.bUseTextColor=false
            w.NavButton:SetStyle(source.NavButton.WidgetStyle)
            w.NavText:SetColorAndOpacity(source.NavText.ColorAndOpacity)
            w.NavText:SetFontSize(style.NavText:GetFontSize())
            m.actions[w:GetAddress()]=cmd
            m.buttons[i]=w
            show(w,i==1)
        end
        m.label=text(title,source.NavText,25)
        m.label:SetJustification(2)
        local slot=attach(root,m.label,1,0.5,-160,-64)
        slot:SetAlignment({X=1,Y=1})
        slot:SetAutoSize(true)
        return m
    end
    local function updateMenu(title,status)
        if not menu or menu.id~=title:GetFullName() then menu=createMenu(title) end
        local m=menu
        if not m then return end
        local visible=panelVisible(title)
        if m.exiting then
            if not visible then m.faded=true end
            if visible and m.faded then m.exiting,m.faded=nil,nil end
        end
        m.active=visible and not m.exiting
        local command=m.pressed
        m.pressed=nil
        if not m.active then command=nil end
        if command=="duel" then
            m.open=not m.open
            command=nil
        elseif command=="leave" then
            m.open=false
        end
        if status~=m.status then
            if status~="" then m.open=true end
            m.status=status
            m.label:SetText(FText(status))
        end
        local ru=isRussian()
        if m.ru~=ru then
            m.ru=ru
            local captions=ru and {"Дуэль","F5   Создать в Steam","F6   Войти по коду","F8   Отмена"}
                or {"Duel","F5   Host on Steam","F6   Join with code","F8   Cancel"}
            for i,w in ipairs(m.buttons) do w:SetText(FText(captions[i])) end
        end
        for i,w in ipairs(m.buttons) do show(w,m.active and (i==1 or m.open)) end
        local vis=(m.active and status~="") and 3 or 1
        if m.label:GetVisibility()~=vis then m.label:SetVisibility(vis) end
        return command,m.active
    end
    local function makeBoard(hud)
        local root=hud.SelectGlassGuide.WidgetTree.RootWidget
        for i=0,root:GetChildrenCount()-1 do
            local w=root:GetChildAt(i)
            if w:GetFName():ToString()=="TextBlock_Guide" then
                -- During the bartender animation the camera pulls back and the
                -- glasses occupy the guide's usual location. Use the clear corner.
                local label=text(hud,w,26)
                attach(hud.CanvasPanel_0,label,0,0,60,104):SetAutoSize(true)
                return {id=hud:GetFullName(),guide=w,original=w:GetText():ToString(),
                    size=w:GetFontSize(),label=label,checked=0}
            end
        end
    end
    local function updateBoard(hud,role,phase,seconds)
        if not board or board.id~=hud:GetFullName() then board=makeBoard(hud) end
        local b=board
        if not b then return end
        if b.checked~=os.time() then
            b.checked=os.time()
            -- Direct seating can leave the exploration prompt floating over the glasses.
            for _,prompt in ipairs(FindAllOf("WB_InteractInputButton_C") or {}) do
                if ok(prompt) and prompt:IsInViewport() and prompt:IsVisible() then prompt:SetVisibility(1) end
            end
        end
        local active=phase~="" and role~=""
        local usePlate=active and seconds==nil and hud.SelectGlassGuide.bIsShown
        local plate=usePlate and (role.."     "..phase) or b.original
        local caption=""
        if active and not usePlate then
            local time=""
            if seconds then
                local s=math.max(0,math.floor(seconds))
                time=string.format("    %d:%02d",s//60,s%60)
            end
            caption=role..time.."\n"..phase
        end
        if plate~=b.plate then
            b.guide:SetFontSize(usePlate and math.min(b.size,1100/(utf8.len(plate) or #plate)) or b.size)
            b.guide:SetText(FText(plate))
            b.plate=plate
        end
        if caption~=b.caption then
            b.label:SetText(FText(caption))
            b.caption=caption
        end
    end
    nativeUI=function(title,hud,status,role,phase,seconds)
        if ok(title) then return updateMenu(title,status or "") end
        if menu and menu.active then
            menu.active=false menu.pressed=nil
            for _,w in ipairs(menu.buttons) do if ok(w) then show(w,false) end end
            if ok(menu.label) then show(menu.label,false) end
        end
        if ok(hud) then updateBoard(hud,role or "",phase or "",seconds) end
    end
end
