/**
 * Exports the web game's catalogue data (cars, prices, tracks) to the JSON
 * files the Unity project loads from Resources/Data. Run from the repo root:
 *
 *   npx tsx unity/tools/export-data.ts
 *
 * Single source of truth stays in shared/src — never hand-edit the JSON.
 */
import { mkdir, writeFile } from 'node:fs/promises';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { CARS } from '../../shared/src/cars.js';
import { CAR_PRICES, STARTING_MONEY } from '../../shared/src/economy.js';
import { TRACKS } from '../../shared/src/tracks.js';

const here = dirname(fileURLToPath(import.meta.url));
const outDir = join(here, '..', 'KareraSpec', 'Assets', 'KareraSpec', 'Resources', 'Data');
await mkdir(outDir, { recursive: true });

const cars = CARS.map((c) => ({ ...c, price: CAR_PRICES[c.id] ?? 0 }));
await writeFile(join(outDir, 'cars.json'), JSON.stringify({ startingMoney: STARTING_MONEY, cars }, null, 2));
await writeFile(join(outDir, 'tracks.json'), JSON.stringify({ tracks: TRACKS }, null, 2));
console.log(`wrote ${cars.length} cars, ${TRACKS.length} tracks -> ${outDir}`);
