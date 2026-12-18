-- Version 27263398. Read the game's normal difficulty curve at runtime.
-- The campaign stores raw XP. The game uses the same effective XP in Normal.
local function nativeProgressRules()
    local s=FindFirstOf("BCS_PlayerProgressSubsystem")
    if not s or not s:IsValid() then return end
    local source=s.PlayerLevelDataTable
    if not source or not source:IsValid() then return end
    local thresholds=s:GetCumulativeXPTable(0)
    local levels=s:GetMaxPlayerLevel()
    if #thresholds==0 then return end
    assert(#thresholds==levels,"native progression length")
    local rows={}
    for key,row in pairs(source:GetRowMap()) do
        local level=tonumber(tostring(key))
        if level and level>=1 and level<=levels then
            -- The duel starts with two cards at level one. Preserve that rule
            -- and add the extra cards granted by the level table.
            local hand=row.HandLimit
            rows[level]={thresholds[level]:get(),row.AlcoholMax,hand,math.min(hand,2+row.TrickCount)}
        end
    end
    local previous=-1
    -- XP award ratio 1:1, first level 1, then four values per level.
    local wire={1,1,1}
    for level=1,levels do
        local row=assert(rows[level],"missing native progression row")
        assert(row[1]>previous and row[2]>=1 and row[2]<=100 and row[3]>=2 and row[4]>=2,
            "invalid native progression row")
        previous=row[1]
        for _,value in ipairs(row) do wire[#wire+1]=value end
    end
    assert(rows[1][1]==0,"invalid native starting XP")
    return wire
end

local progressionProjection
local nativeRound

local function nativeClearProfile()
    nativeRound=nil
    if not progressionProjection then return end
    local subsystem=progressionProjection.subsystem
    if subsystem:IsValid() and subsystem.BaseHandLimit==progressionProjection.applied then
        subsystem.BaseHandLimit=progressionProjection.previous
    end
    progressionProjection=nil
end

local function nativeApplyProfile(m,mine,other)
    local s=FindFirstOf("BCS_PlayerProgressSubsystem")
    if not s or not s:IsValid() then return end
    assert(s:GetDifficulty()==0,"unexpected duel difficulty")
    nativeClearProfile()
    progressionProjection={subsystem=s,previous=s.BaseHandLimit,applied=mine.hand}
    s.BaseHandLimit=mine.hand
    local p,b=m.Player.DrinkerStatus,m.Bartender.DrinkerStatus
    p:SetAlcoholMax(mine.limit)
    b:SetAlcoholMax(other.limit)
    assert(p.AlcoholMax==mine.limit and b.AlcoholMax==other.limit,"duel limits not applied")
    return s:GetHandLimit()
end

local function nativeTrackRound(m,q,ownCount,otherCount)
    nativeRound={
        round=q,
        own=m.Player.DrinkerStatus:GetAddress(),
        other=m.Bartender.DrinkerStatus:GetAddress(),
        ownCount=ownCount,
        otherCount=otherCount,
        ownSeen=0,
        otherSeen=0,
    }
end

local function nativeFinishReady(m,q)
    local t=nativeRound
    return t and t.round==q and t.own==m.Player.DrinkerStatus:GetAddress()
        and t.other==m.Bartender.DrinkerStatus:GetAddress()
        and t.ownSeen==t.ownCount and t.otherSeen==t.otherCount
end

RegisterHook("/Script/Bacchus.BCS_DrinkerStatusComponent:Drink",function(ctx,drinks)
    local t=nativeRound
    if not t then return end
    local id=ctx:get():GetAddress()
    if id==t.own or id==t.other then t.pending=#drinks:get() end
end,function(ctx)
    local t=nativeRound
    if not t or not t.pending then return end
    local id=ctx:get():GetAddress()
    if id==t.own then t.ownSeen=t.ownSeen+t.pending
    elseif id==t.other then t.otherSeen=t.otherSeen+t.pending
    else return end
    t.pending=nil
end)
