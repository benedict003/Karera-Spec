/**
 * Input for keyboard, touch and gamepad, normalised into one shape.
 *
 * Steering returns to centre when nothing is held, because sticky steering feels
 * broken on a keyboard. Nitro is a request: the sim decides whether the car has
 * a charge left.
 */

export interface DriveInput {
  steer: number;
  throttle: number;
  brake: number;
  nitro: boolean;
}

export const IDLE_DRIVE: DriveInput = { steer: 0, throttle: 0, brake: 0, nitro: false };

export class InputController {
  private readonly held = new Set<string>();
  private touchThrottle = 0;
  private touchBrake = 0;
  private touchNitro = false;
  private touchSteerTarget = 0;
  private touchSteer = 0;
  private usingTouch = false;
  onRestart?: () => void;
  onPause?: () => void;
  onMute?: () => void;

  private readonly keyDown = (e: KeyboardEvent) => {
    if (e.repeat) return;
    // Typing a driver name must not also mute, pause or restart the game.
    if (isTextEntry(e.target)) return;
    this.held.add(e.code);
    if (e.code.startsWith('Arrow') || e.code === 'Space') e.preventDefault();
    if (e.code === 'KeyR') this.onRestart?.();
    if (e.code === 'KeyP' || e.code === 'Escape') this.onPause?.();
    if (e.code === 'KeyM') this.onMute?.();
  };

  private readonly keyUp = (e: KeyboardEvent) => {
    this.held.delete(e.code);
  };

  private readonly onBlur = () => {
    this.held.clear();
    this.touchSteerTarget = 0;
    this.touchThrottle = 0;
    this.touchBrake = 0;
    this.touchNitro = false;
  };

  attach(): void {
    window.addEventListener('keydown', this.keyDown);
    window.addEventListener('keyup', this.keyUp);
    window.addEventListener('blur', this.onBlur);
  }

  detach(): void {
    window.removeEventListener('keydown', this.keyDown);
    window.removeEventListener('keyup', this.keyUp);
    window.removeEventListener('blur', this.onBlur);
  }

  setTouchSteer(v: number): void {
    this.usingTouch = true;
    this.touchSteerTarget = Math.max(-1, Math.min(1, v));
  }

  setTouchButton(button: 'throttle' | 'brake' | 'nitro', down: boolean): void {
    this.usingTouch = true;
    if (button === 'throttle') this.touchThrottle = down ? 1 : 0;
    else if (button === 'brake') this.touchBrake = down ? 1 : 0;
    else this.touchNitro = down;
  }

  get touchActive(): boolean {
    return this.usingTouch;
  }

  read(dt: number): DriveInput {
    let steer = 0;
    if (this.held.has('ArrowLeft') || this.held.has('KeyA')) steer -= 1;
    if (this.held.has('ArrowRight') || this.held.has('KeyD')) steer += 1;

    const keyThrottle = this.held.has('ArrowUp') || this.held.has('KeyW') ? 1 : 0;
    const keyBrake = this.held.has('ArrowDown') || this.held.has('KeyS') ? 1 : 0;
    const keyNitro =
      this.held.has('Space') ||
      this.held.has('ShiftLeft') ||
      this.held.has('ShiftRight') ||
      this.held.has('KeyN');

    // Touch steering eases toward the target so the car does not twitch.
    const ease = 1 - Math.exp(-14 * dt);
    this.touchSteer += (this.touchSteerTarget - this.touchSteer) * ease;

    const pad = this.readGamepad();

    return {
      steer: clamp(steer + this.touchSteer + pad.steer),
      throttle: Math.max(keyThrottle, this.touchThrottle, pad.throttle),
      brake: Math.max(keyBrake, this.touchBrake, pad.brake),
      nitro: keyNitro || this.touchNitro || pad.nitro,
    };
  }

  private readGamepad(): DriveInput {
    const pads = navigator.getGamepads?.() ?? [];
    const pad = Array.from(pads).find((p) => p?.connected);
    if (!pad) return IDLE_DRIVE;
    const axis = pad.axes[0] ?? 0;
    return {
      steer: Math.abs(axis) > 0.12 ? axis : 0,
      throttle: pad.buttons[7]?.value ?? 0,
      brake: pad.buttons[6]?.value ?? 0,
      nitro: (pad.buttons[0]?.pressed ?? false) || (pad.buttons[5]?.pressed ?? false),
    };
  }
}

function clamp(v: number): number {
  return v < -1 ? -1 : v > 1 ? 1 : v;
}

function isTextEntry(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) return false;
  const tag = target.tagName;
  return tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || target.isContentEditable;
}
