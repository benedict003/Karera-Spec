/**
 * Quantises pose values to a fixed low rate. Only cosmetic values pass through
 * here: camera, input, physics and the HUD keep running at display rate. That
 * contrast is the whole stop-motion trick.
 */

export class SteppedClock {
  private t = 0;
  private lastStep = -1;
  private readonly rate: number;

  constructor(rate: number) {
    this.rate = rate;
  }

  update(dt: number): void {
    this.t += dt;
  }

  /** Quantised seconds. Stable between steps. */
  get time(): number {
    return Math.floor(this.t * this.rate) / this.rate;
  }

  get step(): number {
    return Math.floor(this.t * this.rate);
  }

  /** True on the frame the pose advanced. Use it to fire one-shot pose changes. */
  get advanced(): boolean {
    const s = this.step;
    if (s === this.lastStep) return false;
    this.lastStep = s;
    return true;
  }

  /** Deterministic per-step jitter in -1..1, so a pose never flickers randomly. */
  jitter(channel: number, step = this.step): number {
    let h = (step + 1) * 374761393 + channel * 668265263;
    h = (h ^ (h >>> 13)) * 1274126177;
    h = h ^ (h >>> 16);
    return ((h >>> 0) % 2000) / 1000 - 1;
  }

  reset(): void {
    this.t = 0;
    this.lastStep = -1;
  }
}
