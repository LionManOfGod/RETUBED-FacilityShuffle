from pathlib import Path
import sys,UnityPy,json
root=Path(__file__).resolve().parents[2]
import os
os.chdir(root)
out=Path(__file__).resolve().parent

sys.path.insert(0,'app/converter/recomp')
import h3mod as h
b=h.CoreBase(h.Content('recompdata/game/Content'))
d={x.path_id:x for x in UnityPy.load(h.Content('recompdata/game/Content').read('footlong.base')).objects}
def objs(n):return [d[i].read_typetree() for i in b.by_script.get(b.scripts['Footlong.'+n],[])]
levels=objs('FacilityLevel')
def ids(n):return set(b.by_script[b.scripts['Footlong.Content.Item'+n+'Def']])
groups={n:ids(n) for n in ['Firearm','Round','RoundContainer','Vendable']}
rows=[]
for it in objs('Content.ItemDef'):
 props=[x['m_PathID'] for x in it['_propertiesList']]
 info={k:v for x in props for k,v in d[x].read_typetree().items()}
 rows.append((it['RefId']['_refId'],info.get('_itemLevel',-1),[n for n,p in groups.items() if p.intersection(props)],info))

def pool(n):
 return {k.split('/')[-1]:dict(r,id=k) for k,l,g,r in rows if n in g and l>0 and r.get('_incidence',0)>0 and not r['_isHidden'] and 'Vendable' in g}
guns=pool('Firearm')
mags=pool('RoundContainer')
ammo={k:r for k,r in pool('Round').items() if any(r['_parentType'] in f['_roundTypes'] for f in guns.values())}
# Handling, rate of fire, capacity and damage tradeoffs in game.
groups=[
"Blondie SharpsPepperbox HS22Derringer Model95Derringer S9RDerringer DoubleDownDerringer PK1Derringer Model6Derringer COP357Derringer PPC NagantM1877 RollingBlock1867Pistol ContenderG2_22LR ThrowbackSingleShotgun_12Gauge ThrowbackSingleShotgun_20Gauge RollingBlockRifle8x50 MartiniHenry Trapdoor1884 RollingBlockCreedmoor",
"LancasterPistol QuadrupleTap Model442Revolver PythonRevolver HPoint380 HPoint380Tactical M1911A1 M1911A1Longflopper Modern1911 ContenderG2 ContenderG2_223 R1022Classic R1022Tactical CoachGun12g",
"G17Gen3 G22Gen3 G31Gen3 S2000 Model37_Stakeout Model37 Model37_Extended Mosin9130 M24A1 M24A2 Vz61Skorpion SterlingMk7",
"Vz68Skorpion SterlingMk4 SterlingMk5 P90_USG P90_Tactical AKM AK74 M4A1",
"SCARL SCARL_CQC SCARH SCARH_CQC USAS12"]
rank={k:i for i,s in enumerate(groups,1) for k in s.split()}
assert set(rank)==guns.keys() and sum(len(s.split()) for s in groups)==len(guns)
def fits(g,k):
 f=guns[g]
 if k in mags:
  m=mags[k]
  return m['_type'] in f['_compatibleContainers'] and any(a in f['_roundTypes'] for a in m['_compatibleRoundTypes'])
 return ammo[k]['_parentType'] in f['_roundTypes']
links={k:[g for g in guns if fits(g,k)] for k in list(mags)+list(ammo)}
for k,gs in links.items():
 rank[k]=min(rank[g] for g in gs)
# Move improved loads and higher-capacity variants later than their first compatible gun.
def delay(i,keys):
 for k in keys.split():
  assert k in links,k
  rank[k]=max(rank[k],i)
