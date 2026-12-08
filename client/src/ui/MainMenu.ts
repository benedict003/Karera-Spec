/**
 * The front of the game: title, driver picker and how to play.
 *
 * Kept apart from `Screens` (garage, pause, results) because these three share
 * one job: deciding who is playing and whether they can start.
 */

import {
  CARS,
  NAME_MAX,
  formatLap,
  normaliseName,
  validateName,
  type PlayerProfile,
} from '@clay/shared';
import type { StoreMode } from '../net/Profiles.js';

export interface TitleState {
  profile: PlayerProfile | null;
  mode: StoreMode;
  quality: string;
  muted: boolean;
}

export interface TitleHandlers {
  onRace: () => void;
  onGarage: () => void;
  onProfiles: () => void;
  onHowTo: () => void;
  onQuality: (tier: string) => void;
  onMute: (muted: boolean) => void;
}

export interface PickerHandlers {
  onBack: () => void;
  onSelect: (id: string) => void;
  onCreate: (name: string) => Promise<string | null>;
}

export class MainMenu {
  private readonly host: HTMLElement;
  private current: HTMLElement | null = null;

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

  showTitle(state: TitleState, h: TitleHandlers): void {
    const { profile } = state;
    const initial = profile ? profile.name.slice(0, 1).toUpperCase() : '?';
    const modeLabel =
      state.mode === 'server'
        ? 'Profiles saved on the server'
        : state.mode === 'local'
          ? 'Profiles saved in this browser'
          : 'Looking for the profile server';

    const stats = profile
      ? `<div class="menu-stats">
           <span><b>${profile.races}</b> races</span>
           <span><b>${profile.wins}</b> wins</span>
           <span>best lap <b>${formatLap(profile.bestLapMs)}</b></span>
         </div>`
      : '';

    const el = this.mount(`
      <div class="screen__inner menu">
        <div class="brand">
          <h1>Clay Circuit</h1>
          <p>Stop-motion racing on a tabletop made of clay. Three laps, one tank that will not last, and a pit lane you have to steer into.</p>
        </div>

        <div class="menu-account${profile ? '' : ' is-empty'}">
          <div class="avatar" aria-hidden="true">${initial}</div>
          <div class="menu-account__text">
            <p class="kicker">${profile ? 'Driver' : 'No driver yet'}</p>
            <p class="menu-account__name">${profile ? escapeHtml(profile.name) : 'Choose who is driving'}</p>
          </div>
          <button class="btn btn--ghost btn--small" data-profiles>
            ${profile ? 'Switch' : 'Choose driver'}
          </button>
        </div>

        ${stats}

        <div class="menu-actions">
          <button class="btn btn--big" data-race ${profile ? '' : 'disabled'}>
            ${profile ? 'Race' : 'Pick a driver to race'}
          </button>
          <button class="btn btn--ghost" data-garage>Garage</button>
          <button class="btn btn--ghost" data-howto>How to play</button>
        </div>

        <div class="menu-settings">
          <label class="field field--inline">
            <span>Quality</span>
            <select data-quality>
              <option value="auto"${state.quality === 'auto' ? ' selected' : ''}>Automatic</option>
              <option value="low"${state.quality === 'low' ? ' selected' : ''}>Low</option>
              <option value="medium"${state.quality === 'medium' ? ' selected' : ''}>Medium</option>
              <option value="high"${state.quality === 'high' ? ' selected' : ''}>High</option>
            </select>
          </label>
          <button class="btn btn--ghost btn--small" data-mute>${state.muted ? 'Sound off' : 'Sound on'}</button>
        </div>

        <p class="menu-foot">${modeLabel} · v0.1</p>
      </div>
    `);

    el.querySelector('[data-race]')?.addEventListener('click', h.onRace);
    el.querySelector('[data-garage]')?.addEventListener('click', h.onGarage);
    el.querySelector('[data-profiles]')?.addEventListener('click', h.onProfiles);
    el.querySelector('[data-howto]')?.addEventListener('click', h.onHowTo);
    el.querySelector('[data-mute]')?.addEventListener('click', () => h.onMute(!state.muted));
    (el.querySelector('[data-quality]') as HTMLSelectElement | null)?.addEventListener(
      'change',
      (e) => h.onQuality((e.target as HTMLSelectElement).value),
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
            <span class="profile-card__meta">${p.races} races · best ${formatLap(p.bestLapMs)}</span>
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
              : 'Pick a driver. Progress, wins and best laps are saved to the profile.'
          }</p>
        </div>

        ${empty ? '' : `<div class="profile-list">${cards}</div>`}

        <form class="profile-new" data-new>
          <label class="field">
            <span>New driver</span>
            <input name="name" maxlength="${NAME_MAX}" autocomplete="off" spellcheck="false"
                   placeholder="Name on the car" aria-describedby="name-error" />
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
      card.addEventListener('click', () => h.onSelect(card.dataset.profile!));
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
      void h.onCreate(name).then((problem) => {
        button.disabled = false;
        button.textContent = 'Create driver';
        if (problem) {
          error.textContent = problem;
          input.focus();
        }
      });
    });

    if (empty) input.focus();
  }

  showHowTo(onBack: () => void): void {
    const el = this.mount(`
      <div class="screen__inner menu" style="max-width:640px">
        <div class="brand">
          <h1>How to play</h1>
        </div>
        <div class="panel">
          <h2>Drive</h2>
          <p><kbd>W</kbd> or <kbd>Up</kbd> throttle. <kbd>S</kbd> or <kbd>Down</kbd> brake.
             <kbd>A</kbd><kbd>D</kbd> or the arrow keys steer. On a phone, use the on-screen buttons.</p>
          <h2>Nitro</h2>
          <p>Three charges a race. <kbd>Space</kbd> spends one. Save them for the straights, where
             the extra top end is worth something.</p>
          <h2>Fuel</h2>
          <p>One tank lasts about a lap and a half. When the gauge turns red you need the pit
             lane: it opens on the right hand side of the long straight, marked by a striped
             kerb. Get into the lane and lift below the speed limit or it will not refuel.
             Missing the entry costs you a whole lap.</p>
          <h2>Corners</h2>
          <p>The car scrubs speed when you ask more of the tyres than they can give. Brake
             before the tight ones rather than steering harder.</p>
          <h2>Unlocking cars</h2>
          <p>Everyone starts in the ${escapeHtml(
            CARS.find((c) => c.id === 'coupe')?.name ?? 'Coupe',
          )}. Finish races to open the rest of the garage.</p>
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
