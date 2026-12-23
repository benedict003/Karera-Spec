# VehicleSim physics spec (authoritative reference)

Source: design spec handed over 2026-12-18. The `Assets/VehicleSim/Scripts/`
subsystems follow it one file per section; `VehicleSimVerify.RunAll` checks the
Section 13 targets. Keep this document next to the code and consult it before
touching physics.

## 0. Conventions

SI units. Vehicle frame: X right, Y up, Z forward (Unity).
Wheel index order: 0=FL, 1=FR, 2=RL, 3=RR.
Physics tick dt = 1/240. Use semi-implicit Euler. Let Unity's Rigidbody
integrate the chassis, and integrate wheel and engine states yourself.

## 1. Per-tick order (this order matters)

1. Read input -> throttle, brake, steer, handbrake, shift
2. Apply assist inputs (TCS throttle cut, ABS brake release, ESC wheel brakes)
3. Update steering angles (speed-sensitive, rate-limited, Ackermann)
4. For each wheel: raycast -> suspension compression and force -> load Fz
5. Anti-roll bars adjust Fz
6. Drivetrain: engine, clutch, gearbox, differential -> drive torque per wheel
7. For each wheel: tire forces from slip -> apply to body, integrate wheel omega
8. Brakes act on omega
9. Aero, rolling resistance, engine braking
10. Telemetry and assists' measurements for next tick

## 2. Suspension

For each wheel, cast a ray from the mount down, length L_max + R.

```
x    = clamp(L_max - (hitDistance - R), 0, L_max)     // compression
xdot = (x - x_prev) / dt
c    = xdot > 0 ? c_bump : c_rebound                  // rebound > bump
Fz   = max(0, k*x + c*xdot)                           // spring can't pull
if x >= L_max: Fz += k_bumpstop * (overshoot)         // bump stop
```

Apply Fz along the surface normal at the contact point. No ground hit means
Fz = 0 and the wheel is airborne.

Starting values (1400 kg car): k = 40000 N/m, c_bump = 3000, c_rebound = 4500,
travel 0.25 m. Check natural frequency f = (1/2pi)*sqrt(k/m_corner), which
should be 1.3-2.0 Hz. Critical damping is c_crit = 2*sqrt(k*m_corner), and you
want about 0.3-0.5 of it.

Anti-roll bar (per axle):

```
F_arb = k_arb * (x_left - x_right)
Fz_left += F_arb ; Fz_right -= F_arb      // clamp >= 0
```

Stiffer front ARB gives more understeer. Stiffer rear gives more oversteer.

Weight transfer comes out of the forces above. Use these only to verify it:

```
dFz_long = m * a_x * h_cog / wheelbase
dFz_lat  = m * a_y * h_cog / track
```

## 3. Tire model (the core)

### 3.1 Wheel-frame velocities

```
fwd   = steer-rotated wheel forward, projected onto ground plane
right = cross(normal, fwd)
v     = pointVelocity(contactPoint)
vLong = dot(v, fwd)
vLat  = dot(v, right)
```

### 3.2 Slip

```
v_ref = max(|vLong|, v_min)            // v_min ~ 1 to 3 m/s
kappa     = (omega*R - vLong) / v_ref          // slip ratio
alpha     = atan2(vLat, v_ref)             // slip angle
```

Relaxation length (greatly improves stability and realism):

```
kappa_f += (v_ref / sigma_kappa) * (kappa - kappa_f) * dt     // sigma ~ 0.1-0.3 m
alpha_f += (v_ref / sigma_alpha) * (alpha - alpha_f) * dt     // sigma ~ 0.3-1.0 m
```

This makes the tire lag at low speed instead of jittering. Clamp
v_ref/sigma * dt to at most 1.

### 3.3 Pacejka Magic Formula

```
f(x) = sin( C * atan( B*x - E*(B*x - atan(B*x)) ) )
```

Normalize so the peak sits at x=1: sx = kappa_f / kappa_peak,
sy = alpha_f / alpha_peak. Peaks are about kappa_peak = 0.12,
alpha_peak = 0.14 rad (8 deg). Suggested B~1.8, C~1.5, E~0.3, then retune from
the debug graph. Higher peak-slip values feel more forgiving and drifty.

