/**
 * Synthesised audio. No sample files, so nothing to download and nothing to
 * license, and the engine pitch maps straight onto rpm.
 *
 * Layers: two detuned saws through a lowpass for the engine, a filtered noise
 * bed for wind and tyre scrub, a swelled noise burst for nitro and a short
 * pitched thud for contact.
 */

export class GameAudio {
  private ctx: AudioContext | null = null;
  private master: GainNode | null = null;
  private engineGain: GainNode | null = null;
  private engineFilter: BiquadFilterNode | null = null;
  private oscA: OscillatorNode | null = null;
  private oscB: OscillatorNode | null = null;
  private windGain: GainNode | null = null;
  private nitroGain: GainNode | null = null;
  private nitroFilter: BiquadFilterNode | null = null;
  private muted = false;
  private running = false;

  get isRunning(): boolean {
    return this.running;
  }

  /** Must be called from a user gesture or browsers keep it suspended. */
  async start(): Promise<void> {
    if (this.running) {
      await this.ctx?.resume();
      return;
    }
    const Ctor = window.AudioContext ?? (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
    if (!Ctor) return;
    const ctx = new Ctor();
    this.ctx = ctx;
    await ctx.resume();

    const master = ctx.createGain();
    master.gain.value = this.muted ? 0 : 0.32;
    master.connect(ctx.destination);
    this.master = master;

    // Engine: two saws a fifth apart, lowpassed.
    const engineFilter = ctx.createBiquadFilter();
    engineFilter.type = 'lowpass';
    engineFilter.frequency.value = 620;
    engineFilter.Q.value = 3.5;
    const engineGain = ctx.createGain();
    engineGain.gain.value = 0;
    engineFilter.connect(engineGain);
    engineGain.connect(master);
    this.engineFilter = engineFilter;
    this.engineGain = engineGain;

    const oscA = ctx.createOscillator();
    oscA.type = 'sawtooth';
    oscA.frequency.value = 60;
    const oscB = ctx.createOscillator();
    oscB.type = 'square';
    oscB.frequency.value = 90;
    const mixB = ctx.createGain();
    mixB.gain.value = 0.4;
    oscA.connect(engineFilter);
    oscB.connect(mixB);
    mixB.connect(engineFilter);
    oscA.start();
    oscB.start();
    this.oscA = oscA;
    this.oscB = oscB;

    // Noise bed for wind and tyre.
    const noise = ctx.createBufferSource();
    noise.buffer = this.noiseBuffer(ctx, 2);
    noise.loop = true;
    const noiseFilter = ctx.createBiquadFilter();
    noiseFilter.type = 'bandpass';
    noiseFilter.frequency.value = 1100;
    noiseFilter.Q.value = 0.7;
    const windGain = ctx.createGain();
    windGain.gain.value = 0;
    noise.connect(noiseFilter);
    noiseFilter.connect(windGain);
    windGain.connect(master);
    noise.start();
    this.windGain = windGain;

    // Nitro: a separate noise path that only opens while boosting.
    const nitroNoise = ctx.createBufferSource();
    nitroNoise.buffer = this.noiseBuffer(ctx, 2);
    nitroNoise.loop = true;
    const nitroFilter = ctx.createBiquadFilter();
    nitroFilter.type = 'bandpass';
    nitroFilter.frequency.value = 900;
    nitroFilter.Q.value = 1.4;
    const nitroGain = ctx.createGain();
    nitroGain.gain.value = 0;
    nitroNoise.connect(nitroFilter);
    nitroFilter.connect(nitroGain);
    nitroGain.connect(master);
    nitroNoise.start();
    this.nitroFilter = nitroFilter;
    this.nitroGain = nitroGain;

    this.running = true;
  }

  private noiseBuffer(ctx: AudioContext, seconds: number): AudioBuffer {
    const len = Math.floor(ctx.sampleRate * seconds);
    const buf = ctx.createBuffer(1, len, ctx.sampleRate);
    const data = buf.getChannelData(0);
    let last = 0;
    for (let i = 0; i < len; i++) {
      const white = Math.random() * 2 - 1;
      last = 0.96 * last + 0.04 * white;
      data[i] = last * 3.2;
    }
    return buf;
  }

  setMuted(muted: boolean): void {
    this.muted = muted;
    if (this.master && this.ctx) {
      this.master.gain.setTargetAtTime(muted ? 0 : 0.32, this.ctx.currentTime, 0.05);
    }
  }

  get isMuted(): boolean {
    return this.muted;
  }

  /**
   * `rpm` is 0..1 of the car's rev range, `load` is throttle 0..1.
   */
  setEngine(rpm: number, load: number, active: boolean): void {
    if (!this.ctx || !this.engineGain || !this.oscA || !this.oscB || !this.engineFilter) return;
    const t = this.ctx.currentTime;
    const base = 48 + rpm * 168;
    this.oscA.frequency.setTargetAtTime(base, t, 0.06);
    this.oscB.frequency.setTargetAtTime(base * 1.51, t, 0.06);
    this.engineFilter.frequency.setTargetAtTime(420 + rpm * 2100 + load * 700, t, 0.08);
    this.engineGain.gain.setTargetAtTime(active ? 0.1 + load * 0.16 + rpm * 0.06 : 0, t, 0.1);
    this.windGain?.gain.setTargetAtTime(active ? rpm * 0.05 : 0, t, 0.15);
  }

  setNitro(on: boolean): void {
    if (!this.ctx || !this.nitroGain || !this.nitroFilter) return;
    const t = this.ctx.currentTime;
    this.nitroGain.gain.setTargetAtTime(on ? 0.16 : 0, t, on ? 0.04 : 0.18);
    this.nitroFilter.frequency.setTargetAtTime(on ? 1500 : 700, t, 0.1);
  }

  bump(strength: number): void {
    if (!this.ctx || !this.master) return;
    const ctx = this.ctx;
    const t = ctx.currentTime;
    const osc = ctx.createOscillator();
    osc.type = 'triangle';
    osc.frequency.setValueAtTime(150 + strength * 90, t);
    osc.frequency.exponentialRampToValueAtTime(48, t + 0.16);
    const g = ctx.createGain();
    g.gain.setValueAtTime(0.16 * (0.4 + strength), t);
    g.gain.exponentialRampToValueAtTime(0.001, t + 0.2);
    osc.connect(g);
    g.connect(this.master);
    osc.start(t);
    osc.stop(t + 0.22);
  }

  blip(freq = 640, duration = 0.09, gain = 0.12): void {
    if (!this.ctx || !this.master) return;
    const ctx = this.ctx;
    const t = ctx.currentTime;
    const osc = ctx.createOscillator();
    osc.type = 'square';
    osc.frequency.setValueAtTime(freq, t);
    const g = ctx.createGain();
    g.gain.setValueAtTime(gain, t);
    g.gain.exponentialRampToValueAtTime(0.001, t + duration);
    osc.connect(g);
    g.connect(this.master);
    osc.start(t);
    osc.stop(t + duration + 0.02);
  }

  dispose(): void {
    try {
      this.oscA?.stop();
      this.oscB?.stop();
      void this.ctx?.close();
    } catch {
      // Closing an already closed context is not worth reporting.
    }
    this.running = false;
  }
}
