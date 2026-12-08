import { getTrack, CARS, createCar, stepRace, botInput, BOT_TIERS, type CarInput } from '../shared/src/index.js';

const p = getTrack('canyon');
console.log('length', p.length.toFixed(1), 'y', p.minY.toFixed(1), '..', p.maxY.toFixed(1));

function runRace(laps: number, tiers: Array<keyof typeof BOT_TIERS>) {
  const cars = tiers.map((_, i) => {
    const g = { s: -8 - Math.floor(i / 2) * 9, laneX: i % 2 === 0 ? -0.42 : 0.42 };
    return createCar(`car${i}`, `C${i}`, i, g.s, g.laneX, true);
  });
  let t = 0;
  const log: string[] = [];
  const offroad = new Map<string, number>();
  while (t < 420 && cars.some((c) => !c.finished)) {
    const inputs: Record<string, CarInput> = {};
    for (let i = 0; i < cars.length; i++) {
      inputs[cars[i]!.id] = botInput(cars[i]!, { profile: p, cars, laps, nitroEnabled: true }, BOT_TIERS[tiers[i]!]);
    }
    const ev = stepRace(cars, inputs, p, 1 / 60, { nitroEnabled: true, laps, raceTime: t });
    for (const e of ev) {
      if (e.kind === 'finish') log.push(`  finish ${cars.find(c=>c.id===e.id)!.id} at ${t.toFixed(1)}s place ${cars.find(c=>c.id===e.id)!.place}`);
    }
    for (const c of cars) if (c.zone !== 'road' && c.zone !== 'pit') offroad.set(c.id, (offroad.get(c.id) ?? 0) + 1/60);
    t += 1 / 60;
  }
  console.log(`race ${laps} laps, ${t.toFixed(1)}s`);
  console.log(log.join('\n'));
  for (const c of cars) {
    console.log(' ', c.id.padEnd(6), 'car', CARS[c.carIndex]!.name.padEnd(14), 'place', c.place, 'lap', c.lap, 'fuel', c.fuel.toFixed(1), 'bestLap', c.bestLap.toFixed(2), 'offroad', (offroad.get(c.id) ?? 0).toFixed(1) + 's');
  }
}

runRace(3, ['ace', 'rival', 'rival', 'novice']);
