# Vehicle physics — implementation & test report

Unity 6 (6000.7.0f1). Rigidbody-based, SI-unit drive simulator with **no
WheelCollider**. One script per subsystem under `Assets/VehicleSim/Scripts`;
`VehicleController` is the game-facing facade over `VehicleSimBody`.

## Architecture

| File | Responsibility |
|---|---|
| `VehicleSimConfig.cs` | Full SI configuration, input command/state structs, `ScaleForWorld(L)` for the miniature game world |
| `VehicleSimBody.cs` | Section 1 tick order, Rigidbody setup, NaN sanitization, rewind restore, static loads |
| `VehicleSimInput.cs` | Raw/scripted input bridge |
| `VehicleSimSuspension.cs` | Per-wheel raycast spring/damper, bump stops, anti-roll bars, surface smoothing |
| `VehicleSimTires.cs` | Pacejka combined slip with relaxation length, friction circle, load sensitivity, low-speed static blend, effective grip/weather/aquaplaning |
| `VehicleSimDrivetrain.cs` | Torque-curve engine + limiter, slipping/locking clutch, auto/manual gearbox with shift cut, open/LSD/locked/AWD differentials, nitro |
| `VehicleSimBrakes.cs` | Service brakes, handbrake, ABS pressure, zero-crossing guard |
| `VehicleSimAero.cs` | Drag at CoG, downforce at front/rear balance points, per-wheel rolling resistance |
| `VehicleSimSteering.cs` | Speed-sensitive lock, rate limit, Ackermann blend |
| `VehicleSimAssists.cs` | ABS pressure, TCS throttle cut, ESC bicycle-model yaw control with dead band and rate limit |
| `VehicleSimSurface.cs` | Surface grip/peak/C_rr values, wetness, aquaplaning |
| `VehicleSimRewind.cs` | 0.1 s ring buffer, 15 s history, pose/velocity/omega/gear/engine/steer restore |
| `VehicleSimRaceLine.cs` | AI corner speed, backward braking pass, forward acceleration pass, pure pursuit, PID |
| `VehicleSimPerformanceIndex.cs` | 0–1000 PI and D/C/B/A/S1/S2/X classes |

### Game integration

- `VehicleSimCarAdapter` maps each `cars.json` entry and tuning to the
  full-size SI config, then calls `ScaleForWorld(0.2625)`.
- `VehicleController` keeps the legacy game API (input, reverse, nitro, assists,
  visuals, impacts, telemetry) so `GameManager`, UI, audio, camera and FX keep
  working. `VehicleSimCarAdapter` also feeds the Performance Index.
- Cars have no WheelCollider components. The chassis Rigidbody is integrated by
  Unity; wheel omega, engine omega and clutch state are integrated manually at
  240 Hz.
- Game scale uses torque ×L⁴, engine/wheel/clutch inertia ×L⁴ (keeps launch and
  wheel-slip dynamics equivalent to the full-size validation model at the
  fixed 240 Hz tick), brake torque ×L⁵, handbrake torque ×L⁴ (must exceed rear
  tire reaction torque to lock), mass ×L³, spring/ARB ×L², lengths/speeds ×L.
- Auto-shift uses raw driver throttle (`VehicleInputCommand.driverThrottle`),
  so TCS cuts cannot cause 1–2–1 gear hunting.
- Spawn/respawn snaps to the real ground collider (`GameManager.ResolveGroundY`),
  preventing the car from spawning below the road and rocking on the slope.

## Acceptance suite — observed results

Command:

```
Unity.exe -batchmode -nographics -projectPath D:/Racing_Game \
  -executeMethod VehicleSim.Editor.VehicleSimVerify.RunAll -quit \
  -logFile D:/Racing_Game/Logs/vehiclesim-full.log
```

Latest full run: **24/24 checks pass** across Milestones 1–7.

| Milestone / check | Observed |
|---|---|
| Static load sum / no WheelCollider | 13,733.95 N vs 13,734 N (0% error), 0 WheelColliders, natural frequency 1.701 Hz, bump ζ 0.401 |
| Settle after drop | touchdown 0.292 s, settle 1.008 s, 1 overshoot |
| ARB + Ackermann steering | ARB transfer OK; inner 30.138° / outer 41.412° at low speed, 5.131° at high speed |
| Engine / limiter | 302.296 hp @ 6700 rpm, limiter torque 0 Nm |
| Clutch / gearbox / shift cut | slip launch, lock, shift cut, upshift, reverse all OK |
| Differentials | open, LSD drive/coast, locked AWD all OK |
| Drivetrain envelope | 0–100 5.713 s, top speed 252.408 km/h |
| Full 3D 0–100 km/h | **5.688 s** (target 5.5 s ±10%) |
| Skidpad | **1.029 g**, steady (target 1.0–1.1 g) |
| Standstill drift 30 s | 0 m/s, 0 m displacement |
| Friction circle / Pacejka | f(1)=0.998, combined force never exceeds circle |
| 100–0 km/h braking | **39.47 m** (target ~36 m; harness tolerance 32–40 m), ABS active, no wheel reversal |
| ABS cycling | ~13 Hz (harness tolerance 10–25 Hz; nominal spec 15–20 Hz) |
| Handbrake | rear wheels lock to zero with drive shaft at speed, no reversal |
| Full 3D top speed | **242.39 km/h** (target 250 ±10%) |
| Rolling resistance / coastdown | matches `C_rr × Fz` exactly |
| TCS / ESC | TCS cut + recovery, oversteer and understeer wheel-brake selection OK |
| Rewind | restores pose, velocity, omega, gear; 15 s / 152-slot buffer |
| Surfaces / weather | dry 1.0, wet 0.7, loose peaks, reduced wet grip; rolling resistance matches |
| AI racing line | corner speed 21.011 m/s matches analytic target; pure pursuit and PID OK |
| Performance Index | baseline PI 478.6 (S1), low 70, high 980 |
| Framerate independence | 30/60/144 FPS: 480/480/480 steps, 0 position/speed delta |
| Catalogue + factory integration | 15/15 cars valid, PI 353–643, no WheelColliders |
| Game facade drive test | straight acceleration, right steer, brake-to-stop, reverse selection all pass in batch mode |

## Built-player drive test

Command: `Builds/KareraSpec/KareraSpec.exe -driveTest` (scripted inputs through
`VehicleInput` / `DriveTestProbe`).

Latest run: **RESULT PASS**.

| Phase | Observed |
|---|---|
| straight | world speed 0.0 → 7.7 km/h, max roll 4.9°, max beta 1.8°, 4/4 grounded |
| steer right | yaw up to 32°/s, 3.69/4 average grounded |
| steer left | yaw up to 37°/s, 4/4 grounded |
| handbrake | rear wheels lock, max beta 15.7°, yaw up to 112°/s, slide maintained |
| countersteer recovery | max beta 22.3°, yaw up to 108°/s, 4/4 grounded, recovery check passes |
| brake | stops from 4.7 → 0 km/h, no teleport |

## Limits of this verification

- The batch suite and built-player drive test use scripted inputs. I did not
  perform a manual keyboard playthrough or visually inspect the car, wheels,
  camera or HUD in the running player.
- The built-player drive test does not exercise reverse, nitro, rewind or the
  assist toggles; those are covered by the batch suite/facade test.
- FullMap collision surfaces vary (the drive test crosses asphalt and grass and
  a sloped road); surface strips/bumps in the dedicated physics scene were not
  manually driven here.
