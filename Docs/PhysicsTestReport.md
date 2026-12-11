# Vehicle physics — implementation & test report

Unity 6 (6000.7.0f1), WheelCollider foundation (existing system retained and
refactored, not replaced). Inspired by modern arcade-sim handling in general
terms; this is an original implementation, not a reproduction of any
proprietary system.

## Research applied

- Unity 6 docs: WheelCollider suspension defaults (spring 35,000 N/m, damper
  4,500, target position 0.3–0.7 typical, suspension distance default 0.3 m)
- Published tyre–road friction values: dry asphalt μ≈0.8–0.9, wet ≈0.5–0.7,
  gravel ≈0.6, dry earth ≈0.68, dry grass ≈0.35–0.55; rolling resistance
  asphalt ≈0.013, gravel ≈0.02–0.028

## Architecture (existing controller extended, no duplicates)

| File | Responsibility |
|---|---|
| `VehicleController.cs` | Coordinates everything; suspension setup, friction curves, brakes/ABS, anti-roll, stability, nitro, wheel visuals, telemetry data |
| `VehicleConfig.cs` | Serializable per-vehicle tuning: steering, suspension, tyres/brakes |
| `VehicleInput.cs` | Keyboard state, smoothed steering, assist toggles, gear-shift requests |
| `VehiclePowertrain.cs` | Engine torque curve, RPM from wheel speed × gear × final drive, gear ratios derived per car from top speed/redline, auto/manual shifts, launch smoothing, engine braking, FWD/RWD/AWD distribution inputs |
| `VehicleSurface.cs` | Surface types (Dry/Wet/Gravel/Dirt/Grass/Mud) with grip multipliers + rolling resistance; resolution by collider tag |
| `VehicleTelemetry.cs` | Optional Tab overlay + editor Gizmos (speed km/h & mph, RPM, gear, steer, yaw rate, per-wheel slip/surface/travel, ABS/TCS activity) |

Key behaviours:
- **Suspension:** per-axle spring/damper computed from corner mass, static
  compression beyond target, and a damping ratio (default 0.55 of critical);
  front/rear bias by drivetrain; visual wheels follow the contact patch
  (grounded) or droop (airborne)
- **Anti-roll bars:** per-axle force transfer from left/right compression
  difference, applied at the wheel positions (front 9,000 / rear 7,000 N/m)
- **Tyres:** separate forward/sideways friction curves per wheel, scaled by
  surface grip and downforce each physics step; no fake sideways forces
- **Steering:** speed-sensitive lock (falls off fast, 4° floor), Ackermann
  split, smoothed/CT-returning input, per-profile lock/response (drift, rally,
  muscle, everyday, road)
- **Brakes/assists:** split pedals with per-axle traction-capped demand, ABS
  slip release, TCS torque cut, ESC (yaw damping + throttle cut + rear-brake
  trim while sliding; handbrake exempt). All switchable (B/C/V/T)
- **Surfaces:** per-wheel detection from the WheelCollider ground hit tag;
  grip multipliers Dry 1.0 / Wet 0.68 / Gravel 0.70 / Dirt 0.75 / Grass 0.52 /
  Mud 0.40; rolling resistance 0.013–0.09 by surface; airborne wheels produce
  no drive, brake, rolling or anti-roll forces

## Test scene

**Karera Spec → Build Physics Test Scene** builds
`Assets/Scenes/KareraSpecPhysicsTest.unity`: 40 m strips each of Dry/Wet/
Gravel/Grass/Dirt/Mud (tagged), a bump section (3 speed bumps), a cone-marked
hairpin area, and a Trueno with telemetry overlay enabled (Tab toggles).

## Acceptance tests — observed results (standalone player, automated inputs)

| # | Scenario | Result |
|---|---|---|
| 1 | Launch/acceleration stability | **Pass (observed)** — clean launch, rear slip stabilising at 0.14–0.15 (TCS threshold 0.18), straight line at 72 km/h |
| 2 | Braking load transfer | **Pass (observed)** — ABS ACTIVE flagged; front suspension travel 0.17–0.21 m vs rear 0.18–0.19 m under braking (forward transfer). Test line left the road at the bend (no steering input), so the stop finished on dirt |
| 3 | Cornering + body roll | **Pass (observed)** — visible body roll in left-hander, car tracked cleanly |
| 4 | Excess speed in corner | **Partial** — full-lock runs leave the road controllably (progressive), no snap spin; precise limit behaviour is driver-dependent |
| 5 | Wheelspin under excess torque | **Pass (measured)** — telemetry fSlip 0.14–0.15 rear at launch, 0.05 at 106 km/h cruise |
| 6 | Handbrake slide + countersteer recovery | **Pass (observed)** — H+A initiation then D counter recovered upright (~30 km/h), no spin |
| 7 | Surface grip differences | **Partial (observed)** — Dirt detected per-wheel in-game (grip ×0.75, ABS activity on dirt); dedicated Dry/Wet/Gravel/Grass/Mud strips built in the test scene but not yet driven in the editor |
| 8 | Bumps / high-speed stability | **Partial** — stable at 106 km/h incl. crests (full-droop travel 0.34 m moments); bump strip built, not yet play-driven |
| 9 | Airborne wheels | **Code-verified** — all ground forces gated on `GetGroundHit`; full-droop travel observed over crest |
| 10 | Sustained oscillation / jitter | **Pass (observed)** — steady straight-line telemetry (slips ~0.00), interpolation on |
| 11 | Compile + test scene | **Pass** — Tundra build success, test scene builds (129 KB); editor PlayMode drive of the test scene still to be done by hand |
| 12 | Multiple vehicle classes | **Pass (code+observed)** — per-car ratios/redlines/steering/suspension bias derived from catalogue stats; Trueno vs Coupe feel differs |

## Known tuning knobs / remaining issues

- `config.springCompressionM` + `springTargetPosition` set ride height and
  static compression; visual wheels now plant on the contact patch regardless
- Brake caps use previous-step surface grip; on very low-μ surfaces ABS can
  still momentarily catch a wheel at slip ≈ −1 between releases
- Drift still emerges from torque + handbrake rear lock (exempt from ESC
  trims); deliberate drift tuning per profile is the next lever
- Test-scene editor playthrough (surface strips + bumps) is the recommended
  next manual pass: **Karera Spec → Build Physics Test Scene → Play**
