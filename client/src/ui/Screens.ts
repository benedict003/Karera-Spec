/** Menu, shop, pause and results screens. Plain DOM, one screen at a time. */

import {
  CARS,
  PLACE_BONUS,
  RACE_BASE_REWARD,
  carPrice,
  UPGRADE_MAX,
  formatCredits,
  racesToAfford,
  ownedCarIds,
  tuningFor,
  upgradeCost,
  type CarId,
  type PlayerProfile,
  type TrackDef,
  type UpgradeKind,
} from '@clay/shared';

export interface ResultsRow {
  place: number;
  name: string;
  carIndex: number;
  time: number;
  bestLap: number;
  isYou: boolean;
  isBot: boolean;
}

export interface GarageOptions {
  driver: PlayerProfile;
  selectedCar: number;
  tracks: Array<{
    id: string;
    name: string;
    theme: string;
    difficulty: number;
    length: number;
  }>;
  selectedTrackId: string;
  onTrack: (trackId: string) => void;
  selectedMode: 'race' | 'free';
  onMode: (mode: 'race' | 'free') => void;
  onPick?: (carIndex: number) => void;
  onUpgrade: (carId: CarId, kind: UpgradeKind) => Promise<string | null>;
  onPaint: (carId: CarId, color: string) => Promise<string | null>;
  onStart: (carIndex: number) => void;
  onShop: () => void;
  onBack: () => void;
}

export interface ShopOptions {
  driver: PlayerProfile;
  /** Returns a player-facing problem, or null when the purchase went through. */
  onBuy: (carId: CarId) => Promise<string | null>;
  onGarage: () => void;
  onBack: () => void;
}

export interface ResultsOptions {
  onRestart: () => void;
  onMenu: () => void;
  /** Credits this race paid, and the balance that follows it. */
  payout: number;
  balance: number;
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

function credits(amount: number): string {
  return `${formatCredits(amount)} cr`;
}

/** Forza-style performance class from a blended pace index. */
function carClass(car: (typeof CARS)[number]): { cls: string; pi: number } {
  const pi = Math.round(car.topSpeed * 3 + car.accel * 22 + car.grip * 180);
  const cls = pi < 500 ? 'D' : pi < 600 ? 'C' : pi < 700 ? 'B' : pi < 800 ? 'A' : pi < 900 ? 'S1' : 'S2';
  return { cls, pi };
}

/** 0–10 display stats for the detail panel, Forza-style. */
function stat10(car: (typeof CARS)[number]): Array<[string, string]> {
  const clamp10 = (v: number) => Math.max(0, Math.min(10, v)).toFixed(1);
  const launch = car.accel / 12.4 * 10 + (car.drive === 'a' ? 1 : car.drive === 'r' ? 0.3 : -0.5);
  const offroad = car.grip * 7 - car.drift * 2 + (car.drive === 'a' ? 1.5 : car.drive === 'f' ? 0.8 : 0);
  return [
    ['Speed', clamp10(((car.topSpeed - 50) / 25) * 10)],
    ['Handling', clamp10(car.grip * 8)],
    ['Acceleration', clamp10((car.accel / 12.4) * 10)],
    ['Launch', clamp10(launch)],
    ['Braking', clamp10((car.brake / 28) * 10)],
    ['Offroad', clamp10(offroad)],
  ];
}

/** Model name without the brand prefix, as Forza plates it on the card. */
function shortName(car: (typeof CARS)[number]): string {
  return car.name.startsWith(`${car.brand} `) ? car.name.slice(car.brand.length + 1) : car.name;
}

/** Stylized side-profile silhouette tinted in the car's colour. */
function carSilhouette(color: string): string {
  return `<svg viewBox="0 0 220 84" class="shop-card2__svg" aria-hidden="true">
    <path d="M6 62 L18 48 L52 42 L78 24 L128 22 L158 40 L196 46 L212 58 L214 66 L182 66 A17 17 0 0 0 148 66 L78 66 A17 17 0 0 0 44 66 L8 66 Z" fill="${color}" stroke="rgba(20,12,8,0.35)" stroke-width="2"/>
    <path d="M84 38 L102 27 L124 27 L124 40 Z M130 27 L150 39 L130 40 Z" fill="#20242c" opacity="0.85"/>
    <circle cx="61" cy="66" r="12" fill="#17181c"/><circle cx="61" cy="66" r="5" fill="#9aa3ad"/>
    <circle cx="165" cy="66" r="12" fill="#17181c"/><circle cx="165" cy="66" r="5" fill="#9aa3ad"/>
  </svg>`;
}

export class Screens {
  private readonly host: HTMLElement;
  private current: HTMLElement | null = null;
  private selectedCar = 0;
  private shopManufacturer = 'All';
  private shopSelectedId: CarId | null = null;
  private shopKeyHandler: ((e: KeyboardEvent) => void) | null = null;

