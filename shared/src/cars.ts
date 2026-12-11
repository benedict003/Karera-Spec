/**
 * The catalogue. Stats are the only place balance lives; the simulation reads
 * them and nothing else hard-codes a car's behaviour.
 *
 * Fifteen cars across five rarities (Common → Icon). Prices live in
 * `economy.ts`; roughly, at average race pay a Rare costs about three days of
 * racing (~30 races), Epics about a week, Icons a month — the grind is the
 * horizon-mode loop of earn → buy → upgrade → earn faster.
 */

export type CarId =
  | 'coupe'
  | 'eco'
  | 'civic'
  | 'speedster'
  | 'silvia'
  | 'turbo'
  | 'trueno'
  | 'wrx'
  | 'm3'
  | 'mustang'
  | 'rx7'
  | 'supra'
  | 'quattro'
  | 'porsche'
  | 'gtr';

export type Rarity = 'Common' | 'Rare' | 'Epic' | 'Legendary' | 'Icon';

/** Driven wheels: front, rear, or all. Drives launch traction and power-on balance. */
export type Drivetrain = 'f' | 'r' | 'a';

export interface CarStats {
  id: CarId;
  name: string;
  tagline: string;
  rarity: Rarity;
  /** Manufacturer for the shop tabs/detail panel (Clay = original cars). */
  brand: string;
  /** Which wheels are driven. FWD pushes wide on power, RWD rotates, AWD splits. */
  drive: Drivetrain;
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
  /**
   * 0 planted, 1 loose tail. Scales how willingly the car rotates (less
   * speed-sensitive steering falloff, earlier breakaway) and visual slip.
   */
  drift: number;
  /** Engine idle speed, rpm (tachometer dial zero point). */
  idleRpm: number;
  /** Engine redline, rpm (tachometer red zone and shift light). */
  redlineRpm: number;
}

