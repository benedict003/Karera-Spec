/**
 * The four cars. Stats are the only place balance lives; the simulation reads
 * them and nothing else hard-codes a car's behaviour.
 */

export type CarId = 'speedster' | 'coupe' | 'turbo' | 'eco';

export interface CarStats {
  id: CarId;
  name: string;
  tagline: string;
  /** Body tint, sRGB hex. The material is shared; only the vertex tint changes. */
  bodyColor: string;
  accentColor: string;
  /** m/s at full throttle on the flat. 64 m/s is about 230 km/h. */
  topSpeed: number;
  /** m/s^2 at zero speed. The curve tapers quadratically toward top speed. */
  accel: number;
  /** m/s^2 of braking. */
  brake: number;
  /** 0.8 loose, 1.1 planted. Scales steering authority and corner speed. */
  grip: number;
  /** Litres per second at full throttle. */
  fuelBurn: number;
  /** Litres. */
  fuelCapacity: number;
  /** Nitro charges granted at the start of a race. */
  nitroCharges: number;
  /** Extra m/s added to top speed while nitro burns. */
  nitroBoost: number;
  /** kg. Bump impulse is shared by mass. */
  mass: number;
  /** 0 planted, 1 loose tail. Visual only, drives body roll and wheel slip. */
  drift: number;
}

export const CARS: CarStats[] = [
  {
    id: 'speedster',
    name: 'Red Speedster',
    tagline: 'Fastest in a straight line. Nervous in the tight stuff.',
    bodyColor: '#d3402f',
    accentColor: '#f3e3c8',
    topSpeed: 64,
    accel: 9.4,
    brake: 22,
    grip: 0.9,
    fuelBurn: 0.7,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 11,
    mass: 880,
    drift: 0.55,
  },
  {
    id: 'coupe',
    name: 'White Coupe',
    tagline: 'The steady one. Brakes late, holds the line.',
    bodyColor: '#e8e2d4',
    accentColor: '#3f4a5a',
    topSpeed: 61,
    accel: 8.7,
    brake: 26,
    grip: 1.1,
    fuelBurn: 0.6,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 9,
    mass: 940,
    drift: 0.35,
  },
  {
    id: 'turbo',
    name: 'Purple Turbo',
    tagline: 'Quick off the line and thirsty. Punishes a missed pit.',
    bodyColor: '#7b4bb5',
    accentColor: '#f0c14b',
    topSpeed: 67,
    accel: 10.6,
    brake: 20,
    grip: 0.82,
    fuelBurn: 0.79,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 13,
    mass: 820,
    drift: 0.7,
  },
  {
    id: 'eco',
    name: 'Cyan Eco',
    tagline: 'Sips fuel, so it can skip a stop. Slow to wind up.',
    bodyColor: '#3fa8a0',
    accentColor: '#eef4f2',
    topSpeed: 57,
    accel: 7.8,
    brake: 23,
    grip: 0.98,
    fuelBurn: 0.45,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 7,
    mass: 900,
    drift: 0.4,
  },
];

export function carStats(index: number): CarStats {
  return CARS[((index % CARS.length) + CARS.length) % CARS.length]!;
}

export function carIndexById(id: CarId): number {
  const i = CARS.findIndex((c) => c.id === id);
  return i < 0 ? 0 : i;
}
