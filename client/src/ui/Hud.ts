/**
 * The in-race HUD. Plain DOM on purpose: crisp text at any DPI, free
 * accessibility, and no extra draw calls.
 */

import type { TrackProfile } from '@clay/shared';

export interface HudState {
  place: number;
  total: number;
  lap: number;
  laps: number;
  time: number;
  speed: number;
  maxSpeed: number;
  fuel01: number;
  fuelLitres: number;
  fuelCapacity: number;
  nitroCharges: number;
  nitroMax: number;
  nitroActive: boolean;
  draft: boolean;
  offroad: boolean;
  inPit: boolean;
  wrongWay: boolean;
  gearText: string;
  rpm01: number;
  /** Engine speed right now, rpm (drives the tachometer needle + readout). */
  rpmValue: number;
  /** Redline as a fraction of the 8000 rpm dial (draws the red zone). */
  redline01: number;
  /** True when sideways velocity is large enough to count as drifting. */
  drift: boolean;
}

function fmtTime(t: number): string {
  if (!Number.isFinite(t) || t < 0) return '0:00.00';
  const m = Math.floor(t / 60);
  const s = Math.floor(t % 60);
  const cs = Math.floor((t % 1) * 100);
  return `${m}:${String(s).padStart(2, '0')}.${String(cs).padStart(2, '0')}`;
}

export class Hud {
  readonly root: HTMLDivElement;
  private readonly placeEl: HTMLElement;
  private readonly lapEl: HTMLElement;
  private readonly clockEl: HTMLElement;
  private readonly speedEl: HTMLElement;
  private readonly gearEl: HTMLElement;
  private readonly driftEl: HTMLElement;
  private readonly needleEl: SVGPolygonElement;
  private readonly tachNeedleEl: SVGPolygonElement;
  private readonly redArcEl: SVGPathElement;
  private readonly rpmEl: HTMLElement;
  private readonly shiftEl: HTMLElement;
  private rpmShown = 0.1;
  private lastRedline01 = -1;
  private readonly fuelFill: HTMLElement;
  private readonly fuelValue: HTMLElement;
  private readonly pips: HTMLElement[] = [];
  private readonly wrongwayEl: HTMLElement;
  private readonly messageBox: HTMLElement;
  private readonly messageText: HTMLElement;
  private readonly messageSub: HTMLElement;
  private readonly touchLayer: HTMLElement;
  private readonly perfEl: HTMLElement;
  private messageTimer = 0;
  private lastPlace = 0;
  private readonly minimapCtx: CanvasRenderingContext2D | null;
  private mapPoints: Array<{ x: number; z: number }> = [];
  private mapPit: { x: number; z: number } | null = null;
  private mapCx = 0;
  private mapCz = 0;
  private mapScale = 1;

