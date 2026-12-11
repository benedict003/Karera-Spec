import { polarLoop, type TrackDef } from '../track.js';

/**
 * Coastline Grand Prix. A fast seaside loop: long flowing sweepers, a gentle
 * downhill run to a wide hairpin, and one tight right-handed kink before the
 * main straight. Built for carried speed; the pit lane sits on the opening
 * straight, screen-right like the canyon's.
 */
export const coastTrack: TrackDef = {
  id: 'coast',
  name: 'Coastline Grand Prix',
  theme: 'coast',
  laps: 3,
  halfWidth: 6.8,
  points: polarLoop([
    { a: 0, r: 300, e: 0, w: 1.05 },
    { a: 28, r: 330, e: 0.6, w: 1.12 },
    { a: 58, r: 315, e: 1.4, w: 1.05 },
    { a: 88, r: 270, e: 1.0, w: 1.0 },
    { a: 118, r: 285, e: 0.2, w: 1.08 },
    { a: 148, r: 330, e: -0.8, w: 1.15 },
    { a: 178, r: 345, e: -1.6, w: 1.1 },
    { a: 208, r: 300, e: -1.0, w: 1.0 },
    { a: 238, r: 240, e: -2.2, w: 0.92 },
    { a: 262, r: 225, e: -1.4, w: 0.9 },
    { a: 290, r: 265, e: -0.4, w: 1.0 },
    { a: 320, r: 310, e: 0.4, w: 1.12 },
  ]),
  pits: [{ start: 1150, end: 1320, side: -1, speedLimit: 22, entryRamp: 40 }],
  palette: {
    sky: [0.24, 0.44, 0.68],
    fog: [0.74, 0.82, 0.86],
    ground: [0.78, 0.69, 0.46],
    road: [0.36, 0.36, 0.39],
    kerbA: [0.85, 0.3, 0.24],
    kerbB: [0.95, 0.94, 0.88],
    accent: [0.14, 0.52, 0.56],
  },
  propSeed: 4211,
  musicKey: 2,
  difficulty: 2,
  aiLine: 0.5,
};