delay(2,"Round_22LR_CPHP_36gr Round_22LR_TracerLRN Round_20GA_2_75_LeadSlug Round_12GA_2_75_00Buck Round_45_70Govt_LRNFPTracer Round_357Magnum_JHP_154gr_PlusP Round_38Special_JHP_125gr Round_9x19mm_FMJTracer_115gr")
delay(3,"M1911_8rd_Magazine HPoint380_Magazine_10rd Speedloader_SLV_357_38_6round R1022_Magazine_25rd Round_380ACP_JHP_90gr_PlusP Round_45ACP_JHP_230gr Round_45ACP_FMJTracer_M1 Round_38Special_JHP_125gr_PlusP Round_22LR_HVCPHP_32gr Round_45_70Govt_JHP_300gr Round_12GA_1_75_LeadRoundSlug Round_12GA_2_75_LeadRoundSlug Round_9x19mm_FMJ_M882 Round_9x19mm_JHP_HST147 Round_762x51mm_FMJTracer_M62 Round_556x45mm_FMJTracer_M196 Round_556x45mm_FMJSubsonic_77gr Round_762x39mm_FMJSubsonic_US")
delay(4,"R1022_Magazine_50rd Vz61Skorpion_Magazine_20rd SterlingStandardMagazine Round_9x19mm_JHP_HST124_PlusP Round_357SIG_JHP_125gr Round_40SW_JHP_180gr Round_40SW_JHP_155gr_PlusP Round_45ACP_JHP_230gr_PlusP Round_12GA_2_75_No4ShotMagnum Round_12GA_2_75_00BuckMagnum Round_45_70Govt_WFN_730gr_Subsonic Round_45_70Govt_JHP_300gr_PlusP Round_762x51mm_FMJ_M118LR Round_762x39mm_FMJ_PS Round_762x39mm_FMJTracer_T45 Round_762x39mm_JSP_125gr Round_556x45mm_FMJ_M855 Round_556x45mm_FMJTracer_M856 Round_556x45mm_FMJTracer_M856A1 Round_556x45mm_FMJ_Mk262Mod1")
delay(5,"R1022_Magazine_110rd Vz68Skorpion_Magazine_30rd SterlingCoupledMagazine AK74Magazine_545x39_Bakelite45rd AKMagazine_762x39_Bakelite40rd AKMagazine_762x39_Stamped40rd Magazine_PMWindow_30rd_Coupled Magazine_PM_40rd Magazine_BBBPentamag Round_12GA_3_5_00BuckMagnum Round_12GA_2_75_00BuckMagnum")
for k in ammo:
 if '_AP' in k:rank[k]=5
items={**guns,**mags,**ammo}
def name(k):return items[k]['_itemName']
def cost(k):return sum(items[k][x] for x in ['_meat','_metal','_mustard'])
for g,f in guns.items():
 a=[k for k in ammo if fits(g,k) and rank[k]<=rank[g] and 'Blank' not in k]
 m=[k for k in mags if fits(g,k) and rank[k]<=rank[g]]
 assert a and (m or not f['_compatibleContainers']),g
 for k in m:assert any(ammo[r]['_parentType'] in mags[k]['_compatibleRoundTypes'] for r in a),(g,k)
 if cost(g)+min(map(cost,a))+min(map(cost,m),default=0)>[2000,2800,3200,3200,3600][rank[g]-1]:print("budget",g)
for i in range(1,6):
 print(i,[sum(rank[k]==i for k in p) for p in (guns,mags,ammo)])
 print("no matching loose fill",[k for k,m in mags.items() if rank[k]==i and not any(rank[r]==i and a['_parentType'] in m['_compatibleRoundTypes'] for r,a in ammo.items())])
print("nonroot",[k for k,r in items.items() if r['id'].split('footlong.base/')[-1]!=k])

# Use exact reference IDs, including non-root magazine paths.
assert len(items)==len(rank)==204
cs=['// Generated by MakeTiers.py from the installed item catalog.',
    'using System.Collections.Generic;', 'internal static class GearRanks','{',
    '    static readonly Dictionary<string, int> ranks = new Dictionary<string, int>','    {']
titles=['Single shots and pocket guns','Sidearms and light long guns','Service weapons and bolt actions','Automatic weapons','Premium rifles and automatic shotguns']
sections=['Firearms','Magazines, clips and speedloaders','Ammunition']
data=[]
md=['# Facility Shuffle 1.8.0','', 'Each item appears in one loose loot tier. Gun bundles can include earlier compatible supplies. A shared caliber first appears with its earliest gun. Armor-piercing ammunition and the largest rifle magazines arrive in Tier 5.','']
for t,s in enumerate(groups,1):
 md+=['## Tier '+str(t)+' — '+titles[t-1],'']
 for label,p in zip(sections,[guns,mags,ammo]):
  keys=sorted((k for k in p if rank[k]==t),key=name)
  md+=['### '+label+' ('+str(len(keys))+')','']
  cs.append('        // Tier '+str(t)+' '+label)
  for k in keys:
   cs.append('        { '+json.dumps(items[k]['id'])+', '+str(t)+' },')
   md+=['- '+name(k)]
   data.append(dict(id=k,n=name(k),t=t,c=label,fit=links[k] if k in links else [j for j,v in links.items() if k in v]))
  md+=['']
cs+=['    };','    internal static int Tier(string id) => id != null && ranks.TryGetValue(id, out int t) ? t : 0;','}']
(out/'GearRanks.cs').write_text('\n'.join(cs)+'\n',encoding='utf-8')
(out/'LootTiers.md').write_text('\n'.join(md),encoding='utf-8')
(out/'LootTiers.html').write_text((out/'Catalog.template.html').read_text(encoding='utf-8-sig').replace('/*DATA*/',json.dumps(data)).replace('/*TITLES*/',json.dumps(titles)),encoding='utf-8')

