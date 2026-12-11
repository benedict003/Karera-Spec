import { describe, expect, it } from 'vitest';
import {
  carIndexById,
  carStats,
  createCar,
  createFreeCar,
  frameAt,
  getTrack,
  stepFreeCar,
  stepRace,
  type CarInput,
} from '@clay/shared';

const profile = getTrack('canyon');
const DT = 1 / 60;
const stats = carStats(1); // coupe on the current catalogue order

function run(car: ReturnType<typeof createFreeCar>, input: CarInput, seconds: number) {
  const steps = Math.round(seconds / DT);
  for (let i = 0; i < steps; i++) stepFreeCar(car, input, profile, stats, DT);
  return car;
}

const straight: CarInput = { steer: 0, throttle: 1, brake: 0, nitro: false };

describe('free-drive physics', () => {
  it('accelerates away along its heading and gains track progress', () => {
    const car = createFreeCar(profile, 1, 200, 0);
    run(car, straight, 2);
    // Physical FWD launch on the tire curve (~4-5 m/s^2 early, tapering).
    expect(car.speed).toBeGreaterThan(4.5);
    expect(car.s).toBeGreaterThan(203.5);
    expect(car.wrongWay).toBe(false);
  });

  it('steers: full right input yaws the car right', () => {
    const car = createFreeCar(profile, 1, 200, 0);
    const before = car.heading;
    run(car, { ...straight, steer: 1 }, 1.5);
    const turn = car.heading - before;
    expect(turn).toBeGreaterThan(0.25);
  });

  it('reverses when braking from a standstill', () => {
    const car = createFreeCar(profile, 1, 200, 0);
    run(car, { steer: 0, throttle: 0, brake: 1, nitro: false }, 1.5);
    expect(car.speed).toBeLessThan(-3);
    expect(car.s).toBeLessThan(200);
  });

  it('reports wrong way when travelling against the track direction', () => {
    const idx = carIndexById('trueno');
    const car = createFreeCar(profile, idx, 300, 0);
    // Face backwards along the track and drive: velocity against lap direction.
    const f = frameAt(profile, 300);
    car.heading = f.heading + Math.PI;
    car.vx = Math.sin(car.heading) * 10;
    car.vz = Math.cos(car.heading) * 10;
    car.speed = 10;
    stepFreeCar(car, { steer: 0, throttle: 0.5, brake: 0, nitro: false }, profile, carStats(idx), DT);
    expect(car.wrongWay).toBe(true);
  });

  it('slides further on dirt than on tarmac', () => {
    const road = createFreeCar(profile, 1, 200, 0);
    const dirt = createFreeCar(profile, 1, 200, 3);
    for (const car of [road, dirt]) {
      const f = frameAt(profile, car.s);
      car.vx = f.rx * 6;
      car.vz = f.rz * 6;
      run(car, { steer: 0, throttle: 0, brake: 0, nitro: false }, 0.5);
    }
    // Sand mu 0.38 vs road 1.0: lateral decay ratio ~1.5x in the tire model.
    expect(Math.abs(dirt.lateralVel)).toBeGreaterThan(Math.abs(road.lateralVel) * 1.4);
  });

  it('stays parked on a slope instead of creeping away', () => {
    const car = createFreeCar(profile, 1, 200, 0);
    run(car, { steer: 0, throttle: 0, brake: 0, nitro: false }, 2);
    expect(car.speed).toBe(0);
  });

  it('the world boundary keeps a car that drives straight offroad near the circuit', () => {
    const car = createFreeCar(profile, 1, 200, 0);
    car.heading += Math.PI / 2; // nose perpendicular to the road, full throttle at the dirt
    run(car, straight, 6);
    expect(Number.isFinite(car.x)).toBe(true);
    expect(Number.isFinite(car.z)).toBe(true);
    expect(Math.abs(car.laneX)).toBeLessThan(10);
  });

  it('launches hardest with AWD, then RWD, then FWD', () => {
    const speeds = (['f', 'r', 'a'] as const).map((drive) => {
      const car = createFreeCar(profile, 1, 200, 0);
      const tuned = { ...stats, drive };
      for (let i = 0; i < 120; i++) stepFreeCar(car, straight, profile, tuned, DT);
      return car.speed;
    });
    expect(speeds[2]!).toBeGreaterThan(speeds[1]!);
    expect(speeds[1]!).toBeGreaterThan(speeds[0]!);
  });

  it('power-on balance: RWD rotates into a slide, FWD pushes straight', () => {
    const results = (['f', 'r', 'a'] as const).map((drive) => {
      const car = createFreeCar(profile, 1, 300, 0);
      const tuned = {
        ...stats,
        drive,
        understeerK: drive === 'f' ? 0.0035 : drive === 'a' ? 0.0018 : 0.0008,
      };
      const f = frameAt(profile, 300);
      car.vx = f.fx * 14;
      car.vz = f.fz * 14;
      car.speed = 14;
      const before = car.heading;
      let peakSlip = 0;
      for (let i = 0; i < 72; i++) {
        stepFreeCar(car, { steer: 0.75, throttle: 1, brake: 0, nitro: false }, profile, tuned, DT);
        peakSlip = Math.max(peakSlip, Math.abs(car.slipAngle));
      }
      const d = car.heading - before;
      return { turn: Math.atan2(Math.sin(d), Math.cos(d)), peakSlip };
    });
    // The wheel model differentiates by slip, not just heading: RWD arcs into
    // a slide, FWD plows with heading ≈ velocity (push), AWD between.
    expect(results[1]!.peakSlip).toBeGreaterThan(results[0]!.peakSlip * 1.4);
    expect(results[2]!.peakSlip).toBeGreaterThan(results[0]!.peakSlip);
    expect(results[1]!.turn).toBeGreaterThan(results[0]!.turn * 0.85);
  });

  it('automatic gearbox shifts up as speed climbs', () => {
    const idx = carIndexById('trueno');
    const car = createFreeCar(profile, idx, 200, 0);
    for (let i = 0; i < 480; i++) {
      stepFreeCar(car, straight, profile, carStats(idx), DT);
    }
    expect(car.gear).toBeGreaterThanOrEqual(3);
    expect(car.rpm01).toBeGreaterThan(0);
    expect(car.rpm01).toBeLessThanOrEqual(1);
  });

  it('manual gearbox holds gear until shifted, and reverse is its own gear', () => {
    const car = createFreeCar(profile, 1, 200, 0);
    const manual: CarInput = { steer: 0, throttle: 1, brake: 0, nitro: false, manualGears: true };
    run(car, manual, 3);
    expect(car.gear).toBe(1);
    stepFreeCar(car, { ...manual, shift: 1 }, profile, stats, DT);
    expect(car.gear).toBe(2);
    const rev = createFreeCar(profile, 1, 200, 0);
    run(rev, { steer: 0, throttle: 0, brake: 1, nitro: false }, 1);
    expect(rev.gear).toBe(-1);
  });

  it('race simulation auto-shifts as well', () => {
    const car = createCar('a', 'A', 1, 0, 0);
    const input: CarInput = { steer: 0, throttle: 1, brake: 0, nitro: false };
    for (let i = 0; i < 480; i++) {
      stepRace([car], { a: input }, profile, DT, { nitroEnabled: true, laps: 3, raceTime: i * DT });
    }
    expect(car.gear).toBeGreaterThanOrEqual(3);
    expect(car.rpm01).toBeGreaterThan(0);
    expect(car.rpm01).toBeLessThanOrEqual(1);
  });

  it('resyncs progress when the nearest track arm switches', () => {
    const car = createFreeCar(profile, 1, 200, 0);
    const f = frameAt(profile, 1100);
    car.x = f.x;
    car.z = f.z;
    stepFreeCar(car, { steer: 0, throttle: 0, brake: 0, nitro: false }, profile, stats, DT);
    const wrapped = ((car.s % profile.length) + profile.length) % profile.length;
    expect(Math.abs(wrapped - 1100)).toBeLessThan(5);
    expect(Number.isFinite(car.x)).toBe(true);
  });

  it('holding the front brake through a stop stays stopped (no reverse creep)', () => {
    const car = createFreeCar(profile, 1, 300, 0);
    run(car, straight, 2);
    // One continuous S hold from speed, right through the stop and beyond.
    run(car, { steer: 0, throttle: 0, brake: 1, nitro: false }, 4);
    expect(car.reverseEngaged).toBe(false);
    expect(car.gear).not.toBe(-1);
    expect(car.speed).toBeGreaterThan(-1);
    const sAtStop = car.s;
    run(car, { steer: 0, throttle: 0, brake: 1, nitro: false }, 2);
    expect(car.s).toBeGreaterThanOrEqual(sAtStop - 0.5);
    // Releasing and pressing S again at a standstill does engage reverse.
    run(car, { steer: 0, throttle: 0, brake: 0, nitro: false }, 0.1);
    run(car, { steer: 0, throttle: 0, brake: 1, nitro: false }, 1);
    expect(car.gear).toBe(-1);
    expect(car.speed).toBeLessThan(-2);
  });

  it('rear brake alone does not reverse, and brakes weaker than both pedals', () => {
    const stopped = createFreeCar(profile, 1, 200, 0);
    run(stopped, { steer: 0, throttle: 0, brake: 0, rearBrake: 1, nitro: false }, 1);
    expect(stopped.speed).toBe(0);

    const speeds = [0, 1].map((rearOnly) => {
      const car = createFreeCar(profile, 1, 200, 0);
      const f = frameAt(profile, 200);
      car.vx = f.fx * 20;
      car.vz = f.fz * 20;
      car.speed = 20;
      run(
        car,
        { steer: 0, throttle: 0, brake: 1, rearBrake: rearOnly, nitro: false },
        1,
      );
      return car.speed;
    });
    // Both pedals (25 m/s^2 class) stop harder than front-only (62%).
    expect(speeds[1]!).toBeLessThan(speeds[0]!);
  });

  it('rear brake loosens the tail in a corner: bigger slip angle than coasting', () => {
    const idx = carIndexById('trueno');
    const st = carStats(idx);
    const slipFor = (rear: number) => {
      const car = createFreeCar(profile, idx, 300, 0);
      const f = frameAt(profile, 300);
      car.vx = f.fx * 18;
      car.vz = f.fz * 18;
      car.speed = 18;
      let peak = 0;
      for (let i = 0; i < 120; i++) {
        stepFreeCar(car, { steer: 0.6, throttle: 0.3, brake: 0, rearBrake: rear, nitro: false }, profile, st, DT);
        peak = Math.max(peak, Math.abs(car.slipAngle));
      }
      return peak;
    };
    expect(slipFor(1)).toBeGreaterThan(slipFor(0) * 1.2);
  });

  it('ABS off locks axles on dirt and stops longer than ABS on (free drive)', () => {
    const runCase = (abs: boolean) => {
      const car = createFreeCar(profile, 1, 200, 3); // offroad lane
      const f = frameAt(profile, 200);
      car.vx = f.fx * 25;
      car.vz = f.fz * 25;
      car.speed = 25;
      let locked = false;
      for (let i = 0; i < 90; i++) {
        stepFreeCar(car, { steer: 0, throttle: 0, brake: 1, rearBrake: 1, abs, nitro: false }, profile, stats, DT);
        locked = locked || car.frontLocked || car.rearLocked;
      }
      return { speed: car.speed, locked };
    };
    const on = runCase(true);
    const off = runCase(false);
    expect(off.locked).toBe(true);
    expect(on.locked).toBe(false);
    expect(off.speed).toBeGreaterThan(on.speed);
  });

  it('race sim: ABS off locks on dirt and stops longer', () => {
    const runCase = (abs: boolean) => {
      const car = createCar('a', 'A', 1, 200, 2.5);
      car.speed = 25;
      let locked = false;
      for (let i = 0; i < 42; i++) {
        stepRace(
          [car],
          { a: { steer: 0, throttle: 0, brake: 1, rearBrake: 1, abs, nitro: false } },
          profile,
          DT,
          { nitroEnabled: true, laps: 3, raceTime: i * DT },
        );
        locked = locked || car.frontLocked || car.rearLocked;
      }
      return { speed: car.speed, locked };
    };
    const on = runCase(true);
    const off = runCase(false);
    expect(off.locked).toBe(true);
    expect(on.locked).toBe(false);
    expect(off.speed).toBeGreaterThan(on.speed);
  });

  it('brakes fade with heat and recover when cruising', () => {
    const car = createFreeCar(profile, 1, 200, 0);
    const f = frameAt(profile, 200);
    car.vx = f.fx * 30;
    car.vz = f.fz * 30;
    car.speed = 30;
    run(car, { steer: 0, throttle: 0, brake: 1, rearBrake: 1, nitro: false }, 2);
    const hot = car.brakeTemp;
    expect(hot).toBeGreaterThan(0.15);
    run(car, straight, 8);
    expect(car.brakeTemp).toBeLessThan(hot * 0.7);
  });

  it('handbrake initiates a drift: big slip angle, pendulum yaw, catchable by counter-steer', () => {
    const idx = carIndexById('trueno');
    const truenoStats = carStats(idx);
    const car = createFreeCar(profile, idx, 300, 0);
    const f = frameAt(profile, 300);
    car.vx = f.fx * 18;
    car.vz = f.fz * 18;
    car.speed = 18;
    let peakSlip = 0;
    for (let i = 0; i < 18; i++) {
      stepFreeCar(
        car,
        { steer: 1, throttle: 0.3, brake: 0, nitro: false, handbrake: true },
        profile,
        truenoStats,
        DT,
      );
      peakSlip = Math.max(peakSlip, Math.abs(car.slipAngle));
    }
    // Yaw is capped by lateral accel / total speed now (not inflated by the
    // collapsing forward component), so ~1.15 rad/s is the physical pivot
    // rate of a handbrake rotation — still violent, honestly measured.
    expect(car.yawRate).toBeGreaterThan(1.0);
    // Release the steer: yaw momentum carries the rotation on (pendulum).
    for (let i = 0; i < 4; i++) {
      stepFreeCar(car, { steer: 0, throttle: 0.3, brake: 0, nitro: false }, profile, truenoStats, DT);
      peakSlip = Math.max(peakSlip, Math.abs(car.slipAngle));
    }
    // ~0.4s of handbrake + pendulum: slip builds to ~15° (catchable —
    // counter-lock at this speed exceeds the slip angle, unlike a 0.9s spin-up).
    expect(peakSlip).toBeGreaterThan(0.12);
    expect(car.yawRate).toBeGreaterThan(0.5);
    // Counter-steer catches the slide: yaw reverses and slip collapses.
    for (let i = 0; i < 40; i++) {
      stepFreeCar(car, { steer: -1, throttle: 0.3, brake: 0, nitro: false }, profile, truenoStats, DT);
    }
    expect(car.yawRate).toBeLessThan(0);
    expect(Math.abs(car.slipAngle)).toBeLessThan(peakSlip * 0.6);
  });

  it('handbrake kills speed fast and lets the tail out', () => {
    const car = createFreeCar(profile, 1, 200, 0);
    run(car, straight, 2);
    const fast = car.speed;
    run(car, { steer: 1, throttle: 0, brake: 0, nitro: false, handbrake: true }, 0.8);
    expect(car.speed).toBeLessThan(fast * 0.75);
  });

  it('power-over drift: RWD sustains a big slip angle, counter-steer catches it', () => {
    const idx = carIndexById('trueno');
    const truenoStats = carStats(idx);
    // Start inside the lane so the developing drift stays on tarmac for the
    // whole maneuver (drifting offroad into the boundary push would swamp
    // the catch measurement with world-collision effects).
    const car = createFreeCar(profile, idx, 300, -0.55);
    const f = frameAt(profile, 300);
    car.vx = f.fx * 12;
    car.vz = f.fz * 12;
    car.speed = 12;
    let peakSlip = 0;
    let sustained = 0;
    for (let i = 0; i < 60; i++) {
      stepFreeCar(car, { steer: 0.7, throttle: 1, brake: 0, nitro: false }, profile, truenoStats, DT);
      peakSlip = Math.max(peakSlip, Math.abs(car.slipAngle));
      if (Math.abs(car.slipAngle) > 0.25 && Math.abs(car.speed) > 6) sustained += DT;
    }
    // Full throttle + turn-in breaks the rear loose and STAYS loose —
    // a sustainable drift, not a momentary slide — while keeping speed.
    // (Saturation is judged on capped demand now, so the slide builds over
    // ~1.5s to a sustained 25-35° rather than snapping instantly.)
    expect(peakSlip).toBeGreaterThan(0.26);
    expect(sustained).toBeGreaterThan(0.1);
    expect(car.speed).toBeGreaterThan(8);
    // Counter-steer + lift catches it: slip collapses within ~1.8s
    // (measured before the drift carries the car to the boundary).
    for (let i = 0; i < 108; i++) {
      stepFreeCar(car, { steer: -0.85, throttle: 0.25, brake: 0, nitro: false }, profile, truenoStats, DT);
    }
    expect(Math.abs(car.slipAngle)).toBeLessThan(peakSlip * 0.7);
  });

  it('power-on contrast: FWD Civic pushes wide with little slip where RWD drifts', () => {
    const peakFor = (id: 'trueno' | 'civic') => {
      const idx = carIndexById(id);
      const st = carStats(idx);
      const car = createFreeCar(profile, idx, 300, 0);
      const f = frameAt(profile, 300);
      car.vx = f.fx * 18;
      car.vz = f.fz * 18;
      car.speed = 18;
      let peak = 0;
      for (let i = 0; i < 180; i++) {
        stepFreeCar(car, { steer: 0.7, throttle: 1, brake: 0, nitro: false }, profile, st, DT);
        peak = Math.max(peak, Math.abs(car.slipAngle));
      }
      return peak;
    };
    expect(peakFor('trueno')).toBeGreaterThan(0.5);
    // Civic still slides a little on a 3s full-lock hold (front axle spent
    // on drive force), but nowhere near the RWD angle.
    expect(peakFor('civic')).toBeLessThan(0.32);
  });

  it('handbrake flick + counter-steer holds a sustained drift', () => {
    const idx = carIndexById('trueno');
    const truenoStats = carStats(idx);
    const car = createFreeCar(profile, idx, 300, 0);
    const f = frameAt(profile, 300);
    car.vx = f.fx * 22;
    car.vz = f.fz * 22;
    car.speed = 22;
    let peakSlip = 0;
    const flick = (input: CarInput, seconds: number) => {
      for (let i = 0; i < Math.round(seconds / DT); i++) {
        stepFreeCar(car, input, profile, truenoStats, DT);
        peakSlip = Math.max(peakSlip, Math.abs(car.slipAngle));
      }
    };
    flick({ steer: 1, throttle: 0.2, brake: 0, nitro: false, handbrake: true }, 0.25);
    flick({ steer: -0.8, throttle: 0.65, brake: 0, nitro: false }, 1.2);
    expect(peakSlip).toBeGreaterThan(0.22);
    // Still sideways on power at the end, and still carrying speed.
    expect(Math.abs(car.slipAngle)).toBeGreaterThan(0.18);
    expect(car.speed).toBeGreaterThan(14);
  });

  it('gearbox rev flare: throttle blips the revs at low speed, lifting off drops them', () => {
    const car = createFreeCar(profile, 1, 200, 0);
    run(car, straight, 0.35);
    expect(car.gear).toBe(1);
    expect(car.rpm01).toBeGreaterThan(0.45);
    run(car, { steer: 0, throttle: 0, brake: 0, nitro: false }, 0.25);
    expect(car.rpm01).toBeLessThan(0.45);
  });

  it('steady-state yaw gain falls with speed (understeer gradient), slip stays sane', () => {
    const yawAt = (v: number) => {
      const idx = carIndexById('trueno');
      const car = createFreeCar(profile, idx, 300, 0);
      const f = frameAt(profile, 300);
      car.vx = f.fx * v;
      car.vz = f.fz * v;
      car.speed = v;
      for (let i = 0; i < 42; i++) {
        stepFreeCar(car, { steer: 0.5, throttle: 0.35, brake: 0, nitro: false }, profile, carStats(idx), DT);
      }
      return { yaw: car.yawRate, slip: Math.abs(car.slipAngle) };
    };
    const slow = yawAt(15);
    const fast = yawAt(42);
    expect(fast.yaw).toBeLessThan(slow.yaw * 0.55);
    expect(slow.slip).toBeLessThan(0.35);
    expect(fast.slip).toBeLessThan(0.35);
  });

  it('step steer settles quickly and unwinds without lingering yaw', () => {
    const idx = carIndexById('trueno');
    const st = carStats(idx);
    const car = createFreeCar(profile, idx, 300, 0);
    const f = frameAt(profile, 300);
    car.vx = f.fx * 25;
    car.vz = f.fz * 25;
    car.speed = 25;
    let peakYaw = 0;
    for (let i = 0; i < 72; i++) {
      stepFreeCar(car, { steer: 0.6, throttle: 0.4, brake: 0, nitro: false }, profile, st, DT);
      peakYaw = Math.max(peakYaw, car.yawRate);
    }
    expect(peakYaw).toBeGreaterThan(0.35);
    // Release: half a second later the yaw should be mostly gone (no wallow).
    for (let i = 0; i < 30; i++) {
      stepFreeCar(car, { steer: 0, throttle: 0.4, brake: 0, nitro: false }, profile, st, DT);
    }
    expect(Math.abs(car.yawRate)).toBeLessThan(peakYaw * 0.4);
  });

  it('panic slalom stays bounded: no spin, slip at speed contained by the assist', () => {
    const idx = carIndexById('civic');
    const st = carStats(idx);
    const car = createFreeCar(profile, idx, 300, 0);
    const f = frameAt(profile, 300);
    car.vx = f.fx * 25;
    car.vz = f.fz * 25;
    car.speed = 25;
    const h0 = car.heading;
    let peakSlipFast = 0;
    let maxHeadingDelta = 0;
    for (let i = 0; i < 180; i++) {
      const phase = Math.floor(i * DT / 0.45) % 2 === 0 ? 0.8 : -0.8;
      stepFreeCar(car, { steer: phase, throttle: 0.45, brake: 0, nitro: false }, profile, st, DT);
      if (Math.abs(car.speed) > 10) peakSlipFast = Math.max(peakSlipFast, Math.abs(car.slipAngle));
      const dh = Math.abs(Math.atan2(Math.sin(car.heading - h0), Math.cos(car.heading - h0)));
      maxHeadingDelta = Math.max(maxHeadingDelta, dh);
    }
    expect(maxHeadingDelta).toBeLessThan(2.2);
    expect(peakSlipFast).toBeLessThan(0.65);
  });

  it('at speed the FWD Civic understeers: less heading change than the RWD Trueno', () => {
    // Push source: front-heavy static bias + load-sensitive tires saturate
    // the front axle first (and drive force spends its friction circle), so
    // the same steer yields less yaw than the rear-biased Trueno.
    const turnFor = (id: 'trueno' | 'civic') => {
      const idx = carIndexById(id);
      const st = carStats(idx);
      const car = createFreeCar(profile, idx, 300, 0);
      const f = frameAt(profile, 300);
      car.vx = f.fx * 35;
      car.vz = f.fz * 35;
      car.speed = 35;
      const before = car.heading;
      for (let i = 0; i < 120; i++) {
        stepFreeCar(car, { steer: 0.6, throttle: 1, brake: 0, nitro: false }, profile, st, DT);
      }
      const d = car.heading - before;
      return Math.atan2(Math.sin(d), Math.cos(d));
    };
    expect(turnFor('civic')).toBeLessThan(turnFor('trueno') * 0.97);
  });

  it('W+D+Space (throttle + full steer + rear brake) turns in a slide instead of going sideways', () => {
    const idx = carIndexById('trueno');
    const st = carStats(idx);
    const car = createFreeCar(profile, idx, 300, 0);
    const f = frameAt(profile, 300);
    car.vx = f.fx * 18;
    car.vz = f.fz * 18;
    car.speed = 18;
    const h0 = car.heading;
    let peakSlip = 0;
    for (let i = 0; i < 90; i++) {
      stepFreeCar(car, { steer: 1, throttle: 1, brake: 0, rearBrake: 1, nitro: false }, profile, st, DT);
      if (Math.hypot(car.vx, car.vz) > 6) peakSlip = Math.max(peakSlip, Math.abs(car.slipAngle));
    }
    const dh = Math.atan2(Math.sin(car.heading - h0), Math.cos(car.heading - h0));
    // A proper rear-brake rotation: big slip angle and lots of heading
    // change, but the velocity keeps travelling with the car — speed
    // retained, never settling into the sideways crawl (slip ~90°).
    expect(peakSlip).toBeLessThan(0.85);
    expect(Math.abs(dh)).toBeGreaterThan(0.6);
    expect(Math.hypot(car.vx, car.vz)).toBeGreaterThan(7);
    expect(car.speed).toBeGreaterThan(4);
  });

  // --- vehicle-plan acceptance tests (Phase 9) --------------------------------

  it('terrain transition: per-axle surfaces split grip across the road edge', () => {
    const idx = carIndexById('trueno');
    const car = createFreeCar(profile, idx, 300, 1.12);
    const f = frameAt(profile, 300);
    // Nose angled back toward the road: front axle on tarmac, rear on sand.
    car.heading = f.heading - 0.7;
    car.vx = Math.sin(car.heading) * 5;
    car.vz = Math.cos(car.heading) * 5;
    car.speed = 5;
    stepFreeCar(car, { steer: 0, throttle: 0.3, brake: 0, nitro: false }, profile, carStats(idx), DT);
    expect(car.frontSurface).toBe('road');
    expect(car.frontMu).toBe(1);
    expect(car.rearSurface).toBe('sand');
    expect(car.rearMu).toBeLessThan(0.5);
  });

  it('braking is repeatable and yaw-stable from a fixed speed', () => {
    const idx = carIndexById('trueno');
    const st = carStats(idx);
    const runStop = () => {
      const car = createFreeCar(profile, idx, 300, 0);
      const f = frameAt(profile, 300);
      car.vx = f.fx * 25;
      car.vz = f.fz * 25;
      car.speed = 25;
      const h0 = car.heading;
      let dist = 0;
      for (let i = 0; i < 360 && Math.abs(car.speed) > 0.5; i++) {
        stepFreeCar(car, { steer: 0, throttle: 0, brake: 1, rearBrake: 1, abs: true, nitro: false }, profile, st, DT);
        dist += Math.hypot(car.vx, car.vz) * DT;
      }
      const dh = Math.abs(Math.atan2(Math.sin(car.heading - h0), Math.cos(car.heading - h0)));
      return { dist, dh };
    };
    const a = runStop();
    const b = runStop();
    expect(a.dist).toBeGreaterThan(10);
    expect(a.dist).toBeLessThan(45);
    expect(b.dist / a.dist).toBeGreaterThan(0.85);
    expect(b.dist / a.dist).toBeLessThan(1.15);
    expect(a.dh).toBeLessThan(0.05);
  });

  it('traction control limits wheelspin without strangling the launch', () => {
    const idx = carIndexById('trueno');
    const st = carStats(idx);
    const launch = (tcs: boolean) => {
      const car = createFreeCar(profile, idx, 300, 0);
      let peakSlipWheel = 0;
      for (let i = 0; i < 72; i++) {
        stepFreeCar(car, { steer: 0, throttle: 1, brake: 0, nitro: false, tcs }, profile, st, DT);
        // Skip the first-tick demand spike (before TCS feedback settles).
        if (i >= 15) peakSlipWheel = Math.max(peakSlipWheel, car.wheelSlip);
      }
      return { peakSlipWheel, speed: car.speed };
    };
    const on = launch(true);
    const off = launch(false);
    expect(on.peakSlipWheel).toBeLessThan(off.peakSlipWheel);
    expect(on.speed).toBeGreaterThan(off.speed * 0.85);
    expect(on.speed).toBeGreaterThan(4.2);
  });

  it('downforce adds real grip at speed (same car, wing on vs off)', () => {
    const idx = carIndexById('trueno');
    const latG = (downforce: number) => {
      const st = { ...carStats(idx), downforce };
      const car = createFreeCar(profile, idx, 300, 0);
      const f = frameAt(profile, 300);
      car.vx = f.fx * 38;
      car.vz = f.fz * 38;
      car.speed = 38;
      for (let i = 0; i < 42; i++) {
        // Full lock: demand past the cap, so latG is grip-limited and the
        // downforce multiplier shows up directly.
        stepFreeCar(car, { steer: 1, throttle: 0.35, brake: 0, nitro: false }, profile, st, DT);
      }
      return (car.speed * car.yawRate) / 9.81;
    };
    expect(latG(1)).toBeGreaterThan(latG(0) * 1.05);
  });

  it('tuning regression: Tires level 5 measurably raises cornering grip', () => {
    const idx = carIndexById('trueno');
    const base = carStats(idx);
    const corner = (grip: number) => {
      const st = { ...base, grip };
      const car = createFreeCar(profile, idx, 300, 0);
      const f = frameAt(profile, 300);
      car.vx = f.fx * 25;
      car.vz = f.fz * 25;
      car.speed = 25;
      for (let i = 0; i < 42; i++) {
        stepFreeCar(car, { steer: 0.5, throttle: 0.35, brake: 0, nitro: false }, profile, st, DT);
      }
      return { latG: (car.speed * car.yawRate) / 9.81, slip: Math.abs(car.slipAngle) };
    };
    const stock = corner(base.grip);
    const tuned = corner(base.grip * 1.15); // tires lvl5 multiplier (1 + 0.03*5)
    expect(tuned.latG).toBeGreaterThan(stock.latG * 1.04);
    expect(tuned.slip).toBeLessThanOrEqual(stock.slip + 0.02);
  });

  it('cornering saturates smoothly: lateral g plateaus instead of running away', () => {
    const idx = carIndexById('trueno');
    const st = carStats(idx);
    const latGAt = (v: number) => {
      const car = createFreeCar(profile, idx, 300, 0);
      const f = frameAt(profile, 300);
      car.vx = f.fx * v;
      car.vz = f.fz * v;
      car.speed = v;
      for (let i = 0; i < 42; i++) {
        stepFreeCar(car, { steer: 0.5, throttle: 0.35, brake: 0, nitro: false }, profile, st, DT);
      }
      return (car.speed * car.yawRate) / 9.81;
    };
    const slow = latGAt(15);
    const fast = latGAt(35);
    expect(fast).toBeLessThan(slow * 1.35);
    expect(fast).toBeLessThan(1.8);
  });
});
