import sys,UnityPy
sys.path.insert(0,'app/converter/recomp')
import h3mod as h
b=h.CoreBase(h.Content('recompdata/game/Content'))
d={x.path_id:x for x in UnityPy.load(h.Content('recompdata/game/Content').read('footlong.base')).objects}
def objs(n):return [d[i].read_typetree() for i in b.by_script.get(b.scripts['Footlong.'+n],[])]
levels=objs('FacilityLevel')

import math,itertools
pool=next(p for p in objs('RoomPool') if p['m_Name']=='RoomPool_Bunker Supply')
rooms={x['RefId']['_refId']:x for x in objs('PCG.RoomProfile')}
ids=[v['_refId'] for v in pool['rooms']]
src=open('ModDev/FacilityShuffle/GunRooms.cs').read()
targets=[k for k in ids if '"'+k+'"' in src]
assert len(set(ids))==len(ids)==21 and len(targets)==5
for key in ids:
 room=rooms[key]
 assert len(room['entrances'])==1 and room['gridSize']['x']==room['gridSize']['z']==1
 for target in targets:
  other=rooms[target]
  assert other['gridSize']==dict(x=1,y=1,z=1)
  for field in ['direction','verticalPosition','position','shape','index']:
   assert room['entrances'][0][field]==other['entrances'][0][field]
  assert room['gridOffset']['y']<=0<room['gridOffset']['y']+room['gridSize']['y']
print('All 105 doorway and footprint checks passed')
for n in range(1,6):
 groups=list(itertools.combinations(ids,n))
 hits=sum(any(k in targets for k in group) for group in groups)
 print(n,round(100*hits/len(groups),2))
