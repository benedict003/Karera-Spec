/**
 * The front of the game: the hub, the driver picker and how to play.
 *
 * The hub is the one screen a player sees between races, so it carries the
 * things they need at a glance, all of it from the saved profile: who is
 * driving, how many credits they have, and the car that is currently in use.
 *
 *   top left     driver name, credits, cars owned
 *   top right    settings
 *   middle       the current car
 *   bottom       Garage, Shop, Play (Play on the far right)
 *
 * Kept apart from `Screens` (garage, shop, pause, results) because these three
 * share one job: deciding who is playing and whether they can start.
 */

import {
  CARS,
  NAME_MAX,
  STARTING_MONEY,
  STARTER_CAR,
  formatCredits,
  formatLap,
  normaliseName,
  trackSummaries,
  validateName,
  type PlayerProfile,
} from '@clay/shared';
import type { StoreMode } from '../net/Profiles.js';

export interface TitleState {
  profile: PlayerProfile | null;
  mode: StoreMode;
  quality: string;
  muted: boolean;
  /** Race setup lives on the hub now (the garage is for cars, not tracks). */
  selectedTrackId: string;
  selectedMode: 'race' | 'free';
}

export interface TitleHandlers {
  /** Starts a race in the car the profile says is in use. */
  onPlay: () => void;
  onGarage: () => void;
  onShop: () => void;
  onProfiles: () => void;
  onHowTo: () => void;
  onQuality: (tier: string) => void;
  onMute: (muted: boolean) => void;
  onLogout: () => void;
  onSetPassword: (password: string) => Promise<string | null>;
  onTrack: (trackId: string) => void;
  onMode: (mode: 'race' | 'free') => void;
  /** Handed the empty stage so the game can draw the current car on it. */
  onCarCanvas: (canvas: HTMLCanvasElement) => void;
}

export interface PickerHandlers {
  onBack: () => void;
  onSelect: (id: string) => void;
  onLogin: (id: string, password: string) => Promise<string | null>;
  onCreate: (name: string, password?: string) => Promise<string | null>;
}

const GEAR = `<svg viewBox="0 0 24 24" aria-hidden="true" focusable="false">
  <path fill="currentColor" d="M12 8.7a3.3 3.3 0 1 0 0 6.6 3.3 3.3 0 0 0 0-6.6Zm9 3.3c0 .55-.06 1.08-.15 1.6l1.7 1.32-1.9 3.3-2-.78a7.9 7.9 0 0 1-2.76 1.6l-.3 2.13h-3.8l-.3-2.13a7.9 7.9 0 0 1-2.76-1.6l-2 .78-1.9-3.3 1.7-1.32a8.8 8.8 0 0 1 0-3.2L3.83 10.1l1.9-3.3 2 .78A7.9 7.9 0 0 1 10.5 5.1l.3-2.13h3.8l.3 2.13a7.9 7.9 0 0 1 2.76 1.6l2-.78 1.9 3.3-1.7 1.32c.09.52.15 1.05.15 1.6Z"/>
</svg>`;

function statBar(label: string, value: number, max: number): string {
  const pct = Math.max(6, Math.min(100, (value / max) * 100));
  return `<div class="stat"><span>${label}</span><div class="stat__bar"><i style="width:${pct.toFixed(0)}%"></i></div></div>`;
}

export class MainMenu {
  private readonly host: HTMLElement;
  private current: HTMLElement | null = null;
  private pendingLoginId: string | null = null;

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

  private mount(html: string, className = 'screen'): HTMLElement {
    this.hide();
    const el = document.createElement('div');
    el.className = className;
    el.innerHTML = html;
    this.host.appendChild(el);
    this.current = el;
    return el;
  }

