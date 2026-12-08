/**
 * Entry point. Boots the game, wires the loading overlay, and reports anything
 * that stops WebGL2 coming up in a way a player can act on.
 */

import './style.css';
import { Game } from './game/Game.js';

const canvas = document.getElementById('stage') as HTMLCanvasElement | null;
const ui = document.getElementById('ui');
const boot = document.getElementById('boot');

function fail(title: string, detail: string): void {
  if (boot) boot.hidden = true;
  if (!ui) {
    document.body.textContent = `${title}. ${detail}`;
    return;
  }
  const panel = document.createElement('div');
  panel.className = 'screen';
  panel.innerHTML = `
    <div class="screen__inner" style="max-width:520px">
      <div class="results">
        <h2>${title}</h2>
        <p style="font-size:13px;line-height:1.55;color:var(--ink-soft)">${detail}</p>
        <div class="actions" style="justify-content:flex-start;margin-top:12px">
          <button class="btn" onclick="location.reload()">Try again</button>
        </div>
      </div>
    </div>`;
  ui.appendChild(panel);
}

async function bootGame(): Promise<void> {
  if (!canvas || !ui) {
    fail('Page did not load', 'The canvas or UI root is missing from index.html.');
    return;
  }

  const probe = document.createElement('canvas');
  if (!probe.getContext('webgl2')) {
    fail(
      'WebGL2 is not available',
      'Clay Circuit needs WebGL2. Try a current Chrome, Edge, Firefox or Safari, and check that hardware acceleration is enabled.',
    );
    return;
  }

  try {
    const game = await Game.create(canvas, ui);
    if (boot) boot.hidden = true;
    // Handy for the smoke test and for poking at a race from the console.
    (window as unknown as { clayGame?: Game }).clayGame = game;
  } catch (err) {
    console.error(err);
    fail(
      'The circuit failed to build',
      err instanceof Error ? `${err.message}` : 'Unknown error. Open the console for details.',
    );
  }
}

void bootGame();
