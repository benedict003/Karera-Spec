import { polarLoop, type TrackDef } from '../track.js';

/**
 * Desert canyon. A ring of mesas with two long sweepers, one hairpin-ish
 * esses section and a crest that unloads the car. The pit lane sits on the
 * long opening straight so a player has time to commit to it.
 */
export const canyonTrack: TrackDef = {
  id: 'canyon',
  name: 'Canyon Scramble',
  theme: 'canyon',
  laps: 3,
  halfWidth: 6.4,
  points: polarLoop([
    { a: 0, r: 268, e: 0, w: 1.0 },
    { a: 30, r: 305, e: 1.8, w: 1.15 },
    { a: 62, r: 262, e: 3.6, w: 0.92 },
    { a: 92, r: 214, e: 1.2, w: 1.0 },
    { a: 122, r: 246, e: -1.4, w: 1.2 },
    { a: 152, r: 298, e: -3.2, w: 1.05 },
    { a: 182, r: 308, e: -0.8, w: 0.88 },
    { a: 212, r: 248, e: 1.6, w: 1.0 },
    { a: 242, r: 206, e: 4.6, w: 1.1 },
    { a: 272, r: 236, e: 6.2, w: 0.9 },
    { a: 302, r: 288, e: 3.0, w: 1.05 },
    { a: 332, r: 302, e: 0.9, w: 1.1 },
  ]),
  // Screen-right pit lane (side -1 in lane space renders on the driver's right).
  pits: [{ start: 1180, end: 1330, side: -1, speedLimit: 22, entryRamp: 40 }],
  palette: {
    sky: [0.35, 0.5, 0.62],
    fog: [0.93, 0.76, 0.58],
    ground: [0.68, 0.42, 0.28],
    road: [0.43, 0.37, 0.35],
    kerbA: [0.9, 0.36, 0.22],
    kerbB: [0.95, 0.9, 0.78],
    accent: [0.42, 0.62, 0.52],
  },
  propSeed: 1337,
  musicKey: 0,
  difficulty: 1,
  aiLine: 0.55,
};