  showTitle(state: TitleState, h: TitleHandlers): void {
    const { profile } = state;
    // Everything on this screen comes from the profile: the name, the wallet and
    // the car in use. A driver with no profile sees the starter car, disabled.
    const car = CARS.find((c) => c.id === (profile?.carId ?? STARTER_CAR)) ?? CARS[0]!;
    const owned = profile?.ownedCars.length ?? 0;
    const initial = profile ? profile.name.slice(0, 1).toUpperCase() : '?';
    const modeLabel =
      state.mode === 'server'
        ? 'Profiles saved on the server'
        : state.mode === 'local'
          ? 'Profiles saved in this browser'
          : 'Looking for the profile server';

    const el = this.mount(
      `
      <div class="hub">
        <header class="hub__top">
          <button class="profile-chip" data-profiles>
            <span class="avatar avatar--small" aria-hidden="true">${initial}</span>
            <span class="profile-chip__text">
              <span class="profile-chip__name">${
                profile ? escapeHtml(profile.name) : 'No driver yet'
              }</span>
              <span class="profile-chip__meta">${
                profile
                  ? `${formatCredits(profile.money)} cr · ${owned} of ${CARS.length} cars`
                  : 'Create a driver to start'
              }</span>
            </span>
          </button>

          <span class="hub__wordmark">Karera Spec</span>

          <button class="icon-btn" data-settings-toggle aria-expanded="false"
                  aria-controls="settings-panel" aria-label="Settings">${GEAR}</button>

          <div class="settings" id="settings-panel" data-settings hidden>
            <p class="kicker">Settings</p>
            <label class="field">
              <span>Quality</span>
              <select data-quality>
                <option value="auto"${state.quality === 'auto' ? ' selected' : ''}>Automatic</option>
                <option value="low"${state.quality === 'low' ? ' selected' : ''}>Low</option>
                <option value="medium"${state.quality === 'medium' ? ' selected' : ''}>Medium</option>
                <option value="high"${state.quality === 'high' ? ' selected' : ''}>High</option>
              </select>
            </label>
            <button class="btn btn--ghost btn--small" data-mute>${
              state.muted ? 'Sound off' : 'Sound on'
            }</button>
            <label class="field">
              <span>Password</span>
              <input type="password" data-new-password placeholder="Min 4 characters" autocomplete="new-password" />
            </label>
            <button class="btn btn--ghost btn--small" data-set-password>Set password</button>
            <p class="form-error" role="alert" data-password-note></p>
            <button class="btn btn--ghost btn--small" data-logout>Log out</button>
            <button class="btn btn--ghost btn--small" data-profiles>Switch driver</button>
            <button class="btn btn--ghost btn--small" data-howto>How to play</button>
            <p class="settings__foot">${modeLabel} · v0.1</p>
          </div>
        </header>

        <section class="showcase" aria-live="polite">
          <p class="kicker">${profile ? 'Current car' : 'Starter car'}</p>
          <canvas class="car-canvas" data-car-canvas role="img"
                  aria-label="${car.name}"></canvas>
          <h1 class="showcase__name">${car.name}</h1>
          <p class="showcase__tag">${car.tagline}</p>
          <div class="showcase__stats">
            ${statBar('Speed', car.topSpeed - 52, 16)}
            ${statBar('Accel', car.accel - 6, 6)}
            ${statBar('Grip', car.grip - 0.7, 0.5)}
            ${statBar('Economy', 1.0 - car.fuelBurn + 0.35, 0.7)}
          </div>
          ${
            profile
              ? `<p class="showcase__note">${profile.races} ${
                  profile.races === 1 ? 'race' : 'races'
                } finished · best lap ${formatLap(profile.bestLapMs)}</p>`
              : ''
          }
        </section>

        <div class="hub__setup">
          <div class="track-pick" role="group" aria-label="Track">
            ${trackSummaries()
              .map(
                (t) => `
              <button class="track-chip${t.id === state.selectedTrackId ? ' is-picked' : ''}" data-track="${t.id}">
                <b>${escapeHtml(t.name)}</b>
                <span>${t.length} m · ${'●'.repeat(t.difficulty)}${'○'.repeat(3 - t.difficulty)}</span>
              </button>`,
              )
              .join('')}
          </div>
          <div class="track-pick" role="group" aria-label="Mode">
            <button class="track-chip${state.selectedMode === 'race' ? ' is-picked' : ''}" data-mode="race">
              <b>Race</b><span>3 laps · against 4 rivals</span>
            </button>
            <button class="track-chip${state.selectedMode === 'free' ? ' is-picked' : ''}" data-mode="free">
              <b>Free Roam</b><span>drive anywhere · wrong-way warnings</span>
            </button>
          </div>
        </div>

        <nav class="hub__nav" aria-label="Main">
          <button class="btn btn--ghost" data-garage>Garage</button>
          <button class="btn btn--ghost" data-shop>Shop</button>
          <button class="btn btn--play" data-play ${profile ? '' : 'disabled'}>Play</button>
        </nav>
      </div>
    `,
      'screen screen--hub',
    );

    const panel = el.querySelector('[data-settings]') as HTMLElement;
    const toggle = el.querySelector('[data-settings-toggle]') as HTMLButtonElement;

    // The game draws the car the profile is using on this canvas.
    const stage = el.querySelector('[data-car-canvas]') as HTMLCanvasElement | null;
    if (stage) h.onCarCanvas(stage);

    toggle.addEventListener('click', () => {
      const opening = panel.hasAttribute('hidden');
      if (opening) panel.removeAttribute('hidden');
      else panel.setAttribute('hidden', '');
      toggle.setAttribute('aria-expanded', String(opening));
    });

    el.querySelector('[data-play]')?.addEventListener('click', h.onPlay);
    el.querySelector('[data-garage]')?.addEventListener('click', h.onGarage);
    el.querySelector('[data-shop]')?.addEventListener('click', h.onShop);
    el.querySelectorAll<HTMLButtonElement>('[data-track]').forEach((chip) =>
      chip.addEventListener('click', () => h.onTrack(chip.dataset.track!)),
    );
    el.querySelectorAll<HTMLButtonElement>('[data-mode]').forEach((chip) =>
      chip.addEventListener('click', () => h.onMode(chip.dataset.mode as 'race' | 'free')),
    );
    el.querySelector('[data-mute]')?.addEventListener('click', (event) => {
      // Toggle in place: re-rendering the hub would close the settings sheet.
      state.muted = !state.muted;
      (event.currentTarget as HTMLButtonElement).textContent = state.muted
        ? 'Sound off'
        : 'Sound on';
      h.onMute(state.muted);
    });
    (el.querySelector('[data-quality]') as HTMLSelectElement | null)?.addEventListener(
      'change',
      (event) => h.onQuality((event.target as HTMLSelectElement).value),
    );
    // There are two "profiles" and two "how to" entries: the chip and the sheet.
    el.querySelectorAll('[data-profiles]').forEach((node) =>
      node.addEventListener('click', h.onProfiles),
    );
    el.querySelector('[data-logout]')?.addEventListener('click', h.onLogout);
    const passwordInput = el.querySelector('[data-new-password]') as HTMLInputElement | null;
    const passwordNote = el.querySelector('[data-password-note]') as HTMLElement | null;
    el.querySelector('[data-set-password]')?.addEventListener('click', () => {
      void h.onSetPassword(passwordInput?.value ?? '').then((problem) => {
        if (passwordNote) passwordNote.textContent = problem ?? 'Password saved.';
        if (!problem && passwordInput) passwordInput.value = '';
      });
    });
    el.querySelectorAll('[data-howto]').forEach((node) =>
      node.addEventListener('click', h.onHowTo),
    );
  }

