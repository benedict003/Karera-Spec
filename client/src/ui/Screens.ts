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
  tunedMultipliers,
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
  onPick?: (carIndex: number) => void;
  /** Handed the podium canvas so the game can draw the focused car on it. */
  onGarageCanvas?: (canvas: HTMLCanvasElement) => void;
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

type GarageTab = 'engine' | 'tires' | 'weight' | 'paint';

/** Category icons for the upgrade-shop tiles: stroke SVGs in currentColor. */
function upgIcon(kind: GarageTab): string {
  const common = `viewBox="0 0 48 48" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"`;
  if (kind === 'engine') {
    return `<svg ${common}><path d="M26 6v10M18 16h16v8l5 7v7H25l-4-6H9a3 3 0 0 1-3-3v-7a3 3 0 0 1 3-3h9z"/><circle cx="15" cy="38" r="4"/><path d="M25 32v6"/></svg>`;
  }
  if (kind === 'tires') {
    return `<svg ${common}><circle cx="24" cy="24" r="17"/><circle cx="24" cy="24" r="6"/><path d="M24 7v11M24 30v11M7 24h11M30 24h11M12 12l8 8M28 28l8 8M36 12l-8 8M20 28l-8 8"/></svg>`;
  }
  if (kind === 'weight') {
    return `<svg ${common}><path d="M24 5a9 9 0 0 1 9 9v29H15V14a9 9 0 0 1 9-9z"/><path d="M15 24h18M24 14v10M18 38l3-8M30 38l-3-8"/></svg>`;
  }
  return `<svg ${common}><rect x="17" y="10" width="14" height="28" rx="3"/><path d="M21 10V6h6v4M21 20h6"/><path d="M35 14h5M37 21h4M34 28h5" stroke-dasharray="0.1 4"/></svg>`;
}

