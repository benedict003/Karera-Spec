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
  /** Handbrake (H / Ctrl / gamepad X). Rear lock: stops fast, slides wide. */
  handbrake: boolean;
  /** Rear brake pedal (Space / gamepad B). `brake` above is the FRONT pedal (S). */
  rearBrake: boolean;
  /** Manual shift edge this tick: -1 down (Q), +1 up (E), 0 none. */
  shift: number;
  /** Anti-lock braking enabled (B toggles). Off lets axles lock under hard pedal. */
  abs: boolean;
  /** Traction control enabled (C toggles). Cuts drive torque at high wheel slip. */
  tcs: boolean;
  /** Stability assist enabled (V toggles). ESC-lite yaw/sideslip damping. */
  stability: boolean;
  /** True when the driver took manual gear control (T toggles). */
  manualGears: boolean;
}

export const IDLE_DRIVE: DriveInput = {
  steer: 0,
  throttle: 0,
  brake: 0,
  nitro: false,
  handbrake: false,
  rearBrake: false,
  shift: 0,
  manualGears: false,
  abs: true,
  tcs: true,
  stability: true,
};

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
  onGearMode?: (manual: boolean) => void;
  onAbsMode?: (on: boolean) => void;
  onTcsMode?: (on: boolean) => void;
  onStabilityMode?: (on: boolean) => void;
  private absOn = true;
  private tcsOn = true;
  private stabilityOn = true;
  private manualGears = false;
  private prevShiftUp = false;
  private prevShiftDown = false;

  get isManualGears(): boolean {
    return this.manualGears;
  }

  private readonly keyDown = (e: KeyboardEvent) => {
    if (e.repeat) return;
    // Typing a driver name must not also mute, pause or restart the game.
    if (isTextEntry(e.target)) return;
    this.held.add(e.code);
    if (e.code.startsWith('Arrow') || e.code === 'Space') e.preventDefault();
    if (e.code === 'KeyR') this.onRestart?.();
    if (e.code === 'KeyP' || e.code === 'Escape') this.onPause?.();
    if (e.code === 'KeyM') this.onMute?.();
    if (e.code === 'KeyT') {
      this.manualGears = !this.manualGears;
      this.onGearMode?.(this.manualGears);
    }
    if (e.code === 'KeyB') {
      this.absOn = !this.absOn;
      this.onAbsMode?.(this.absOn);
    }
    if (e.code === 'KeyC') {
      this.tcsOn = !this.tcsOn;
      this.onTcsMode?.(this.tcsOn);
    }
    if (e.code === 'KeyV') {
      this.stabilityOn = !this.stabilityOn;
      this.onStabilityMode?.(this.stabilityOn);
    }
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
    // Space is the rear brake pedal now; nitro lives on Shift (and N).
    const keyNitro =
      this.held.has('ShiftLeft') || this.held.has('ShiftRight') || this.held.has('KeyN');

    // Touch steering eases toward the target so the car does not twitch.
    const ease = 1 - Math.exp(-14 * dt);
    this.touchSteer += (this.touchSteerTarget - this.touchSteer) * ease;

    const pad = this.readGamepad();

    const shiftUp = this.held.has('KeyE');
    const shiftDown = this.held.has('KeyQ');
    const shift = (shiftUp && !this.prevShiftUp ? 1 : 0) + (shiftDown && !this.prevShiftDown ? -1 : 0);
    this.prevShiftUp = shiftUp;
    this.prevShiftDown = shiftDown;

    // Lane space is inverted on screen: laneX+ follows the track right-vector
    // (cos h, -sin h), which appears on the LEFT in the chase view (camera
    // looking along forward with Y up). Human steering is negated here so
    // pressing right drives screen-right; bots/server keep lane-space signs.
    return {
      steer: -clamp(steer + this.touchSteer + pad.steer),
      throttle: Math.max(keyThrottle, this.touchThrottle, pad.throttle),
      brake: Math.max(keyBrake, this.touchBrake, pad.brake),
      nitro: keyNitro || this.touchNitro || pad.nitro,
      handbrake:
        this.held.has('KeyH') ||
        this.held.has('ControlLeft') ||
        this.held.has('ControlRight') ||
        pad.handbrake,
      rearBrake: this.held.has('Space') || pad.rearBrake,
      shift,
      manualGears: this.manualGears,
      abs: this.absOn,
      tcs: this.tcsOn,
      stability: this.stabilityOn,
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
      handbrake: pad.buttons[2]?.pressed ?? false,
      rearBrake: pad.buttons[1]?.pressed ?? false,
      shift: 0,
      manualGears: false,
      abs: true,
      tcs: this.tcsOn,
      stability: this.stabilityOn,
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