  showProfiles(
    state: { profiles: PlayerProfile[]; mode: StoreMode; selectedId: string | null },
    h: PickerHandlers,
  ): void {
    const cards = state.profiles
      .map(
        (p) => `
        <button class="profile-card${p.id === state.selectedId ? ' is-picked' : ''}" data-profile="${p.id}">
          <span class="avatar avatar--small" aria-hidden="true">${p.name.slice(0, 1).toUpperCase()}</span>
          <span class="profile-card__text">
            <span class="profile-card__name">${escapeHtml(p.name)}</span>
            <span class="profile-card__meta">${p.races} races · ${formatCredits(p.money)} cr · best ${formatLap(p.bestLapMs)}</span>
          </span>
          ${p.id === state.selectedId ? '<span class="profile-card__tick">Driving</span>' : ''}
        </button>`,
      )
      .join('');

    const empty = state.profiles.length === 0;

    const el = this.mount(`
      <div class="screen__inner menu" style="max-width:640px">
        <div class="brand">
          <h1>Who is driving?</h1>
          <p>${
            empty
              ? 'No drivers yet. Make one and it will be kept in the profile list.'
              : 'Pick a driver. Credits, cars, wins and best laps are saved to the profile.'
          }</p>
        </div>

        ${empty ? '' : `<div class="profile-list">${cards}</div>`}

        ${empty ? '' : `<div class="login-form" data-login-form>
          <p class="kicker">Log in</p>
          <label class="field">
            <span>Username</span>
            <input data-login-username placeholder="Driver name" autocomplete="username" />
          </label>
          <label class="field">
            <span>Password</span>
            <input type="password" data-login-password autocomplete="current-password" />
          </label>
          <button class="btn" type="button" data-login-submit>Log in</button>
          <p class="form-error" data-login-error role="alert"></p>
        </div>`}

        <form class="profile-new" data-new>
          <label class="field">
            <span>New driver</span>
            <input name="name" maxlength="${NAME_MAX}" autocomplete="off" spellcheck="false"
                   placeholder="Name on the car" aria-describedby="name-error" />
          </label>
          <label class="field">
            <span>Password (optional)</span>
            <input name="password" type="password" autocomplete="new-password" placeholder="Min 4 characters" />
          </label>
          <button class="btn" type="submit">Create driver</button>
        </form>
        <p class="form-error" id="name-error" role="alert"></p>

        <div class="menu-actions">
          <button class="btn btn--ghost" data-back>Back</button>
        </div>
        <p class="menu-foot">${
          state.mode === 'server' ? 'Shared profile list' : 'Saved in this browser'
        }</p>
      </div>
    `);

    el.querySelectorAll<HTMLButtonElement>('[data-profile]').forEach((card) => {
      card.addEventListener('click', () => {
        const id = card.dataset.profile!;
        const profile = state.profiles.find((p) => p.id === id);
        if (profile?.passwordSet) {
          // Passworded drivers log in instead of being one-click selected:
          // prefill the username and jump straight to the password field.
          this.pendingLoginId = id;
          const nameInput = el.querySelector<HTMLInputElement>('[data-login-username]');
          if (nameInput) nameInput.value = profile.name;
          el.querySelector<HTMLInputElement>('[data-login-password]')?.focus();
          return;
        }
        this.pendingLoginId = null;
        h.onSelect(id);
      });
    });

    const loginInput = el.querySelector('[data-login-password]') as HTMLInputElement | null;
    const usernameInput = el.querySelector('[data-login-username]') as HTMLInputElement | null;
    const loginError = el.querySelector('[data-login-error]') as HTMLElement | null;
    const submitLogin = () => {
      const identifier = usernameInput?.value.trim() || this.pendingLoginId || '';
      if (!identifier || !loginInput) {
        if (loginError) loginError.textContent = 'Enter your username.';
        return;
      }
      void h.onLogin(identifier, loginInput.value).then((problem) => {
        if (problem && loginError) loginError.textContent = problem;
      });
    };
    el.querySelector('[data-login-submit]')?.addEventListener('click', submitLogin);
    loginInput?.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') submitLogin();
    });
    el.querySelector('[data-back]')?.addEventListener('click', h.onBack);

    const form = el.querySelector('[data-new]') as HTMLFormElement;
    const input = form.querySelector('input[name="name"]') as HTMLInputElement;
    const error = el.querySelector('#name-error') as HTMLElement;
    const button = form.querySelector('button') as HTMLButtonElement;

    form.addEventListener('submit', (event) => {
      event.preventDefault();
      const name = normaliseName(input.value);
      // Same rule the API applies, so the player sees the problem before a round trip.
      const localProblem = validateName(name, state.profiles.map((p) => p.name));
      if (localProblem) {
        error.textContent = localProblem;
        input.focus();
        return;
      }
      error.textContent = '';
      button.disabled = true;
      button.textContent = 'Creating...';
      const password =
        (form.querySelector('input[name="password"]') as HTMLInputElement | null)?.value || undefined;
      void h.onCreate(name, password).then((problem) => {
        button.disabled = false;
        button.textContent = 'Create driver';
        if (problem) {
          error.textContent = problem;
          input.focus();
        }
      });
    });

    if (empty) input.focus();
    else usernameInput?.focus();
  }

  showHowTo(onBack: () => void): void {
    const el = this.mount(`
      <div class="screen__inner menu" style="max-width:640px">
        <div class="brand">
          <h1>How to play</h1>
        </div>
        <div class="panel">
          <h2>Drive</h2>
          <p><kbd>W</kbd> or <kbd>Up</kbd> throttle. <kbd>S</kbd> or <kbd>Down</kbd> is the
             <b>front brake</b>; <kbd>Space</kbd> is the <b>rear brake</b> — feather it into a
             turn to swing the tail around. <kbd>A</kbd><kbd>D</kbd> or the arrow keys steer.
             On a phone, use the on-screen buttons. In Free Roam, braking at a standstill
             reverses, and <kbd>H</kbd> is the handbrake for sliding turns. Driving against
             the track direction shows a Wrong way warning.</p>
          <h2>Gears</h2>
          <p>Six forward gears, automatic by default. Press <kbd>T</kbd> for manual, then
             <kbd>E</kbd> shifts up and <kbd>Q</kbd> shifts down. The tachometer by the speedo
             shows real revs — blip the throttle at a standstill to flare it — and the SHIFT
             light arms near the redline: over-revving in manual bounces off the limiter.</p>
          <h2>Nitro</h2>
          <p>Three charges a race. <kbd>Shift</kbd> spends one. Save them for the straights, where
             the extra top end is worth something.</p>
          <h2>Fuel</h2>
          <p>One tank lasts about a lap and a half. When the gauge turns red you need the pit
             lane: it opens on the right hand side of the long straight, marked by a striped
             kerb. Get into the lane and lift below the speed limit or it will not refuel.
             Missing the entry costs you a whole lap.</p>
          <h2>Corners</h2>
          <p>The car scrubs speed when you ask more of the tyres than they can give. Brake
             before the tight ones rather than steering harder. Brake force is capped per axle
             by grip: with ABS on (<kbd>B</kbd> toggles it) the car stops near the grip limit
             and keeps steering; with ABS off a stamped pedal locks wheels — front lock-up
             means no steering, rear lock-up swings the tail. Repeated hard stops heat the
             brakes and fade them until they cool.</p>
          <h2>Cars and credits</h2>
          <p>Everyone starts in the ${escapeHtml(
            CARS.find((c) => c.id === STARTER_CAR)?.name ?? 'Coupe',
          )} with ${formatCredits(STARTING_MONEY)} credits in the bank, which is enough for a
             beginner car in the shop. Every finish pays credits and a better place pays more,
             so a new car is a few good races away. Buy one and it becomes your car straight
             away.</p>
        </div>
        <div class="menu-actions">
          <button class="btn" data-back>Back</button>
        </div>
      </div>
    `);
    el.querySelector('[data-back]')?.addEventListener('click', onBack);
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
