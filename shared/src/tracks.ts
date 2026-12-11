import {
  buildProfile,
  frameAt,
  type Frame,
  type TrackDef,
  type TrackProfile,
} from './track.js';
import { canyonTrack } from './tracks/canyon.js';
import { coastTrack } from './tracks/coast.js';
import { peaksTrack } from './tracks/peaks.js';

/**
 * Track registry. Tracks are plain data, so the list costs nothing to ship and
 * each profile is built on first use and cached for the life of the process.
 */
export const TRACKS: TrackDef[] = [canyonTrack, coastTrack, peaksTrack];

const profileCache = new Map<string, TrackProfile>();

export function getTrack(id: string): TrackProfile {
  const cached = profileCache.get(id);
  if (cached) return cached;
  const def = TRACKS.find((t) => t.id === id) ?? TRACKS[0]!;
  const profile = buildProfile(def);
  profileCache.set(def.id, profile);
  return profile;
}

export function trackSummaries(): Array<{
  id: string;
  name: string;
  theme: string;
  difficulty: number;
  length: number;
}> {
  return TRACKS.map((t) => ({
    id: t.id,
    name: t.name,
    theme: t.theme,
    difficulty: t.difficulty,
    length: Math.round(getTrack(t.id).length),
  }));
}

/** Everything the car mesh, camera and HUD need to place a car in the world. */
export interface CarPose {
  x: number;
  y: number;
  z: number;
  heading: number;
  /** Rise over run along the road at this point, positive uphill. */
  slope: number;
  curvature: number;
  halfWidth: number;
  frame: Frame;
}

export function carPose(profile: TrackProfile, s: number, laneX: number): CarPose {
  const f = frameAt(profile, s);
  const ahead = frameAt(profile, s + 5);
  const behind = frameAt(profile, s - 5);
  const off = laneX * f.halfWidth;
  return {
    x: f.x + f.rx * off,
    y: f.y,
    z: f.z + f.rz * off,
    heading: f.heading,
    slope: (ahead.y - behind.y) / 10,
    curvature: f.curvature,
    halfWidth: f.halfWidth,
    frame: f,
  };
}
