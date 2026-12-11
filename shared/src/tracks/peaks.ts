import { polarLoop, type TrackDef } from '../track.js';

/**
 * Forest Rush. A tight mountain loop: short straights, a switchback pair, a
 * fast crest that unloads the car, and the tightest hairpin in the game just
 * before the pit straight. Narrow, hilly, and the hardest of the three.
 */
export const peaksTrack: TrackDef = {
  id: 'peaks',
  name: 'Forest Rush',
  theme: 'peaks',
  laps: 3,
  halfWidth: 5.9,
  points: polarLoop([
    { a: 0, r: 215, e: 0, w: 1.0 },
    { a: 32, r: 250, e: 2.6, w: 1.06 },
    { a: 62, r: 205, e: 5.2, w: 0.9 },
    { a: 92, r: 178, e: 3.4, w: 0.88 },
    { a: 120, r: 230, e: 0.8, w: 1.02 },
    { a: 150, r: 262, e: -1.8, w: 1.1 },
    { a: 180, r: 240, e: -3.4, w: 0.98 },
    { a: 210, r: 196, e: -1.6, w: 0.9 },
    { a: 238, r: 172, e: 1.2, w: 0.86 },
    { a: 268, r: 205, e: 3.8, w: 0.95 },
    { a: 298, r: 242, e: 2.2, w: 1.08 },
    { a: 330, r: 228, e: 0.8, w: 1.02 },
  ]),
  pits: [{ start: 920, end: 1070, side: -1, speedLimit: 20, entryRamp: 36 }],
  palette: {
    sky: [0.29, 0.42, 0.58],
    fog: [0.72, 0.78, 0.82],
    ground: [0.34, 0.5, 0.3],
    road: [0.32, 0.33, 0.36],
    kerbA: [0.88, 0.72, 0.2],
    kerbB: [0.93, 0.92, 0.86],
    accent: [0.66, 0.32, 0.22],
  },
  propSeed: 9021,
  musicKey: 4,
  difficulty: 3,
  aiLine: 0.65,
};
