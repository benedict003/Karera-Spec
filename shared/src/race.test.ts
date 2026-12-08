import { describe, expect, it } from 'vitest';
import {
  CARS,
  BOT_TIERS,
  TUNING,
  buildProfile,
  botInput,
  createCar,
  frameAt,
  getTrack,
  gridSlot,
  isInPit,
  isRefuelZone,
  lapOf,
  stepRace,
  wrapDistance,
  type CarInput,
  type CarState,
} from '@clay/shared';

const botModule = { botInput, BOT_TIERS };

const profile = getTrack('canyon');
const DT = TUNING.dt;

function run(
  cars: CarState[],
  inputsFor: (t: number, cars: CarState[]) => Record<string, CarInput>,
  seconds: number,
  laps = 3,
) {
  let t = 0;
  const steps = Math.round(seconds / DT);
  for (let i = 0; i < steps; i++) {
    stepRace(cars, inputsFor(t, cars), profile, DT, {
      nitroEnabled: true,
      laps,
      raceTime: t,
    });
    t += DT;
  }
  return t;
}

const idle = (): Record<string, CarInput> => ({});
const full = (ids: string[]): Record<string, CarInput> => {
  const out: Record<string, CarInput> = {};
  for (const id of ids) out[id] = { steer: 0, throttle: 1, brake: 0, nitro: false };
  return out;
};

describe('track profile', () => {
  it('closes the loop', () => {
    const l = profile.length;
    const a = frameAt(profile, 0);
    const b = frameAt(profile, l);
    expect(Math.hypot(a.x - b.x, a.z - b.z)).toBeLessThan(0.5);
    expect(Math.abs(a.heading - b.heading)).toBeLessThan(0.01);
  });

  it('has a believable length and some curvature', () => {
    expect(profile.length).toBeGreaterThan(1000);
    let peak = 0;
    for (let i = 0; i < profile.count; i++) {
      peak = Math.max(peak, Math.abs(profile.curvature[i]!));
    }
    expect(peak).toBeGreaterThan(0.005);
    expect(peak).toBeLessThan(0.05);
  });

  it('wraps negative distance', () => {
    const a = frameAt(profile, -10);
    const b = frameAt(profile, profile.length - 10);
    expect(Math.hypot(a.x - b.x, a.z - b.z)).toBeLessThan(0.01);
  });

  it('reports the pit lane and its refuel window separately', () => {
    const pit = profile.def.pits[0]!;
    expect(isInPit(profile, pit.start - pit.entryRamp + 1)).not.toBeNull();
    expect(isRefuelZone(profile, pit.start - 5)).toBe(false);
    expect(isRefuelZone(profile, pit.start + 5)).toBe(true);
  });

  it('rejects a degenerate definition', () => {
    expect(() =>
      buildProfile({ ...profile.def, points: profile.def.points.slice(0, 2) }),
    ).toThrow();
  });
});

