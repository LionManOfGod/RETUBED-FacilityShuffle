import sys,UnityPy
sys.path.insert(0,'app/converter/recomp')
import h3mod as h
b=h.CoreBase(h.Content('recompdata/game/Content'))
d={x.path_id:x for x in UnityPy.load(h.Content('recompdata/game/Content').read('footlong.base')).objects}
def objs(n):return [d[i].read_typetree() for i in b.by_script.get(b.scripts['Footlong.'+n],[])]
levels=objs('FacilityLevel')
import re
rank={k:int(t) for k,t in re.findall(r'\{ "([^"]+)", (\d) \}',open('ModDev/FacilityShuffle/GearRanks.cs').read())}
items={}
for x in objs('Content.ItemDef'):
 k=x['RefId']['_refId']
 if k in rank:items[k]=dict(x,**{key:v for p in x['_propertiesList'] for key,v in d[p['m_PathID']].read_typetree().items() if key.startswith('_')})
def sets(x,key):return {y['_refId'] for y in x.get(key,[])}
guns={k:x for k,x in items.items() if '_roundTypes' in x}
box=next(x for x in objs('Content.ItemDef') if x['RefId']['_refId']=='extref://footlong.base/Item/AmmoBox')
def fits(p,x):
 dims=[2*i for i in x['_bounds']['m_Extent'].values()]
 height=dims.pop(x['_spawnUpAxis']%3)
 return (not p['useHeightLimit'] or height<=p['heightLimit']) and all(i<=j for i,j in zip(sorted(dims),sorted(p['size'].values())))
assert len(guns)==58
mags=set()
for k,x in guns.items():
 a=[v for r,v in items.items() if '_parentType' in v and rank[r]<=rank[k] and v['_parentType']['_refId'] in sets(x,'_roundTypes') and 'Blank' not in r]
 m=[r for r,v in items.items() if '_compatibleRoundTypes' in v and rank[r]<=rank[k] and v['_type']['_refId'] in sets(x,'_compatibleContainers') and any(j['_parentType']['_refId'] in sets(v,'_compatibleRoundTypes') for j in a)]
 assert a and (not sets(x,'_compatibleContainers') or m),k
 mags.update(m)
print('Ammo compatibility passed',len(guns),'guns',len(mags),'containers')
profiles=set()
c=h.Content('recompdata/game/Content')
for k in c.entries:
 if not any(t in k.lower() for t in ['secoffice','gunsmith','microrange']):continue
 g={o.path_id:o for o in UnityPy.load(c.read(k)).objects}
 names={i:o.peek_name() for i,o in g.items() if o.type.name=='GameObject'}
 points=[]
 for o in g.values():
  if o.type.name!='MonoBehaviour':continue
  t=o.read_typetree()
  if 'maximumSpawnedItems' in t and t['Type']==0:points.append(t)
  if 'profile' in t and 'Room_Bunker_Supply' in str(t['profile']):profiles.add(t['profile']['_refId'])
 slots=[p for p in points if p['lootClass']==128]
 supply=[p for p in points if p['lootClass']&2048]
 assert any(fits(p,box) for p in supply)
 print(k,sum(any(fits(p,x) for p in slots) for x in guns.values()),'guns fit;',sum(any(fits(p,items[m]) for p in supply) for m in mags),'containers fit')
assert len(profiles)==5 and all(x in open('ModDev/FacilityShuffle/GunRooms.cs').read() for x in profiles)