### 3.4 Combined slip (friction circle)

```
s    = sqrt(sx^2 + sy^2)
mu_eff = mu0 * surfaceGrip * (1 - loadSens * (Fz/Fz0 - 1))     // Fz0 = static load
Fmax = mu_eff * Fz
F    = Fmax * f(s)
Fx   =  F * sx / s
Fy   = -F * sy / s
```

The direction split by sx/s, sy/s makes the total force vector never exceed
the friction circle, so braking in a corner naturally reduces cornering force.

### 3.5 Low-speed regime

Below ~3 m/s, blend lateral force to a "stop the sliding this tick" force:

```
Fy_static = clamp(-vLat * m_wheelShare / dt, -Fmax, Fmax)
blend = saturate(|vLong| / 3)
Fy = lerp(Fy_static, Fy, blend)
```

Do the same on slopes for Fx if the car must hold still on a hill with the
brake applied.

### 3.6 Rolling resistance

```
F_rr = -sign(vLong) * C_rr * Fz, with C_rr ~ 0.012 on asphalt.
```

### 3.7 Application

```
body.AddForceAtPosition(fwd*Fx + right*Fy, contactPoint)
```

Applying at the ground contact, below the COG, is what creates pitch and roll
from acceleration (weight transfer).

## 4. Wheel rotation

```
I_w * domega/dt = T_drive - T_brake*sign(omega) - Fx*R
```

Brake handling: compute domega_brake = T_brake*dt/I_w. If |omega| <=
domega_brake, set omega = 0, otherwise subtract it. This prevents the brake
from reversing the wheel. I_w ~ 1.5 kg*m^2.

## 5. Drivetrain

### 5.1 Engine

```
T_engine = torqueCurve(rpm) * throttle                    // throttle open
T_engine = -T_brake_engine * (rpm/redline)                 // throttle closed (engine braking)
if rpm >= redline: T_engine = 0                            // limiter
I_e * domega_e/dt = T_engine - T_clutch
```

### 5.2 Clutch

```
omega_in    = omega_wheel_avg * totalRatio                // transmission input speed
T_clutch = clamp(k_c * (omega_e - omega_in), -T_cmax, T_cmax)
```

Clutch slips when |T_clutch| = T_cmax, which lets the engine rev at launch.
When |omega_e - omega_in| is small and the clutch is engaged, lock them:
omega_e = omega_in. A simpler version: rpm = max(idle, |omega_in| * 60/2pi).

### 5.3 Gearbox

```
totalRatio = gearRatio[gear] * finalDrive          // reverse is negative
T_out = T_clutch * totalRatio * efficiency         // efficiency ~ 0.9
```

Auto shift: upshift if rpm > upRpm(throttle), downshift if rpm < downRpm.
After a shift, hold a cooldown and cut torque (shiftTime ~ 0.15-0.3 s). Pick
upRpm so the post-shift RPM stays above peak torque. Add hysteresis so it
doesn't hunt.

### 5.4 Differentials

Open: T_L = T_R = T/2.
LSD (torque-bias):

```
domega = omega_L - omega_R
lock = preload + (T>0 ? powerLock : coastLock) * |T|
dT = clamp(lock * sign(domega), -T*bias, T*bias)
T_L = T/2 - dT ; T_R = T/2 + dT          // shifts torque to the slower wheel
```

Locked: both wheels forced to one speed.
AWD: a center split T_front = split*T, T_rear = (1-split)*T, optionally with a
center LSD.

## 6. Brakes and ABS

```
T_brake_wheel = maxBrake * brakeInput * (front ? bias/2 : (1-bias)/2)
handbrake: rear wheels += T_hb
```

ABS (per wheel): if kappa < -kappa_abs (~ -0.12 to -0.15), multiply that
wheel's brake torque by a pressure value that drops at a fixed rate, and
recovers when slip normalizes. 15-20 Hz cycling is realistic.

## 7. Aero

