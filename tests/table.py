"""Run with Python and lupa 2.6. Executes the Lua rules embedded in the game script."""
from pathlib import Path
from lupa.lua54 import LuaRuntime

L = LuaRuntime()
code = (Path(__file__).resolve().parents[1]/"src"/"main.lua").read_text(encoding="utf-8")
L.compile(code)
r=code[code.index("local function opener"):code.index("local function publish")]
L.execute("local game,round,status,peer\n"+r+"""
local function layout(mask,bell,alive)
 local t={mask=mask,bell=bell,current=2,limit=15}
 for i=1,3 do if has(alive,i) then t[i]={id=20,alc=5,mul=1000} else t[i]={id=0,alc=0,mul=0} end end
 return t
end
local num=0
for n=1,200 do
 assert(opener(n)==1+(n-1)%2)
 game={id=n}
 for i=0,6 do for j=0,6 do for l=1,7 do for x=0,1 do for y=0,1 do
  local first,last=layout(i,x,7),layout(j,y,l)
  last[1].alc = last[1].id==0 and 0 or n
  last[2].mul = last[2].id==0 and 0 or 1000*(n%4+1)
  round={turn=n,lock=first,dealNo=1}
  local v={}
  for p in pack():gmatch("%d+") do table.insert(v,tonumber(p)) end
  assert(#v==28 and v[18]==opener(n) and v[9]==0 and v[10]==0)
  local a,b=resolveTable(decode(v),last)
  if i&j~=0 or j&l~=j then assert(not a)
  else
   assert(a&b==0 and a&l==a and b&l==b and a&i==i&l and b&j==j)
   assert(count(a)<=2 and count(b)<=2)
   if x==0 then assert(b==j) end
   if y==0 then assert(a==i&l) end
   num=num+1
  end
 end end end end end
end
local a,b=layout(1,1,7),layout(2,0,7)
local x,y=resolveTable(a,b)
assert(x==1 and y==6)
a.bell=0 b.bell=1 x,y=resolveTable(a,b) assert(x==5 and y==2)
b[1].mul=2000
assert(digest(a,x,y)~=digest(b,x,y))
-- Detect a stale first lock, malformed drink IDs, phantom glasses and
-- a late Bell when all three slots are already spoken for.
assert(resolveTable(layout(1,0,3),layout(2,1,7))==nil)
assert(resolveTable(layout(3,0,7),layout(1,0,7))==nil)
assert(resolveTable(layout(1,0,7),layout(2,0,5))==nil)
local bad=layout(1,0,7)
bad[1].id=99
assert(not validate(bad))
x,y=resolveTable(layout(3,0,7),layout(4,1,7))
assert(x==3 and y==4)
x,y=resolveTable(layout(1,1,7),layout(2,1,7))
assert(x==1 and y==6)
x,y=resolveTable(layout(1,0,7),layout(0,0,6))
assert(x==0 and y==0)
round={turn=2,dealNo=1,lock=layout(1,0,7),reveal={delta=-2,gift=0,digest=123}}
local fields={}
for p in pack():gmatch("%d+") do table.insert(fields,tonumber(p)) end
assert(fields[10]==998 and fields[11]==1000 and fields[28]==123)
print("PASS table cases",num)
""")

# Execute the same late-pick reconciliation used by the game with tiny
# actor stand-ins. A frozen first-hand calculation must fail these oracles.
preview = code[code.index("local function chosen"):code.index("local function adjust")]
fixtures = """
local function valid(g) return g~=nil end
local function mirrorScore() end
local function log() end
local function publish() end
local function capture(q,m) return q.table end
local function applyTable(m,q,t)
    q.table=t
    for i=1,3 do
        local g=q.slots[i]
        g.DrinkData.Alcohol=t[i].alc
        g.EffectToDrink.Multiplier=t[i].mul/1000
    end
end
local function layout(mask)
    local t={mask=mask, limit=15, current=2,bell=0}
    for i=1,3 do t[i]={id=20,alc=5,mul=1000} end
    return t
end
"""
oracle = """
local s={DrinkResultEffects={}}
local m={Player={DrinkerStatus=s}}
function s:PreviewAlcoholDelta(drinks,mods)
    local sum=0
    for i,d in ipairs(drinks) do sum=sum+math.floor(d.Alcohol*mods[i].Multiplier) end
    return sum
end
for slot=1,3 do
    for target=1,3 do
        local first,last=layout(bit(slot)),layout(bit(slot%3+1))
        local q={turn=3,first=true,slots={},lock=first}
        for i=1,3 do q.slots[i]={DrinkData={},EffectToDrink={}} end
        applyTable(m,q,first)
        last[target].mul=2000
        finalPreview(m,q,{},last)
        assert(q.reveal.delta==(slot==target and 10 or 5),"late multiplier")
        last[target].id=40
        last[target].alc=9
        last[target].mul=1000
        finalPreview(m,q,{},last)
        assert(q.reveal.delta==(slot==target and 9 or 5),"late coin")
    end
end
"""
L.execute(r + fixtures + preview + oracle)
stale = preview.replace("applyTable(m,q,last)", "q.table=last")
assert stale != preview
from lupa.lua54 import LuaError
try:
    L.execute(r + fixtures + stale + oracle)
except LuaError as error:
    assert "late multiplier" in str(error)
else:
    raise AssertionError("failed to detect a frozen first choice")
print("PASS position-specific effects and stale table mutation")