  constructor(
    parent: HTMLElement,
    onTouch: (button: 'throttle' | 'brake' | 'nitro', down: boolean) => void,
    onSteer: (v: number) => void,
  ) {
    // Tachometer tick ring: 0-8 (x1000 rpm) swept over the same 260° as the
    // speedometer needle, centred on the dial centre like its arc.
    const tickStr: string[] = [];
    for (let v = 0; v <= 8; v++) {
      const th = ((-130 + 260 * (v / 8)) * Math.PI) / 180;
      const x1 = 60 + 43 * Math.sin(th);
      const y1 = 60 - 43 * Math.cos(th);
      const x2 = 60 + 49 * Math.sin(th);
      const y2 = 60 - 49 * Math.cos(th);
      const lx = 60 + 33 * Math.sin(th);
      const ly = 60 - 33 * Math.cos(th);
      tickStr.push(
        `<line x1="${x1.toFixed(1)}" y1="${y1.toFixed(1)}" x2="${x2.toFixed(1)}" y2="${y2.toFixed(1)}" stroke="#2b1a12" stroke-width="2" />`,
      );
      tickStr.push(
        `<text x="${lx.toFixed(1)}" y="${(ly + 3).toFixed(1)}" text-anchor="middle" font-size="10" font-weight="700" fill="#2b1a12">${v}</text>`,
      );
    }
    this.root = document.createElement('div');
    this.root.className = 'hud';
    this.root.innerHTML = `
      <div class="hud__pos">
        <div class="hud__place" aria-live="polite"><span data-place>1</span><sup data-total>/8</sup></div>
        <div class="hud__laps slab" style="padding:6px 10px">
          <p class="kicker">Lap</p>
          <b data-lap>1/3</b>
        </div>
      </div>
      <div class="hud__clock" data-clock>0:00.00</div>
      <div class="hud__right">
        <div class="gauge">
          <div class="gauge__label"><span>Fuel</span><span class="gauge__value" data-fuel-value>70 L</span></div>
          <div class="fuel__track"><div class="fuel__fill" data-fuel></div></div>
        </div>
        <div class="gauge">
          <div class="gauge__label"><span>Nitro</span><span class="gauge__value" data-nitro-value>3</span></div>
          <div class="pips" data-pips></div>
        </div>
      </div>
      <div class="wrongway" data-wrongway>Wrong way!</div>
      <div class="center-msg">
        <div class="center-msg__box" data-message><span data-message-text></span><small data-message-sub></small></div>
      </div>
      <div class="hud__speed">
        <div class="tach">
          <svg class="tach__dial" viewBox="0 0 120 120" aria-hidden="true">
            <circle cx="60" cy="60" r="56" fill="#fdf5e6" />
            <circle cx="60" cy="60" r="56" fill="none" stroke="#cdb190" stroke-width="4" />
            ${tickStr.join('')}
            <path data-redarc fill="none" stroke="#b3232a" stroke-width="6" stroke-linecap="round" />
            <polygon data-tach-needle points="57,64 60,26 63,64" fill="#b3232a" />
            <circle cx="60" cy="86" r="7" fill="#2b1a12" />
          </svg>
          <div class="tach__num"><b data-rpm>900</b><span>rpm</span></div>
          <div class="tach__shift" data-shift>Shift</div>
        </div>
        <div class="speedo-wrap">
          <svg class="speedo" viewBox="0 0 120 120" aria-hidden="true">
            <circle cx="60" cy="60" r="56" fill="#fdf5e6" />
            <circle cx="60" cy="60" r="56" fill="none" stroke="#cdb190" stroke-width="4" />
            <path d="M 20 92 A 50 50 0 0 1 100 92" fill="none" stroke="#cdb190" stroke-width="6" stroke-linecap="round" />
            <path data-arc d="M 20 92 A 50 50 0 0 1 100 92" fill="none" stroke="#b8461f" stroke-width="6" stroke-linecap="round" stroke-dasharray="0 999" />
            <polygon data-needle points="57,64 60,26 63,64" fill="#2b1a12" />
            <circle cx="60" cy="86" r="7" fill="#2b1a12" />
          </svg>
          <div class="speedo__num"><b data-speed>0</b><span>km/h</span></div>
          <div class="speedo__gear" data-gear>1</div>
          <div class="drift-badge" data-drift>Drift</div>
        </div>
      </div>
      <canvas class="minimap" data-minimap width="300" height="300" aria-hidden="true"></canvas>
      <div class="hud__hint">
        <kbd>W</kbd> throttle &nbsp; <kbd>A</kbd><kbd>D</kbd> steer &nbsp; <kbd>S</kbd> brake &nbsp;
        <kbd>S</kbd> front brake &nbsp; <kbd>Space</kbd> rear brake &nbsp; <kbd>Shift</kbd> nitro &nbsp; <kbd>E</kbd><kbd>Q</kbd> shift &nbsp; <kbd>T</kbd> auto/manual &nbsp; <kbd>B</kbd> ABS &nbsp; <kbd>C</kbd> TCS &nbsp; <kbd>V</kbd> stability &nbsp; <kbd>H</kbd> handbrake &nbsp; <kbd>R</kbd> restart &nbsp; <kbd>~</kbd> telemetry
      </div>
      <div class="perf" data-perf></div>
    `;
    parent.appendChild(this.root);

    this.placeEl = this.root.querySelector('[data-place]')!;
    this.lapEl = this.root.querySelector('[data-lap]')!;
    this.clockEl = this.root.querySelector('[data-clock]')!;
    this.speedEl = this.root.querySelector('[data-speed]')!;
    this.gearEl = this.root.querySelector('[data-gear]')!;
    this.driftEl = this.root.querySelector('[data-drift]')!;
    this.needleEl = this.root.querySelector('[data-needle]')!;
    this.tachNeedleEl = this.root.querySelector('[data-tach-needle]')!;
    this.redArcEl = this.root.querySelector('[data-redarc]')!;
    this.rpmEl = this.root.querySelector('[data-rpm]')!;
    this.shiftEl = this.root.querySelector('[data-shift]')!;
    this.fuelFill = this.root.querySelector('[data-fuel]')!;
    this.fuelValue = this.root.querySelector('[data-fuel-value]')!;
    this.wrongwayEl = this.root.querySelector('[data-wrongway]')!;
    this.messageBox = this.root.querySelector('[data-message]')!;
    this.messageText = this.root.querySelector('[data-message-text]')!;
    this.messageSub = this.root.querySelector('[data-message-sub]')!;
    this.perfEl = this.root.querySelector('[data-perf]')!;
    this.minimapCtx = (this.root.querySelector('[data-minimap]') as HTMLCanvasElement).getContext('2d');
    const pips = this.root.querySelector('[data-pips]')!;
    for (let i = 0; i < 3; i++) {
      const pip = document.createElement('span');
      pip.className = 'pip';
      pips.appendChild(pip);
      this.pips.push(pip);
    }

    this.touchLayer = document.createElement('div');
    this.touchLayer.className = 'touch';
    this.touchLayer.innerHTML = `
      <div class="touch__pad">
        <button class="touch__btn" data-touch="left" aria-label="Steer left">&#8592;</button>
        <button class="touch__btn" data-touch="right" aria-label="Steer right">&#8594;</button>
      </div>
      <div class="touch__pad">
        <button class="touch__btn" data-touch="brake" aria-label="Brake">Brake</button>
        <button class="touch__btn" data-touch="throttle" aria-label="Throttle">Go</button>
        <button class="touch__btn touch__btn--nitro" data-touch="nitro" aria-label="Nitro">Nitro</button>
      </div>
    `;
    parent.appendChild(this.touchLayer);

    const bindHold = (el: HTMLElement, name: string) => {
      const down = (e: PointerEvent) => {
        e.preventDefault();
        el.classList.add('is-down');
        el.setPointerCapture?.(e.pointerId);
        if (name === 'left') onSteer(-1);
        else if (name === 'right') onSteer(1);
        else onTouch(name as 'throttle' | 'brake' | 'nitro', true);
      };
      const up = () => {
        el.classList.remove('is-down');
        if (name === 'left' || name === 'right') onSteer(0);
        else onTouch(name as 'throttle' | 'brake' | 'nitro', false);
      };
      el.addEventListener('pointerdown', down);
      el.addEventListener('pointerup', up);
      el.addEventListener('pointercancel', up);
      el.addEventListener('pointerleave', (e) => {
        if (e.buttons === 0) up();
      });
    };

    for (const el of Array.from(this.touchLayer.querySelectorAll<HTMLElement>('[data-touch]'))) {
      bindHold(el, el.dataset.touch!);
    }

    this.touchLayer.querySelectorAll<HTMLElement>('[data-touch]').forEach((el) => {
      if (el.dataset.touch === 'nitro') onTouch('nitro', false);
    });
  }