```
F_drag = 0.5 * rho * Cd * A * v^2      // rho = 1.225
F_down = 0.5 * rho * Cl * A * v^2      // applied at front/rear points by aero balance
```

Apply drag opposite velocity at the COG, and downforce along -up at the chosen
points.

## 8. Steering

```
delta_max(v) = lerp(delta_low, delta_high, saturate(v / v_ref))      // speed-sensitive
delta_target = steerInput * delta_max
delta        = moveTowards(delta, delta_target, rate*dt)              // rate limiting
```

Ackermann, with turn radius R = L / tan(delta):

```
delta_inner = atan(L / (R - t/2))
delta_outer = atan(L / (R + t/2))
```

Blend by an Ackermann percentage (0 = parallel, 1 = full).

## 9. Driver assists

Traction control:

```
kappa_drive = max over driven wheels of kappa
if kappa_drive > kappa_tc:  throttle *= clamp(1 - gain * (kappa_drive - kappa_tc), 0, 1)
```

Stability control (yaw-rate bicycle model):

```
psi_dot_des = v * delta / (L * (1 + K_us * v^2))       // K_us ~ understeer gradient
e     = psi_dot_actual - psi_dot_des
oversteer  (|psi_dot_actual| > |psi_dot_des| + tol): brake the outer front wheel by gain*|e|
understeer (|psi_dot_actual| < |psi_dot_des| - tol): brake the inner rear wheel by gain*|e|
also cut throttle when active
```

Put a dead band and a rate limit on the brake output so it doesn't buzz.

Rewind: ring buffer storing position, rotation, velocity, angularVelocity,
omega for each wheel, gear, steer every 0.1 s for 15 s.

## 10. Surfaces

```
surfaceGrip     : multiplies mu  (asphalt 1.0, wet 0.7, gravel 0.6, dirt 0.65, snow 0.3)
kappa_peak, alpha_peak  : larger on loose surfaces (peak is wider and flatter)
C_rr            : higher on loose surfaces
```

Rain: mu *= 1 - wetness*0.3. Aquaplaning: grip loss grows with v and water
depth above a critical speed. Interpolate across boundaries over about 0.1 s
to avoid spikes.

## 11. AI racing line speed profile

```
v_corner[i] = sqrt( mu * g * (1 + aeroFactor) / |curvature[i]| )     // grip-limited speed
// Backward pass (braking)
v[i] = min(v[i], sqrt(v[i+1]^2 + 2 * a_brake * ds))
// Forward pass (acceleration)
v[i] = min(v[i], sqrt(v[i-1]^2 + 2 * a_accel * ds))
```

Steer with pure pursuit: delta = atan(2 L sin(eta) / L_d), where eta is the
angle to a look-ahead point and L_d = k * v + c. Control speed with a PID
loop. Difficulty is a multiplier on mu used in the line speeds (e.g. 0.85 to
1.0).

## 12. Performance Index

```
PI = a*(power/weight) + b*topSpeed + c*(lateralG) + d*(0-100 inverse) + e*(brake g)
```

Map ranges to classes D, C, B, A, S1, S2, X.

## 13. Validation targets (for a 1400 kg, 300 hp RWD car)

| Test | Target |
| --- | --- |
| Static load sum | m*g within 1% |
| Settle after drop | < 1.5 s, <= 1 overshoot |
| 0-100 km/h | ~5.5 s +-10% |
| Top speed | ~250 km/h +-10% |
| Skidpad | 1.0-1.1 g, steady |
| 100-0 km/h | ~36 m |
| Standstill drift | < 0.01 m/s over 30 s |
| Framerate independence | same result at 30/60/144 FPS |

## 14. Instability checklist (give this to the AI too)

- Use slip relaxation and a minimum reference speed, or the wheels jitter at
  low speed.
- Never let brakes reverse wheel direction.
- Clamp every force to finite values (check for NaN each tick).
- Rays must ignore the car's own colliders.
- Raise solver iterations if the car shakes at rest, and keep the center of
  mass low.
- Debug with graphs of force against slip before tuning any other parameter.
