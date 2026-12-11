# Vehicle physics — Forza-style plan, as implemented

Implements the accompanying complete plan for this browser/WebGL game.
Per the plan's own engine guidance, an existing JavaScript/WebGL project
keeps its renderer/world and gets a custom vehicle model — no engine
rewrite, no rigid-body library. The simulation stays a planar bicycle
model with a real velocity vector (the player car in both solo modes);
race robots keep the track-space sim.

## Phase mapping

| Plan phase | Implemented |
|---|---|
| 1 Foundation | Fixed 60 Hz timestep (plan: 60–120 Hz), SI units internally, ground following via track projection, slope gravity, world boundary. Static-stability tested (parked car does not creep). |
| 2 Tire model | Per-axle friction-circle saturation judged on *capped* demand, Pacejka-lite lateral falloff past each car's `peakSlip`, load transfer from longitudinal accel, combined longitudinal/lateral competition (drive + brake spend lateral capacity). |
| 3 Powertrain | Gearbox with per-gear torque + rev flare (shared `stepGearbox`), drivetrain launch traction by FWD/RWD/AWD, per-axle brake force with ABS and fade, handbrake rear lock, traction control (new). |
| 4 Steering/handling | Speed-sensitive lock + progressive input shaping, steady-state bicycle yaw with per-car understeer gradient `K` (`yaw = v·tan δ / (L + K·v²)`), yaw inertia lag (fast on reversal), drift equilibrium + countersteer catch, ESC-lite stability assist. |
| 5 Terrain | Per-axle surface sampling (front/rear axles see their own ground): road/pit μ1.0, gravel 0.62 (Coast), grass 0.48 (Peaks), sand 0.38 (Canyon) — each with rolling resistance and drive-efficiency. Straddling the road edge splits grip axle-by-axle. |
| 6 Assists | ABS (B), traction control (C), stability/ESC (V) — toggles with HUD messages; assists never steer the car for the driver and never fight an intentional drift (power/handbrake saturation and a post-handbrake grace window exempt them). |
| 7 Tuning | Garage upgrades (engine/tires/weight) feed `tunedMultipliers`; every car carries data-driven handling fields (below). |
| 8 Presentation | Wheel spin/steer from physics state, body roll/pitch/heave springs, smoke, skid marks, engine audio from gear revs, tachometer with per-car idle/redline. |
| 9 Validation | Acceptance tests in `shared/src/freeDrive.test.ts` (static stability, acceleration, repeatable braking, cornering saturation, drift recovery, terrain transition, TCS, downforce, tuning regression) + telemetry (below). |

## Data-driven car handling (`shared/src/cars.ts`)

Every car declares: `profile` (road/drift/rally/muscle/everyday),
`aeroDrag` (quadratic drag), `downforce` (0–1, grip grows with v²),
`cornerStiffness` (lateral-force scale), `peakSlip` (rad, tire-force peak),
`understeerK` (s²/m). No per-car movement code — balance lives in data.

## Telemetry (Phase 9)

- Every frame while racing, a sample (t, speed, latG, yawRate, slipDeg,
  rpm01, gear, per-axle saturation, wheel slip, brake temp, per-axle
  surface + mu, zone) is recorded to a 3600-sample ring buffer.
- Console: `__kareraTelemetry.samples`, `__kareraTelemetry.csv()`,
  `__kareraTelemetry.clear()`.
- In-game: press `` ` `` (Backquote) to toggle the overlay line
  (speed, latG, yaw, slip, axle surfaces/mu, saturation).

## Deliberate scope limits (plan non-goals / later phases)

- No 3D rigid-body chassis or per-wheel suspension travel/airborne
  physics: ground following is track-projection based; roll/pitch/heave
  are presentation springs driven by physics state (plan §1.2: effects
  must not drive the vehicle; a full solver is the "custom physics from
  scratch" path the plan reserves for new engines).
- No tire thermal model, tire wear, deformable terrain, water, clutch
  or turbo simulation (plan advanced extensions).
- Bots keep the lane-space race sim; the plan's model drives the player
  car (and thereby the visible handling) in both solo modes.