  /** Called by the game when the profile changes so the garage opens on their car. */
  setSelectedCar(index: number): void {
    this.selectedCar = index;
  }

  /** Shop detail-panel selection, reset by the game on entry to the shop. */
  setShopSelected(id: CarId): void {
    this.shopSelectedId = id;
  }

  constructor(host: HTMLElement) {
    this.host = host;
  }

  get isOpen(): boolean {
    return this.current !== null;
  }

  hide(): void {
    if (this.shopKeyHandler) {
      window.removeEventListener('keydown', this.shopKeyHandler);
      this.shopKeyHandler = null;
    }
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

  /**
   * The garage. Cars in the profile's garage can be picked; the rest show their
   * price and lead to the shop, so "what next" is never a dead end.
   */
  showGarage(track: TrackDef, _trackLength: number, opts: GarageOptions): void {
    const { driver } = opts;
    const owned = ownedCarIds(driver);

    const cards = CARS.map((car) => {
      const idx = CARS.indexOf(car);
      const isOwned = owned.includes(car.id);
      const picked = isOwned && idx === opts.selectedCar;
      return `
        <button class="car-card${picked ? ' is-picked' : ''}${isOwned ? '' : ' is-locked'}"
                data-car="${idx}" ${isOwned ? '' : 'data-goto-shop'}>
          <div class="car-card__swatch" style="background:${car.bodyColor}"></div>
          <h3 class="car-card__name">${car.name} <span class="rarity rarity--${car.rarity.toLowerCase()}">${car.rarity}</span></h3>
          <p class="car-card__tag">${car.tagline}</p>
          <div class="stats">
            ${statBar('Speed', car.topSpeed - 52, 16)}
            ${statBar('Accel', car.accel - 6, 6)}
            ${statBar('Grip', car.grip - 0.7, 0.5)}
            ${statBar('Economy', 1.0 - car.fuelBurn + 0.35, 0.7)}
          </div>
          ${
            isOwned
              ? car.id === owned[0] && owned.length === 1
                ? '<span class="badge">Starter car</span>'
                : '<span class="badge badge--owned">Owned</span>'
              : `<div class="lock"><span class="lock__icon" aria-hidden="true"></span>
                   ${credits(carPrice(car.id))} in the shop</div>`
          }
        </button>`;
    }).join('');

    const pickedCar = CARS[opts.selectedCar]!;
    const tuning = tuningFor(driver, pickedCar.id);
    const paintChoices = ['#d3402f', '#2456a8', '#2e9e5b', '#e3b505', '#7b4bb5', '#8a5a2b', '#1c1c1e', '#e8e8e6', '#e86aa8'];
    const tunePanel = `
        <div class="tune-panel">
          <h3>Tune &amp; design — ${escapeHtml(pickedCar.name)}</h3>
          ${(['engine', 'tires', 'weight'] as UpgradeKind[])
            .map((kind) => {
              const lvl = tuning[kind];
              const maxed = lvl >= UPGRADE_MAX;
              const cost = upgradeCost(kind, lvl);
              return `<div class="tune-row">
                <span class="tune-row__label">${kind}</span>
                <span class="tune-pips" aria-label="level ${lvl} of ${UPGRADE_MAX}">${'●'.repeat(lvl)}${'○'.repeat(UPGRADE_MAX - lvl)}</span>
                <button class="btn btn--small" data-upgrade="${kind}" ${maxed || driver.money < cost ? 'disabled' : ''}>${maxed ? 'MAX' : credits(cost)}</button>
              </div>`;
            })
            .join('')}
          ${
            pickedCar.id === 'trueno' || pickedCar.id === 'civic'
              ? '<p class="tune-note">This Blender-built car wears fixed factory paint.</p>'
              : `<div class="paint-row">
                  ${paintChoices.map((c) => `<button class="paint-swatch${tuning.paint === c ? ' is-picked' : ''}" data-paint="${c}" style="background:${c}" aria-label="Paint ${c}"></button>`).join('')}
                  <button class="btn btn--small btn--ghost" data-paint="">Factory</button>
                  <input type="color" data-paint-custom value="${tuning.paint || '#d3402f'}" aria-label="Custom paint colour">
                </div>`
          }
          <p class="form-error" role="alert" data-tune-error></p>
        </div>`;

    const el = this.mount(`
      <div class="screen__inner">
        <div class="brand">
          <h1>Garage</h1>
          <p>${escapeHtml(driver.name)} · <b>${credits(driver.money)}</b> · ${driver.races} ${
            driver.races === 1 ? 'race' : 'races'
          } finished. ${owned.length} of ${CARS.length} cars owned.</p>
        </div>
        <div class="track-pick" role="group" aria-label="Track">
          ${opts.tracks
            .map(
              (t) => `
            <button class="track-chip${t.id === opts.selectedTrackId ? ' is-picked' : ''}" data-track="${t.id}">
              <b>${escapeHtml(t.name)}</b>
              <span>${t.length} m · ${'●'.repeat(t.difficulty)}${'○'.repeat(3 - t.difficulty)} · ${track.laps} laps</span>
            </button>`,
            )
            .join('')}
        </div>
        <div class="track-pick" role="group" aria-label="Mode">
          <button class="track-chip${opts.selectedMode === 'race' ? ' is-picked' : ''}" data-mode="race">
            <b>Race</b><span>3 laps · against 4 rivals</span>
          </button>
          <button class="track-chip${opts.selectedMode === 'free' ? ' is-picked' : ''}" data-mode="free">
            <b>Free Roam</b><span>drive anywhere · wrong-way warnings</span>
          </button>
        </div>
        <div class="card-grid">${cards}</div>
        ${tunePanel}
        <div class="actions">
          <button class="btn" data-start>Start race</button>
          <button class="btn btn--ghost" data-shop>Shop</button>
          <button class="btn btn--ghost" data-back>Main menu</button>
        </div>
      </div>
    `);

    el.querySelectorAll<HTMLButtonElement>('[data-car]').forEach((card) => {
      card.addEventListener('click', () => {
        const idx = Number(card.dataset.car);
        if (!owned.includes(CARS[idx]!.id)) {
          opts.onShop();
          return;
        }
        this.selectedCar = idx;
        el.querySelectorAll('[data-car]').forEach((c) => c.classList.remove('is-picked'));
        card.classList.add('is-picked');
        if (idx !== opts.selectedCar) opts.onPick?.(idx);
      });
    });

    const tuneError = el.querySelector('[data-tune-error]') as HTMLElement | null;
    const tuneFailed = (problem: string | null) => {
      if (problem && tuneError) tuneError.textContent = problem;
    };
    el.querySelectorAll<HTMLButtonElement>('[data-upgrade]').forEach((button) => {
      button.addEventListener('click', () => {
        button.disabled = true;
        void opts.onUpgrade(pickedCar.id, button.dataset.upgrade as UpgradeKind).then(tuneFailed);
      });
    });
    el.querySelectorAll<HTMLButtonElement>('[data-paint]').forEach((button) => {
      button.addEventListener('click', () => {
        void opts.onPaint(pickedCar.id, button.dataset.paint ?? '').then(tuneFailed);
      });
    });
    el.querySelector<HTMLInputElement>('[data-paint-custom]')?.addEventListener('change', (e) => {
      void opts.onPaint(pickedCar.id, (e.target as HTMLInputElement).value).then(tuneFailed);
    });

    el.querySelectorAll<HTMLButtonElement>('[data-track]').forEach((chip) => {
      chip.addEventListener('click', () => opts.onTrack(chip.dataset.track!));
    });
    el.querySelectorAll<HTMLButtonElement>('[data-mode]').forEach((chip) => {
      chip.addEventListener('click', () => opts.onMode(chip.dataset.mode as 'race' | 'free'));
    });
    el.querySelector('[data-start]')!.addEventListener('click', () => {
      opts.onStart(this.selectedCar);
    });
    el.querySelector('[data-shop]')!.addEventListener('click', opts.onShop);
    el.querySelector('[data-back]')!.addEventListener('click', opts.onBack);
  }

  /**
   * The shop. The balance is the first thing on the screen, every price is
   * visible, and a car that cannot be afforded says how much is missing instead
   * of quietly disabling a button.
   */
  showShop(opts: ShopOptions): void {
    const { driver } = opts;

    const brands = ['All', ...new Set(CARS.map((c) => c.brand))];
    if (!brands.includes(this.shopManufacturer)) this.shopManufacturer = 'All';
    const filtered = CARS.filter(
      (c) => this.shopManufacturer === 'All' || c.brand === this.shopManufacturer,
    );
    const selId =
      this.shopSelectedId && filtered.some((c) => c.id === this.shopSelectedId)
        ? this.shopSelectedId
        : filtered.some((c) => c.id === driver.carId)
          ? driver.carId
          : (filtered[0]?.id ?? driver.carId);
    const sel = CARS.find((c) => c.id === selId) ?? CARS[0]!;

    const cards = filtered
      .map((car) => {
        const isOwned = driver.ownedCars.includes(car.id);
        const { cls, pi } = carClass(car);
        return `
        <button class="shop-card2${car.id === selId ? ' is-selected' : ''}${isOwned ? ' is-owned' : ''}" data-select="${car.id}">
          <span class="shop-card2__name">${escapeHtml(shortName(car))}</span>
          <span class="shop-card2__brand">${escapeHtml(car.brand)}</span>
          <span class="shop-card2__art">${carSilhouette(car.bodyColor)}</span>
          <span class="shop-card2__meta">
            <span class="drive-mini">${car.drive === 'a' ? 'AWD' : car.drive === 'f' ? 'FWD' : 'RWD'}</span>
            <span class="cls-badge cls--${cls.toLowerCase()}">${cls} ${pi}</span>
          </span>
          <span class="shop-card2__rarity raritybar--${car.rarity.toLowerCase()}">
            <span>${car.rarity}</span>${isOwned ? '<b>Owned</b>' : ''}
          </span>
        </button>`;
      })
      .join('');

    const selPrice = carPrice(sel.id);
    const selOwned = driver.ownedCars.includes(sel.id);
    const selShort = Math.max(0, selPrice - driver.money);
    const selClass = carClass(sel);

    const driverCar = CARS.find((c) => c.id === driver.carId) ?? CARS[0]!;
    const driverClass = carClass(driverCar);
    const el = this.mount(`
      <div class="shop-shell">
        <div class="shop-topbar">
          <span class="avatar avatar--small" aria-hidden="true">${escapeHtml(driver.name.slice(0, 1).toUpperCase())}</span>
          <span class="shop-topbar__name">${escapeHtml(driver.name)}</span>
          <span class="shop-topbar__car"><span class="cls-badge cls--${driverClass.cls.toLowerCase()}">${driverClass.cls} ${driverClass.pi}</span> ${escapeHtml(driverCar.name)}</span>
          <span class="shop-topbar__credits"><span class="shop-cr">CR</span> ${formatCredits(driver.money)}</span>
        </div>

        <div class="shop-title-row">
          <span class="shop-title">Buy car</span>
          <span class="shop-title-hint">A finish pays from ${formatCredits(
            RACE_BASE_REWARD + PLACE_BONUS[PLACE_BONUS.length - 1]!,
          )} cr · a win pays ${formatCredits(RACE_BASE_REWARD + PLACE_BONUS[0]!)} cr</span>
        </div>

        <div class="shop-mfrs" role="group" aria-label="Manufacturer">
          <button class="shop-mfr-arrow" data-mfr-prev aria-label="Previous manufacturer">&#9664;</button>
          ${brands
            .map(
              (b) => `<button class="shop-mfr${b === this.shopManufacturer ? ' is-picked' : ''}" data-mfr="${escapeHtml(b)}">${escapeHtml(b)}</button>`,
            )
            .join('')}
          <button class="shop-mfr-arrow" data-mfr-next aria-label="Next manufacturer">&#9654;</button>
        </div>

        <div class="shop-main">
          <aside class="shop-detail">
            <div class="shop-detail__brand">
              <span class="shop-detail__logo">${escapeHtml(sel.brand.slice(0, 2).toUpperCase())}</span>
              <span class="shop-detail__brandname">${escapeHtml(sel.brand)}</span>
            </div>
            <div class="shop-detail__name">${escapeHtml(shortName(sel))}</div>
            <div class="shop-detail__rarity raritybar--${sel.rarity.toLowerCase()}">${sel.rarity}</div>
            <div class="shop-detail__stats">
              ${stat10(sel)
                .map(([label, v]) => `<div class="shop-stat"><span>${label}</span><b>${v}</b></div>`)
                .join('')}
            </div>
            <div class="shop-detail__badges">
              <span class="cls-badge cls--${selClass.cls.toLowerCase()}">${selClass.cls} ${selClass.pi}</span>
              <span class="drive-badge">${sel.drive === 'a' ? 'AWD' : sel.drive === 'f' ? 'FWD' : 'RWD'}</span>
            </div>
            <div class="shop-detail__price">${selPrice === 0 ? 'Included' : `${formatCredits(selPrice)} CR`}</div>
            ${
              selOwned
                ? '<div class="owned-tag">In your garage</div>'
                : `<button class="btn shop-buy" data-buy="${sel.id}" ${selShort > 0 ? 'disabled' : ''}>${selShort > 0 ? `Need ${credits(selShort)} more` : 'Buy car'}</button><p class="races-hint">≈ ${racesToAfford(selPrice)} races at average pay</p>`
            }
          </aside>
          <div class="shop-grid">${cards}</div>
        </div>

        <p class="form-error" role="alert" data-error></p>

        <div class="shop-footbar">
          <span><kbd>Enter</kbd> Buy</span>
          <span><kbd>Esc</kbd> Garage</span>
          <span><kbd>&#9664;&#9654;</kbd> Manufacturer</span>
          <span class="shop-footbar__spacer"></span>
          <button class="btn btn--small" data-garage>Garage</button>
          <button class="btn btn--small btn--ghost" data-back>Main menu</button>
        </div>
      </div>
    `);

    const error = el.querySelector('[data-error]') as HTMLElement;
    const redraw = () => this.showShop(opts);
    const cycleManufacturer = (dir: number) => {
      const i = brands.indexOf(this.shopManufacturer);
      this.shopManufacturer = brands[(i + dir + brands.length) % brands.length]!;
      this.shopSelectedId = null;
      redraw();
    };

    el.querySelectorAll<HTMLButtonElement>('[data-select]').forEach((card) => {
      card.addEventListener('click', () => {
        this.shopSelectedId = card.dataset.select as CarId;
        redraw();
      });
    });
    el.querySelectorAll<HTMLButtonElement>('[data-mfr]').forEach((tab) => {
      tab.addEventListener('click', () => {
        this.shopManufacturer = tab.dataset.mfr!;
        this.shopSelectedId = null;
        redraw();
      });
    });
    el.querySelector('[data-mfr-prev]')?.addEventListener('click', () => cycleManufacturer(-1));
    el.querySelector('[data-mfr-next]')?.addEventListener('click', () => cycleManufacturer(1));

    const buyButton = el.querySelector<HTMLButtonElement>('[data-buy]');
    const doBuy = () => {
      if (!buyButton || buyButton.disabled) return;
      error.textContent = '';
      buyButton.disabled = true;
      buyButton.textContent = 'Buying...';
      void opts.onBuy(sel.id).then((problem) => {
        if (problem) {
          error.textContent = problem;
          buyButton.disabled = false;
          buyButton.textContent = 'Buy car';
        }
        // On success the game takes the driver straight to the garage.
      });
    };
    buyButton?.addEventListener('click', doBuy);

    this.shopKeyHandler = (e: KeyboardEvent) => {
      if (e.target instanceof HTMLInputElement) return;
      if (e.code === 'Enter') doBuy();
      else if (e.code === 'Escape') opts.onGarage();
      else if (e.code === 'ArrowLeft') cycleManufacturer(-1);
      else if (e.code === 'ArrowRight') cycleManufacturer(1);
    };
    window.addEventListener('keydown', this.shopKeyHandler);

    el.querySelector('[data-garage]')!.addEventListener('click', opts.onGarage);
    el.querySelector('[data-back]')!.addEventListener('click', opts.onBack);
  }

  showPause(onResume: () => void, onRestart: () => void, onMenu: () => void): void {
    const el = this.mount(`
      <div class="screen__inner" style="max-width:420px">
        <div class="results">
          <h2>Paused</h2>
          <div class="actions" style="justify-content:flex-start">
            <button class="btn" data-resume>Resume</button>
            <button class="btn btn--ghost" data-restart>Restart</button>
            <button class="btn btn--ghost" data-menu>Main menu</button>
          </div>
        </div>
      </div>
    `);
    el.querySelector('[data-resume]')!.addEventListener('click', onResume);
    el.querySelector('[data-restart]')!.addEventListener('click', onRestart);
    el.querySelector('[data-menu]')!.addEventListener('click', onMenu);
  }

  showResults(rows: ResultsRow[], opts: ResultsOptions): void {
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
          <div class="payout">
            <span>Race pay</span><b class="payout__plus">+${credits(opts.payout)}</b>
            <span>New balance</span><b>${credits(opts.balance)}</b>
          </div>
          <div class="actions" style="justify-content:flex-start;margin-top:14px">
            <button class="btn" data-restart>Race again</button>
            <button class="btn btn--ghost" data-menu>Garage</button>
          </div>
        </div>
      </div>
    `);
    el.querySelector('[data-restart]')!.addEventListener('click', opts.onRestart);
    el.querySelector('[data-menu]')!.addEventListener('click', opts.onMenu);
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

function escapeHtml(text: string): string {
  return text.replace(/[&<>"']/g, (ch) => {
    switch (ch) {
      case '&':
        return '&amp;';
      case '<':
        return '&lt;';
      case '>':
        return '&gt;';
      case '"':
        return '&quot;';
      default:
        return '&#39;';
    }
  });
}
