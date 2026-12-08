/** Menu, pause and results screens. Plain DOM, one screen at a time. */

import { CARS, type TrackDef } from '@clay/shared';

export interface ResultsRow {
  place: number;
  name: string;
  carIndex: number;
  time: number;
  bestLap: number;
  isYou: boolean;
  isBot: boolean;
}

function fmt(t: number): string {
  if (!Number.isFinite(t) || t <= 0) return '-';
  const m = Math.floor(t / 60);
  const s = Math.floor(t % 60);
  const cs = Math.floor((t % 1) * 100);
  return `${m}:${String(s).padStart(2, '0')}.${String(cs).padStart(2, '0')}`;
}

function statBar(label: string, value: number, max: number): string {
  const pct = Math.max(6, Math.min(100, (value / max) * 100));
  return `<div class="stat"><span>${label}</span><div class="stat__bar"><i style="width:${pct.toFixed(0)}%"></i></div></div>`;
}

export class Screens {
  private readonly host: HTMLElement;
  private current: HTMLElement | null = null;
  private selectedCar = 0;

  constructor(host: HTMLElement) {
    this.host = host;
  }

  get isOpen(): boolean {
    return this.current !== null;
  }

  hide(): void {
    this.current?.remove();
    this.current = null;
  }

  private mount(html: string): HTMLElement {
    this.hide();
    const el = document.createElement('div');
    el.className = 'screen';
    el.innerHTML = html;
    this.host.appendChild(el);
    this.current = el;
    return el;
  }

  showMenu(track: TrackDef, trackLength: number, onStart: (carIndex: number) => void): void {
    const cards = CARS.map((car) => {
      const idx = CARS.indexOf(car);
      return `
        <button class="car-card${idx === this.selectedCar ? ' is-picked' : ''}" data-car="${idx}">
          <div class="car-card__swatch" style="background:${car.bodyColor}"></div>
          <h3 class="car-card__name">${car.name}</h3>
          <p class="car-card__tag">${car.tagline}</p>
          <div class="stats">
            ${statBar('Speed', car.topSpeed - 52, 16)}
            ${statBar('Accel', car.accel - 6, 6)}
            ${statBar('Grip', car.grip - 0.7, 0.5)}
            ${statBar('Economy', 1.0 - car.fuelBurn + 0.35, 0.7)}
          </div>
        </button>`;
    }).join('');

    const el = this.mount(`
      <div class="screen__inner">
        <div class="brand">
          <h1>Clay Circuit</h1>
          <p>Stop-motion racing on a tabletop made of clay. Three laps, one tank that will not last, and a pit lane you have to steer into.</p>
        </div>
        <div class="track-strip">
          <span>${track.name}</span>
          <span><b>${Math.round(trackLength)}</b> m</span>
          <span><b>${track.laps}</b> laps</span>
          <span>4 rivals</span>
        </div>
        <div class="card-grid">${cards}</div>
        <div class="actions">
          <button class="btn" data-start>Start race</button>
        </div>
      </div>
    `);

    el.querySelectorAll<HTMLButtonElement>('[data-car]').forEach((card) => {
      card.addEventListener('click', () => {
        this.selectedCar = Number(card.dataset.car);
        el.querySelectorAll('[data-car]').forEach((c) => c.classList.remove('is-picked'));
        card.classList.add('is-picked');
      });
    });

    el.querySelector('[data-start]')!.addEventListener('click', () => {
      onStart(this.selectedCar);
    });
  }

  showPause(onResume: () => void, onRestart: () => void, onMenu: () => void): void {
    const el = this.mount(`
      <div class="screen__inner" style="max-width:420px">
        <div class="results">
          <h2>Paused</h2>
          <div class="actions" style="justify-content:flex-start">
            <button class="btn" data-resume>Resume</button>
            <button class="btn btn--ghost" data-restart>Restart</button>
            <button class="btn btn--ghost" data-menu>Garage</button>
          </div>
        </div>
      </div>
    `);
    el.querySelector('[data-resume]')!.addEventListener('click', onResume);
    el.querySelector('[data-restart]')!.addEventListener('click', onRestart);
    el.querySelector('[data-menu]')!.addEventListener('click', onMenu);
  }

  showResults(rows: ResultsRow[], onRestart: () => void, onMenu: () => void): void {
    const items = rows
      .map(
        (r) => `
        <li class="${r.isYou ? 'is-you' : ''}">
          <span class="num">${r.place}</span>
          <span>${r.name}${r.isBot ? ' <small>(bot)</small>' : ''}</span>
          <span class="time">${r.time > 0 ? fmt(r.time) : fmt(r.bestLap)}</span>
        </li>`,
      )
      .join('');

    const el = this.mount(`
      <div class="screen__inner" style="max-width:560px">
        <div class="results">
          <h2>Race over</h2>
          <ol>${items}</ol>
          <div class="actions" style="justify-content:flex-start;margin-top:14px">
            <button class="btn" data-restart>Race again</button>
            <button class="btn btn--ghost" data-menu>Garage</button>
          </div>
        </div>
      </div>
    `);
    el.querySelector('[data-restart]')!.addEventListener('click', onRestart);
    el.querySelector('[data-menu]')!.addEventListener('click', onMenu);
  }

  showLoading(text: string): void {
    this.mount(`
      <div class="screen__inner" style="max-width:320px">
        <div class="results"><h2>${text}</h2></div>
      </div>
    `);
  }

  showError(title: string, detail: string): void {
    this.mount(`
      <div class="screen__inner" style="max-width:520px">
        <div class="results">
          <h2>${title}</h2>
          <p style="font-size:13px;line-height:1.5;color:var(--ink-soft)">${detail}</p>
          <div class="actions" style="justify-content:flex-start;margin-top:12px">
            <button class="btn" onclick="location.reload()">Reload</button>
          </div>
        </div>
      </div>
    `);
  }
}
