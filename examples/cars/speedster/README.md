# Red Speedster

Clay · Rare · catalogue id `speedster`

Procedural clay model — no Blender GLB yet. Shape lives in
`client/src/game/CarMesh.ts` (`SHAPES.speedster`), stats in
`shared/src/cars.ts`, price/rarity tuning in `shared/src/economy.ts`.

To give this car a dedicated Blender model later, copy the pipeline from
`blender/trueno_ae86.py` or `blender/civic_fl5.py` into
`blender/speedster_*.py`, export `speedster.glb` into this folder (the
script also copies it to `client/public/models/`), and register the file in
`MODEL_FILES` in `client/src/game/CarModels.ts`.