  /** Precomputes the track outline for the minimap (north-up, whole loop). */
  setMinimapTrack(profile: TrackProfile): void {
    const size = 300;
    const pad = 30;
    const spanX = Math.max(1, profile.maxX - profile.minX);
    const spanZ = Math.max(1, profile.maxZ - profile.minZ);
    this.mapCx = (profile.minX + profile.maxX) / 2;
    this.mapCz = (profile.minZ + profile.maxZ) / 2;
    this.mapScale = Math.min((size - pad * 2) / spanX, (size - pad * 2) / spanZ);
    const stride = Math.max(1, Math.floor(profile.count / 260));
    this.mapPoints = [];
    for (let i = 0; i < profile.count; i += stride) {
      this.mapPoints.push({ x: profile.x[i]!, z: profile.z[i]! });
    }
    const pit = profile.def.pits[0];
    if (pit) {
      const idx = Math.min(profile.count - 1, Math.round((pit.start + 60) / profile.ds));
      this.mapPit = { x: profile.x[idx]!, z: profile.z[idx]! };
    } else {
      this.mapPit = null;
    }
    this.drawMinimap([]);
  }

  /** Draws the track loop, the pit marker, and every car's dot. */
  drawMinimap(dots: ReadonlyArray<{ x: number; z: number; you: boolean }>): void {
    const ctx = this.minimapCtx;
    if (!ctx || this.mapPoints.length < 2) return;
    const px = (x: number) => 150 + (x - this.mapCx) * this.mapScale;
    const py = (z: number) => 150 + (z - this.mapCz) * this.mapScale;
    ctx.clearRect(0, 0, 300, 300);

    const strokePath = (width: number, style: string) => {
      ctx.beginPath();
      this.mapPoints.forEach((p, i) => {
        if (i === 0) ctx.moveTo(px(p.x), py(p.z));
        else ctx.lineTo(px(p.x), py(p.z));
      });
      ctx.closePath();
      ctx.lineWidth = width;
      ctx.strokeStyle = style;
      ctx.lineJoin = 'round';
      ctx.stroke();
    };
    strokePath(13, 'rgba(16, 9, 6, 0.55)');
    strokePath(7, '#fdf5e6');
    strokePath(2, 'rgba(43, 26, 18, 0.45)');

    if (this.mapPit) {
      ctx.fillStyle = '#ffd34d';
      ctx.fillRect(px(this.mapPit.x) - 5, py(this.mapPit.z) - 5, 10, 10);
    }
    for (const d of dots) {
      ctx.beginPath();
      ctx.arc(px(d.x), py(d.z), d.you ? 7 : 5, 0, Math.PI * 2);
      ctx.fillStyle = d.you ? '#ffd34d' : '#ff6a3d';
      ctx.fill();
      ctx.lineWidth = 2.5;
      ctx.strokeStyle = '#2b1a12';
      ctx.stroke();
    }
  }

