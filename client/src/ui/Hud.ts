/**
 * The in-race HUD. Plain DOM on purpose: crisp text at any DPI, free
 * accessibility, and no extra draw calls.
 */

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
  private readonly needleEl: SVGPolygonElement;
  private readonly fuelFill: HTMLElement;
  private readonly fuelValue: HTMLElement;
  private readonly pips: HTMLElement[] = [];
  private readonly messageBox: HTMLElement;
  private readonly messageText: HTMLElement;
  private readonly messageSub: HTMLElement;
  private readonly touchLayer: HTMLElement;
  private readonly perfEl: HTMLElement;
  private messageTimer = 0;
  private lastPlace = 0;

  constructor(
    parent: HTMLElement,
    onTouch: (button: 'throttle' | 'brake' | 'nitro', down: boolean) => void,
    onSteer: (v: number) => void,
  ) {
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
      <div class="center-msg">
        <div class="center-msg__box" data-message><span data-message-text></span><small data-message-sub></small></div>
      </div>
      <div class="hud__speed">
        <svg class="speedo" viewBox="0 0 120 120" aria-hidden="true">
          <circle cx="60" cy="60" r="56" fill="#fdf5e6" />
          <circle cx="60" cy="60" r="56" fill="none" stroke="#cdb190" stroke-width="4" />
          <path d="M 20 92 A 50 50 0 0 1 100 92" fill="none" stroke="#cdb190" stroke-width="6" stroke-linecap="round" />
          <path data-arc d="M 20 92 A 50 50 0 0 1 100 92" fill="none" stroke="#b8461f" stroke-width="6" stroke-linecap="round" stroke-dasharray="0 999" />
          <polygon data-needle points="57,64 60,26 63,64" fill="#2b1a12" />
          <circle cx="60" cy="86" r="7" fill="#2b1a12" />
        </svg>
        <div class="speedo__num"><b data-speed>0</b><span>km/h</span></div>
      </div>
      <div class="hud__hint">
        <kbd>W</kbd> throttle &nbsp; <kbd>A</kbd><kbd>D</kbd> steer &nbsp; <kbd>S</kbd> brake &nbsp;
        <kbd>Space</kbd> nitro &nbsp; <kbd>R</kbd> restart
      </div>
      <div class="perf" data-perf></div>
    `;
    parent.appendChild(this.root);

    this.placeEl = this.root.querySelector('[data-place]')!;
    this.lapEl = this.root.querySelector('[data-lap]')!;
    this.clockEl = this.root.querySelector('[data-clock]')!;
    this.speedEl = this.root.querySelector('[data-speed]')!;
    this.needleEl = this.root.querySelector('[data-needle]')!;
    this.fuelFill = this.root.querySelector('[data-fuel]')!;
    this.fuelValue = this.root.querySelector('[data-fuel-value]')!;
    this.messageBox = this.root.querySelector('[data-message]')!;
    this.messageText = this.root.querySelector('[data-message-text]')!;
    this.messageSub = this.root.querySelector('[data-message-sub]')!;
    this.perfEl = this.root.querySelector('[data-perf]')!;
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
    const t = Math.min(1, s.speed / Math.max(1, s.maxSpeed));
    const angle = -130 + t * 260;
    this.needleEl.setAttribute('transform', `rotate(${angle.toFixed(1)} 60 86)`);
    const arc = this.root.querySelector('[data-arc]') as SVGPathElement | null;
    if (arc) arc.setAttribute('stroke-dasharray', `${(t * 118).toFixed(1)} 999`);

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