const UPGRADE_COPY: Record<Exclude<GarageTab, 'paint'>, { title: string; blurb: string }> = {
  engine: {
    title: 'Engine & Power',
    blurb:
      'Forged internals and a freer-breathing exhaust. More pace everywhere — but power you cannot put down is just noise, so balance it against grip and weight.',
  },
  tires: {
    title: 'Tires & Braking',
    blurb:
      'A stickier compound and a wider contact patch. Cornering speed and braking both rise; straight-line punch stays the same.',
  },
  weight: {
    title: 'Weight Reduction',
    blurb:
      'Carbon panels and a stripped interior. Less mass means quicker everywhere and a sharper change of direction — a lightweight car that is short on power or grip still will not win races.',
  },
};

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
  private garagePane: 'cars' | 'upgrade' | 'customize' = 'cars';
  private garageTab: GarageTab = 'engine';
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
  showGarage(_track: TrackDef, _trackLength: number, opts: GarageOptions): void {
    const { driver } = opts;
    const owned = ownedCarIds(driver);
    // The paint category graduated to its own Customize pane.
    if (this.garageTab === 'paint') this.garageTab = 'engine';

    // All Cars: only what the driver owns. Picking one makes it the current
    // car (persisted by the game), so it is the car on the main menu too.
    const carRows = CARS.filter((car) => owned.includes(car.id))
      .map((car) => {
        const idx = CARS.indexOf(car);
        const isCurrent = car.id === driver.carId;
        const isPicked = idx === opts.selectedCar;
        const { cls, pi } = carClass(car);
        const tint = tuningFor(driver, car.id).paint || car.bodyColor;
        return `
        <button class="garage-car${isPicked ? ' is-picked' : ''}" data-car="${idx}">
          <span class="garage-car__swatch" style="background:${tint}"></span>
          <span class="garage-car__main">
            <span class="garage-car__name">${escapeHtml(shortName(car))} <span class="rarity rarity--${car.rarity.toLowerCase()}">${car.rarity}</span></span>
            <span class="garage-car__meta">${escapeHtml(car.brand)} · ${car.drive === 'a' ? 'AWD' : car.drive === 'f' ? 'FWD' : 'RWD'} · ${escapeHtml(car.tagline)}</span>
          </span>
          ${isCurrent ? '<span class="garage-car__current">Current</span>' : ''}
          <span class="cls-badge cls--${cls.toLowerCase()}">${cls} ${pi}</span>
        </button>`;
      })
      .join('');

    const pickedCar = CARS[opts.selectedCar]!;
    const tuning = tuningFor(driver, pickedCar.id);
    const paintChoices = ['#d3402f', '#2456a8', '#2e9e5b', '#e3b505', '#7b4bb5', '#8a5a2b', '#1c1c1e', '#e8e8e6', '#e86aa8'];
    const fixedPaint = pickedCar.id === 'trueno' || pickedCar.id === 'civic';
    const paintTint = fixedPaint ? pickedCar.bodyColor : tuning.paint || pickedCar.bodyColor;
    const curMult = tunedMultipliers(tuning);
    const pct = (m: number) => `+${Math.round((m - 1) * 100)}%`;
    const upgTile = (kind: GarageTab, label: string, badge: string) => `
          <button class="upg-tile${this.garageTab === kind ? ' is-picked' : ''}" data-upg-tab="${kind}" role="tab" aria-selected="${this.garageTab === kind}">
            ${upgIcon(kind)}
            <span class="upg-tile__label">${label}</span>
            <span class="upg-tile__lvl">${badge}</span>
          </button>`;
    const upgBlock = (kind: Exclude<GarageTab, 'paint'>) => {
      const lvl = tuning[kind];
      const maxed = lvl >= UPGRADE_MAX;
      const cost = upgradeCost(kind, lvl);
      const short = Math.max(0, cost - driver.money);
      const nextMult = tunedMultipliers({ ...tuning, [kind]: Math.min(UPGRADE_MAX, lvl + 1) });
      const gain = (key: 'topSpeed' | 'accel' | 'grip' | 'mass', label: string) =>
        `<div class="shop-stat"><span>${label}</span><b>${key === 'mass' ? `${Math.round((1 - curMult.mass) * 100)}% lighter` : pct(curMult[key])}${maxed ? '' : ` → ${key === 'mass' ? `${Math.round((1 - nextMult.mass) * 100)}%` : pct(nextMult[key])}`}</b></div>`;
      const rows =
        kind === 'engine'
          ? gain('topSpeed', 'Top speed') + gain('accel', 'Acceleration')
          : kind === 'tires'
            ? gain('grip', 'Grip (cornering & braking)')
            : gain('mass', 'Mass') + gain('accel', 'Acceleration');
      return `
        <div class="upg-block${this.garageTab === kind ? ' is-open' : ''}" data-upg-block="${kind}">
          <div class="upg-banner">${UPGRADE_COPY[kind].title}</div>
          <span class="upg-art">${carSilhouette(paintTint)}</span>
          <p class="upg-blurb">${UPGRADE_COPY[kind].blurb}</p>
          <div class="upg-effects">${rows}</div>
          <div class="upg-level">
            <span class="tune-pips" aria-label="level ${lvl} of ${UPGRADE_MAX}">${'●'.repeat(lvl)}${'○'.repeat(UPGRADE_MAX - lvl)}</span>
            <span>Level ${lvl}/${UPGRADE_MAX}</span>
          </div>
          <div class="shop-detail__price">${maxed ? 'MAX LEVEL' : `${formatCredits(cost)} CR`}</div>
          <button class="btn shop-buy upg-buy" data-upgrade="${kind}" ${maxed || short > 0 ? 'disabled' : ''}>${
            maxed ? 'Fully upgraded' : short > 0 ? `Need ${credits(short)} more` : `Upgrade to level ${lvl + 1}`
          }</button>
        </div>`;
    };
    const tunePanel = `
        <section class="upg-panel" aria-label="Upgrade shop for ${escapeHtml(pickedCar.name)}">
          <div class="shop-title-row">
            <span class="shop-title">Upgrade Shop</span>
            <span class="shop-title-hint">${escapeHtml(pickedCar.name)} — balance power, grip and weight; a car short on any one will not win races.</span>
          </div>
          <div class="upg-main">
            <div class="upg-tiles" role="tablist" aria-label="Upgrade categories">
              ${upgTile('engine', 'Engine', `Lv ${tuning.engine}`)}
              ${upgTile('tires', 'Tires', `Lv ${tuning.tires}`)}
              ${upgTile('weight', 'Weight', `Lv ${tuning.weight}`)}
            </div>
            <div class="upg-detail">
              ${upgBlock('engine')}
              ${upgBlock('tires')}
              ${upgBlock('weight')}
            </div>
          </div>
        </section>`;
    const customizePanel = `
        <div class="upg-detail">
          <div class="upg-block is-open">
            <div class="upg-banner">Paint &amp; Design</div>
            <p class="upg-blurb">Respray the car your colour — it applies everywhere, from the garage podium to the grid. Factory-finish Blender cars keep their launch livery.</p>
            ${
              fixedPaint
                ? '<p class="tune-note">This Blender-built car wears fixed factory paint.</p>'
                : `<div class="paint-row">
                    ${paintChoices.map((c) => `<button class="paint-swatch${tuning.paint === c ? ' is-picked' : ''}" data-paint="${c}" style="background:${c}" aria-label="Paint ${c}"></button>`).join('')}
                    <button class="btn btn--small btn--ghost" data-paint="">Factory</button>
                    <input type="color" data-paint-custom value="${tuning.paint || '#d3402f'}" aria-label="Custom paint colour">
                  </div>
                  <p class="upg-current">Current: ${tuning.paint ? escapeHtml(tuning.paint.toUpperCase()) : `${escapeHtml(pickedCar.name)} factory colour`}</p>`
            }
          </div>
        </div>`;

    const pickedClass = carClass(pickedCar);
    // Podium stats reflect the tuning actually fitted to this car.
    const displayCar = {
      ...pickedCar,
      topSpeed: pickedCar.topSpeed * curMult.topSpeed,
      accel: pickedCar.accel * curMult.accel,
      grip: pickedCar.grip * curMult.grip,
    };
    const displayClass = carClass(displayCar);
    const isCurrentCar = pickedCar.id === driver.carId;
    const paneOpen = (pane: 'cars' | 'upgrade' | 'customize') =>
      this.garagePane === pane ? ' is-open' : '';
    const tabPicked = (pane: 'cars' | 'upgrade' | 'customize') =>
      this.garagePane === pane ? ' is-picked' : '';
    const el = this.mount(`
      <div class="shop-shell">
        <div class="shop-topbar">
          <span class="avatar avatar--small" aria-hidden="true">${escapeHtml(driver.name.slice(0, 1).toUpperCase())}</span>
          <span class="shop-topbar__name">${escapeHtml(driver.name)}</span>
          <span class="shop-topbar__car"><span class="cls-badge cls--${pickedClass.cls.toLowerCase()}">${pickedClass.cls} ${pickedClass.pi}</span> ${escapeHtml(pickedCar.name)}</span>
          <span class="shop-topbar__credits"><span class="shop-cr">CR</span> ${formatCredits(driver.money)}</span>
        </div>

        <div class="shop-title-row">
          <span class="shop-title">Garage</span>
          <span class="shop-title-hint">${driver.races} ${driver.races === 1 ? 'race' : 'races'} finished · ${owned.length} of ${CARS.length} cars owned · pick a car, tune it below</span>
        </div>
        <div class="garage-main">
          <div class="garage-left">
            <nav class="garage-tabs" role="tablist" aria-label="Garage sections">
              <button class="garage-tab${tabPicked('cars')}" data-garage-tab="cars" role="tab" aria-selected="${this.garagePane === 'cars'}">All Cars</button>
              <button class="garage-tab${tabPicked('upgrade')}" data-garage-tab="upgrade" role="tab" aria-selected="${this.garagePane === 'upgrade'}">Upgrade</button>
              <button class="garage-tab${tabPicked('customize')}" data-garage-tab="customize" role="tab" aria-selected="${this.garagePane === 'customize'}">Customize</button>
            </nav>

            <section class="garage-pane${paneOpen('cars')}" data-garage-pane="cars" aria-label="All cars">
              <div class="garage-carlist">${carRows}</div>
              ${
                owned.length < CARS.length
                  ? `<button class="btn btn--ghost" data-shop-link>Shop · ${CARS.length - owned.length} more to collect</button>`
                  : '<p class="tune-note">Full collection — every car in the game is yours.</p>'
              }
            </section>

            <section class="garage-pane${paneOpen('upgrade')}" data-garage-pane="upgrade" aria-label="Upgrades">
              ${tunePanel}
            </section>

            <section class="garage-pane${paneOpen('customize')}" data-garage-pane="customize" aria-label="Customize">
              ${customizePanel}
            </section>

            <p class="form-error" role="alert" data-tune-error></p>
          </div>

          <aside class="garage-podium" aria-label="Current car">
            <canvas class="garage-canvas" data-garage-canvas role="img" aria-label="${escapeHtml(pickedCar.name)}"></canvas>
            <div class="garage-podium__base" aria-hidden="true"></div>
            <div class="garage-podium__name">${escapeHtml(pickedCar.name)}</div>
            <div class="garage-podium__badges">
              <span class="cls-badge cls--${displayClass.cls.toLowerCase()}">${displayClass.cls} ${displayClass.pi}</span>
              <span class="drive-badge">${pickedCar.drive === 'a' ? 'AWD' : pickedCar.drive === 'f' ? 'FWD' : 'RWD'}</span>
              <span class="raritybar--${pickedCar.rarity.toLowerCase()} garage-podium__rarity">${pickedCar.rarity}</span>
            </div>
            <div class="shop-detail__stats">
              ${stat10(displayCar)
                .map(([label, v]) => `<div class="shop-stat"><span>${label}</span><b>${v}</b></div>`)
                .join('')}
            </div>
            ${
              isCurrentCar
                ? '<div class="garage-podium__current">Current car · shows on the main menu</div>'
                : '<button class="btn shop-buy" data-set-current>Make current car</button>'
            }
          </aside>
        </div>
        <div class="actions">
          <button class="btn" data-start>Start race</button>
          <button class="btn btn--ghost" data-shop>Shop</button>
          <button class="btn btn--ghost" data-back>Main menu</button>
        </div>
      </div>
    `);

    // All Cars rows: picking one makes it the current car (the game
    // persists that, redraws, and the podium + main menu follow).
    el.querySelectorAll<HTMLButtonElement>('[data-car]').forEach((row) => {
      row.addEventListener('click', () => {
        const idx = Number(row.dataset.car);
        this.selectedCar = idx;
        opts.onPick?.(idx);
      });
    });
    el.querySelector<HTMLButtonElement>('[data-set-current]')?.addEventListener('click', () => {
      this.selectedCar = opts.selectedCar;
      opts.onPick?.(opts.selectedCar);
    });
    // Garage section tabs: All Cars / Upgrade / Customize.
    el.querySelectorAll<HTMLButtonElement>('[data-garage-tab]').forEach((tab) => {
      tab.addEventListener('click', () => {
        this.garagePane = tab.dataset.garageTab as 'cars' | 'upgrade' | 'customize';
        el.querySelectorAll<HTMLButtonElement>('[data-garage-tab]').forEach((t) => {
          const on = t.dataset.garageTab === this.garagePane;
          t.classList.toggle('is-picked', on);
          t.setAttribute('aria-selected', String(on));
        });
        el.querySelectorAll<HTMLElement>('[data-garage-pane]').forEach((p) => {
          p.classList.toggle('is-open', p.dataset.garagePane === this.garagePane);
        });
      });
    });

    const tuneError = el.querySelector('[data-tune-error]') as HTMLElement | null;
    const tuneFailed = (problem: string | null) => {
      if (problem && tuneError) tuneError.textContent = problem;
    };
    // Upgrade-shop category tiles: pick a category, its detail block opens.
    el.querySelectorAll<HTMLButtonElement>('[data-upg-tab]').forEach((tile) => {
      tile.addEventListener('click', () => {
        this.garageTab = tile.dataset.upgTab as GarageTab;
        el.querySelectorAll<HTMLButtonElement>('[data-upg-tab]').forEach((t) => {
          const on = t.dataset.upgTab === this.garageTab;
          t.classList.toggle('is-picked', on);
          t.setAttribute('aria-selected', String(on));
        });
        el.querySelectorAll<HTMLElement>('[data-upg-block]').forEach((b) => {
          b.classList.toggle('is-open', b.dataset.upgBlock === this.garageTab);
        });
      });
    });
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

    el.querySelector<HTMLButtonElement>('[data-shop-link]')?.addEventListener('click', opts.onShop);
    // Hand the podium canvas to the game so it can draw the focused car.
    const podiumCanvas = el.querySelector<HTMLCanvasElement>('[data-garage-canvas]');
    if (podiumCanvas) opts.onGarageCanvas?.(podiumCanvas);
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