describe('race simulation', () => {
  const drive = (cars: CarState[], laps = 3) => {
    const { botInput, BOT_TIERS } = botModule;
    const inputs: Record<string, CarInput> = {};
    for (const car of cars) {
      inputs[car.id] = botInput(
        car,
        { profile, cars, laps, nitroEnabled: true },
        BOT_TIERS.rival,
      );
    }
    return inputs;
  };

  it('moves a car forward and counts laps', () => {
    const car = createCar('a', 'A', 0, 0, 0);
    run([car], (_t, cars) => drive(cars), 60);
    expect(car.lap).toBeGreaterThanOrEqual(1);
    expect(car.s).toBeGreaterThan(profile.length * 0.5);
    expect(lapOf(car.s, profile.length)).toBe(car.lap);
  });

  it('is deterministic for the same inputs', () => {
    const a = createCar('a', 'A', 0, 0, 0);
    const b = createCar('a', 'A', 0, 0, 0);
    run([a], () => full(['a']), 20);
    run([b], () => full(['a']), 20);
    expect(a.s).toBe(b.s);
    expect(a.laneX).toBe(b.laneX);
    expect(a.fuel).toBeCloseTo(b.fuel, 9);
  });

  it('goes slower off the road than on it', () => {
    const on = createCar('on', 'On', 0, 0, 0);
    const off = createCar('off', 'Off', 0, 0, 0);
    run([on], () => full(['on']), 12);
    run([off], () => ({ off: { steer: 1, throttle: 1, brake: 0, nitro: false } }), 6);
    expect(off.laneX).toBeGreaterThan(1.0);
    expect(off.speed).toBeLessThan(on.speed * 0.85);
  });

  it('gives exactly the charges the car declares and no more', () => {
    const car = createCar('a', 'A', 2, 0, 0);
    const stats = CARS[2]!;
    expect(car.nitroCharges).toBe(stats.nitroCharges);
    const nitroIn: Record<string, CarInput> = {
      a: { steer: 0, throttle: 1, brake: 0, nitro: true },
    };
    run([car], () => nitroIn, 30);
    expect(car.nitroCharges).toBe(0);
  });

  it('runs the tank dry and then limps', () => {
    const car = createCar('a', 'A', 3, 0, 0);
    car.fuel = 0.5;
    run([car], () => full(['a']), 3);
    expect(car.fuel).toBe(0);
    const emptySpeed = car.speed;
    const fresh = createCar('b', 'B', 3, 0, 0);
    fresh.s = car.s;
    run([fresh], () => full(['b']), 3);
    expect(emptySpeed).toBeLessThan(fresh.speed);
  });

  it('refuels only when stopped inside the pit window', () => {
    const pit = profile.def.pits[0]!;
    const car = createCar('a', 'A', 0, pit.start + 20, pit.side * 1.2);
    car.fuel = 5;
    car.speed = 10;
    run([car], () => ({ a: { steer: 0, throttle: 0, brake: 1, nitro: false } }), 2);
    expect(car.zone).toBe('pit');
    expect(car.fuel).toBeGreaterThan(5);
  });

  it('does not refuel at full speed in the pit lane', () => {
    const pit = profile.def.pits[0]!;
    const car = createCar('a', 'A', 0, pit.start + 10, pit.side * 1.2);
    car.fuel = 5;
    car.speed = pit.speedLimit * 3;
    const before = car.fuel;
    stepRace([car], { a: { steer: 0, throttle: 1, brake: 0, nitro: false } }, profile, DT, {
      nitroEnabled: true,
      laps: 3,
      raceTime: 0,
    });
    expect(car.fuel).toBeLessThanOrEqual(before);
  });

  it('separates two cars that overlap', () => {
    const a = createCar('a', 'A', 0, 100, 0.0);
    const b = createCar('b', 'B', 1, 101, 0.05);
    a.speed = 30;
    b.speed = 30;
    stepRace([a, b], {}, profile, DT, { nitroEnabled: true, laps: 3, raceTime: 0 });
    expect(Math.abs(b.laneX - a.laneX)).toBeGreaterThan(0.05);
  });

  it('finishes after the configured number of laps', () => {
    const car = createCar('a', 'A', 0, 0, 0);
    run([car], (_t, cars) => drive(cars, 1), 200, 1);
    expect(car.finished).toBe(true);
    expect(car.finishTime).toBeGreaterThan(10);
    expect(car.place).toBe(1);
  });

  it('starts the grid behind the line so a finish is exactly the race distance', () => {
    const slot = gridSlot(0);
    expect(slot.s).toBeLessThan(0);
    expect(wrapDistance(slot.s, profile.length)).toBeGreaterThan(profile.length - 20);
  });
});

describe('bot driver', () => {
  it('completes a lap on the road', () => {
    const car = createCar('bot', 'Bot', 0, 0, 0, true);
    let offroad = 0;
    let t = 0;
    while (car.lap < 1 && t < 90) {
      const input = botInput(
        car,
        { profile, cars: [car], laps: 3, nitroEnabled: true },
        BOT_TIERS.rival,
      );
      stepRace([car], { bot: input }, profile, DT, {
        nitroEnabled: true,
        laps: 3,
        raceTime: t,
      });
      if (car.zone !== 'road' && car.zone !== 'pit') offroad += DT;
      t += DT;
    }
    expect(car.lap).toBeGreaterThanOrEqual(1);
    expect(offroad).toBeLessThan(6);
  });
});

describe('idle input', () => {
  it('leaves a parked car parked', () => {
    const car = createCar('a', 'A', 0, 0, 0);
    run([car], idle, 2);
    expect(car.speed).toBe(0);
    expect(car.s).toBe(0);
  });
});
