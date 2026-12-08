import { getTrack, createCar, stepRace, botInput, BOT_TIERS, type CarInput } from '../shared/src/index.js';

const p = getTrack('canyon');
const car = createCar('t', 'Trace', 0, -8, -0.42, true);
let t = 0, inOff = false, offStart = 0, offS = 0, offLane = 0, offSpd = 0;
const inputs: Record<string, CarInput> = {};
while (t < 90) {
  inputs.t = botInput(car, { profile: p, cars: [car], laps: 3, nitroEnabled: true }, BOT_TIERS.rival);
  stepRace([car], inputs, p, 1/60, { nitroEnabled: true, laps: 3, raceTime: t });
  t += 1/60;
  const off = car.zone !== 'road' && car.zone !== 'pit';
  if (off && !inOff) { inOff = true; offStart = t; offS = (car.s % p.length); offLane = car.laneX; offSpd = car.speed; }
  if (!off && inOff) { inOff = false; console.log(`offroad ${(t-offStart).toFixed(2)}s at s~${offS.toFixed(0)} lane ${offLane.toFixed(2)} spd ${offSpd.toFixed(1)} lap ${car.lap}`); }
}
console.log('lap', car.lap, 's', car.s.toFixed(0), 'fuel', car.fuel.toFixed(1));