export const CARS: CarStats[] = [
  {
    id: 'coupe',
    name: 'White Coupe',
    tagline: 'The steady one. Brakes late, holds the line.',
    rarity: 'Common',
    brand: 'Clay',
    drive: 'r',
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
    idleRpm: 900,
    redlineRpm: 6500,
  },
  {
    id: 'eco',
    name: 'Cyan Eco',
    tagline: 'Sips fuel, so it can skip a stop. Slow to wind up.',
    rarity: 'Common',
    brand: 'Clay',
    drive: 'f',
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
    idleRpm: 750,
    redlineRpm: 5500,
  },
  {
    id: 'civic',
    name: 'Honda Civic Type R',
    tagline: 'Front-drive scalpel. Points where you aim it.',
    rarity: 'Rare',
    brand: 'Honda',
    drive: 'f',
    bodyColor: '#e8e8e6',
    accentColor: '#c8102e',
    topSpeed: 62,
    accel: 9.0,
    brake: 25,
    grip: 1.08,
    fuelBurn: 0.62,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 9,
    mass: 1440,
    drift: 0.35,
    idleRpm: 900,
    redlineRpm: 7800,
  },
  {
    id: 'speedster',
    name: 'Red Speedster',
    tagline: 'Fastest in a straight line. Nervous in the tight stuff.',
    rarity: 'Rare',
    brand: 'Clay',
    drive: 'r',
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
    idleRpm: 950,
    redlineRpm: 7000,
  },
  {
    id: 'silvia',
    name: 'Nissan Silvia S13',
    tagline: 'Lightweight drift spec. Tail-happy by design.',
    rarity: 'Rare',
    brand: 'Nissan',
    drive: 'r',
    bodyColor: '#b9bdc2',
    accentColor: '#23272c',
    topSpeed: 63,
    accel: 9.6,
    brake: 25,
    grip: 1.02,
    fuelBurn: 0.68,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 11,
    mass: 1020,
    drift: 0.75,
    idleRpm: 850,
    redlineRpm: 7400,
  },
  {
    id: 'turbo',
    name: 'Purple Turbo',
    tagline: 'Quick off the line and thirsty. Punishes a missed pit.',
    rarity: 'Epic',
    brand: 'Clay',
    drive: 'r',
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
    idleRpm: 900,
    redlineRpm: 7200,
  },
  {
    id: 'trueno',
    name: 'Panda Trueno',
    tagline: 'Light, rear-driven and happy sideways. Pop-up lights, no traction aids.',
    rarity: 'Epic',
    brand: 'Toyota',
    drive: 'r',
    bodyColor: '#f2efe6',
    accentColor: '#9a9a9d',
    topSpeed: 60,
    accel: 8.8,
    brake: 25,
    grip: 1.04,
    fuelBurn: 0.55,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 9,
    mass: 900,
    drift: 0.62,
    idleRpm: 800,
    redlineRpm: 7400,
  },
  {
    id: 'wrx',
    name: 'Subaru Impreza WRX',
    tagline: 'All-wheel-drive traction whatever the sky does.',
    rarity: 'Epic',
    brand: 'Subaru',
    drive: 'a',
    bodyColor: '#2456a8',
    accentColor: '#c9a227',
    topSpeed: 64,
    accel: 10.2,
    brake: 26,
    grip: 1.12,
    fuelBurn: 0.72,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 10,
    mass: 1250,
    drift: 0.3,
    idleRpm: 800,
    redlineRpm: 7000,
  },
  {
    id: 'm3',
    name: 'BMW M3 E30',
    tagline: 'Box-flared saloon that revs to the moon.',
    rarity: 'Epic',
    brand: 'BMW',
    drive: 'r',
    bodyColor: '#eceae4',
    accentColor: '#1f4e9c',
    topSpeed: 65,
    accel: 10.0,
    brake: 25,
    grip: 1.06,
    fuelBurn: 0.66,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 11,
    mass: 1150,
    drift: 0.5,
    idleRpm: 900,
    redlineRpm: 7400,
  },
  {
    id: 'mustang',
    name: 'Ford Mustang GT',
    tagline: 'Big V8, long bonnet, send it sideways.',
    rarity: 'Legendary',
    brand: 'Ford',
    drive: 'r',
    bodyColor: '#b3232a',
    accentColor: '#1c1c1e',
    topSpeed: 69,
    accel: 10.8,
    brake: 24,
    grip: 0.92,
    fuelBurn: 0.85,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 12,
    mass: 1550,
    drift: 0.65,
    idleRpm: 750,
    redlineRpm: 7500,
  },
  {
    id: 'rx7',
    name: 'Mazda RX-7 FD',
    tagline: 'Twin-turbo rotary wedge. Thirsty, glorious.',
    rarity: 'Legendary',
    brand: 'Mazda',
    drive: 'r',
    bodyColor: '#a31621',
    accentColor: '#1c1c1e',
    topSpeed: 68,
    accel: 11.2,
    brake: 25,
    grip: 1.05,
    fuelBurn: 0.8,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 12,
    mass: 1280,
    drift: 0.6,
    idleRpm: 900,
    redlineRpm: 8000,
  },
  {
    id: 'supra',
    name: 'Toyota Supra MK4',
    tagline: 'Twin-turbo straight-six icon. Boost always.',
    rarity: 'Legendary',
    brand: 'Toyota',
    drive: 'r',
    bodyColor: '#b9bec4',
    accentColor: '#23272c',
    topSpeed: 71,
    accel: 10.9,
    brake: 25,
    grip: 1.0,
    fuelBurn: 0.78,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 12,
    mass: 1500,
    drift: 0.55,
    idleRpm: 800,
    redlineRpm: 7000,
  },
  {
    id: 'quattro',
    name: 'Audi Sport quattro',
    tagline: 'The original rally weapon. Grip for days.',
    rarity: 'Icon',
    brand: 'Audi',
    drive: 'a',
    bodyColor: '#a51f26',
    accentColor: '#e8e2d4',
    topSpeed: 70,
    accel: 11.6,
    brake: 26,
    grip: 1.14,
    fuelBurn: 0.82,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 12,
    mass: 1300,
    drift: 0.25,
    idleRpm: 900,
    redlineRpm: 7000,
  },
  {
    id: 'porsche',
    name: 'Porsche 911 Carrera',
    tagline: 'Rear-engined precision. Respects momentum.',
    rarity: 'Icon',
    brand: 'Porsche',
    drive: 'r',
    bodyColor: '#e3b505',
    accentColor: '#1c1c1e',
    topSpeed: 73,
    accel: 11.8,
    brake: 27,
    grip: 1.1,
    fuelBurn: 0.8,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 12,
    mass: 1400,
    drift: 0.45,
    idleRpm: 900,
    redlineRpm: 7800,
  },
  {
    id: 'gtr',
    name: 'Nissan GT-R',
    tagline: 'Twin-turbo all-wheel-drive supercar killer.',
    rarity: 'Icon',
    brand: 'Nissan',
    drive: 'a',
    bodyColor: '#5c6167',
    accentColor: '#c0c4c9',
    topSpeed: 75,
    accel: 12.4,
    brake: 28,
    grip: 1.12,
    fuelBurn: 0.9,
    fuelCapacity: 70,
    nitroCharges: 3,
    nitroBoost: 12,
    mass: 1760,
    drift: 0.3,
    idleRpm: 900,
    redlineRpm: 7100,
  },
];

export function carStats(index: number): CarStats {
  return CARS[((index % CARS.length) + CARS.length) % CARS.length]!;
}

export function carIndexById(id: CarId): number {
  const i = CARS.findIndex((c) => c.id === id);
  return i < 0 ? 0 : i;
}