  setLive(live: boolean): void {
    this.root.classList.toggle('is-live', live);
    this.touchLayer.classList.toggle('is-on', live && matchMedia('(pointer: coarse)').matches);
  }

  showTouch(show: boolean): void {
    this.touchLayer.classList.toggle('is-on', show);
  }

  setPerf(text: string | null): void {
    this.perfEl.textContent = text ?? '';
    this.perfEl.classList.toggle('is-on', !!text);
  }

  message(text: string, sub = '', seconds = 1.4): void {
    this.messageText.textContent = text;
    this.messageSub.textContent = sub;
    this.messageBox.classList.add('is-on');
    this.messageTimer = seconds;
  }

  update(dt: number, s: HudState): void {
    if (this.messageTimer > 0) {
      this.messageTimer -= dt;
      if (this.messageTimer <= 0) this.messageBox.classList.remove('is-on');
    }

    if (s.place !== this.lastPlace) {
      this.placeEl.textContent = String(s.place);
      this.lastPlace = s.place;
    }
    (this.root.querySelector('[data-total]') as HTMLElement).textContent = `/${s.total}`;
    this.lapEl.textContent = `${Math.min(s.lap + 1, s.laps)}/${s.laps}`;
    this.clockEl.textContent = fmtTime(s.time);

    const kmh = Math.round(s.speed * 3.6);
    this.speedEl.textContent = String(kmh);
    // Needle sweeps 260 degrees from -130 to +130.
    const t = Math.max(0, Math.min(1, s.speed / Math.max(1, s.maxSpeed)));
    this.wrongwayEl.classList.toggle('is-on', s.wrongWay);
    const angle = -130 + t * 260;
    this.needleEl.setAttribute('transform', `rotate(${angle.toFixed(1)} 60 86)`);
    void t;
    this.gearEl.textContent = s.gearText;
    this.driftEl.classList.toggle('is-on', s.drift);
    const arc = this.root.querySelector('[data-arc]') as SVGPathElement | null;
    if (arc) arc.setAttribute('stroke-dasharray', `${(Math.max(0, Math.min(1, s.rpm01)) * 118).toFixed(1)} 999`);

    // Tachometer: red zone follows this car's redline on the fixed 8000 rpm
    // dial; the needle lags the revs like a real gauge and buzzes on the
    // limiter. The SHIFT lamp arms at 88% of redline, strobes at the cut.
    const redValue = s.redline01 * 8000;
    if (Math.abs(s.redline01 - this.lastRedline01) > 0.001) {
      this.lastRedline01 = s.redline01;
      const f0 = Math.max(0, Math.min(1, s.redline01));
      const th0 = ((-130 + 260 * f0) * Math.PI) / 180;
      const x0 = 60 + 50 * Math.sin(th0);
      const y0 = 60 - 50 * Math.cos(th0);
      this.redArcEl.setAttribute('d', `M ${x0.toFixed(1)} ${y0.toFixed(1)} A 50 50 0 0 1 98.3 92.1`);
    }
    const target01 = Math.max(0, Math.min(1, s.rpmValue / 8000));
    this.rpmShown += (target01 - this.rpmShown) * Math.min(1, dt * 16);
    let shown = this.rpmShown;
    if (s.rpmValue >= redValue * 0.97) {
      shown = Math.max(0, Math.min(1, shown + Math.sin(performance.now() * 0.045) * 0.006));
    }
    this.tachNeedleEl.setAttribute('transform', `rotate(${(-130 + shown * 260).toFixed(1)} 60 86)`);
    this.rpmEl.textContent = (Math.round(s.rpmValue / 10) * 10).toLocaleString('en-US');
    this.shiftEl.classList.toggle('is-on', s.rpmValue >= redValue * 0.88);
    this.shiftEl.classList.toggle('is-limit', s.rpmValue >= redValue * 0.97);

    const fuel = Math.max(0, Math.min(1, s.fuel01));
    this.fuelFill.style.width = `${(fuel * 100).toFixed(1)}%`;
    this.fuelFill.classList.toggle('is-low', fuel < 0.22);
    this.fuelValue.textContent = `${s.fuelLitres.toFixed(0)} L`;

    for (let i = 0; i < this.pips.length; i++) {
      const pip = this.pips[i]!;
      const full = i < s.nitroCharges;
      const burning = s.nitroActive && i === s.nitroCharges;
      pip.classList.toggle('is-full', full || burning);
      pip.classList.toggle('is-burning', burning);
    }
    (this.root.querySelector('[data-nitro-value]') as HTMLElement).textContent = String(
      s.nitroCharges,
    );
  }
}
