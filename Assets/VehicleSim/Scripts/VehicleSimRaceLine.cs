using System;
using UnityEngine;

namespace VehicleSim
{
    /// <summary>Section 11: grip-limited racing-line speed profile with braking/acceleration passes.</summary>
    public static class VehicleSimRaceLine
    {
        /// <summary>
        /// Builds a speed profile [m/s] per sample.
        /// v_corner = sqrt(mu*g*(1+aeroFactor)/|curvature|), then a backward
        /// braking pass and a forward acceleration pass. difficulty scales mu.
        /// </summary>
        public static float[] BuildSpeedProfile(
            float[] curvature, float ds, float mu, float gravity,
            float aeroFactor, float aBrake, float aAccel,
            float difficulty = 1f, bool loop = false, float topSpeedMs = float.MaxValue)
        {
            if (curvature == null || curvature.Length == 0) return Array.Empty<float>();
            int n = curvature.Length;
            var v = new float[n];
            float g = Mathf.Max(0.1f, gravity);
            float muEff = Mathf.Max(0.01f, mu * Mathf.Clamp(difficulty, 0.1f, 2f));
            float aero = Mathf.Max(0f, 1f + aeroFactor);
            float top = topSpeedMs > 0f ? topSpeedMs : float.MaxValue;

            for (int i = 0; i < n; i++)
            {
                float k = Mathf.Abs(curvature[i]);
                float vc = k > 1e-5f ? Mathf.Sqrt(muEff * g * aero / k) : top;
                v[i] = Mathf.Min(top, Mathf.Max(0f, vc));
            }

            int backwardPasses = loop ? 2 : 1;
            for (int pass = 0; pass < backwardPasses; pass++)
            {
                for (int i = n - 2; i >= 0; i--)
                {
                    float next = v[i + 1];
                    v[i] = Mathf.Min(v[i], Mathf.Sqrt(next * next + 2f * Mathf.Max(0f, aBrake) * ds));
                }
                if (loop && n > 1)
                {
                    float wrapped = Mathf.Sqrt(v[0] * v[0] + 2f * Mathf.Max(0f, aBrake) * ds);
                    v[n - 1] = Mathf.Min(v[n - 1], wrapped);
                }
            }

            int forwardPasses = loop ? 2 : 1;
            for (int pass = 0; pass < forwardPasses; pass++)
            {
                for (int i = 1; i < n; i++)
                {
                    float prev = v[i - 1];
                    v[i] = Mathf.Min(v[i], Mathf.Sqrt(prev * prev + 2f * Mathf.Max(0f, aAccel) * ds));
                }
                if (loop && n > 1)
                {
                    float wrapped = Mathf.Sqrt(v[n - 1] * v[n - 1] + 2f * Mathf.Max(0f, aAccel) * ds);
                    v[0] = Mathf.Min(v[0], wrapped);
                }
            }
            return v;
        }

        public static float LookAheadDistance(float speedMs, float k, float c)
        {
            return Mathf.Max(0.5f, k * Mathf.Abs(speedMs) + c);
        }

        /// <summary>
        /// Pure pursuit: delta = atan(2*L*sin(eta)/L_d), where eta is the signed
        /// angle from the car forward to the look-ahead point (positive = right).
        /// </summary>
        public static float PurePursuitSteer(Vector3 carPos, Vector3 carForward, Vector3 targetPoint,
                                             float wheelbaseM, float lookAheadDistanceM)
        {
            Vector3 fwd = new Vector3(carForward.x, 0f, carForward.z);
            if (fwd.sqrMagnitude < 1e-6f) return 0f;
            fwd.Normalize();
            Vector3 to = new Vector3(targetPoint.x - carPos.x, 0f, targetPoint.z - carPos.z);
            float dist = to.magnitude;
            if (dist < 0.05f) return 0f;
            to /= dist;
            float crossY = Vector3.Cross(fwd, to).y;
            float dot = Vector3.Dot(fwd, to);
            float eta = Mathf.Atan2(crossY, dot);
            float ld = Mathf.Max(0.5f, lookAheadDistanceM);
            float delta = Mathf.Atan(2f * Mathf.Max(0.1f, wheelbaseM) * Mathf.Sin(eta) / ld);
            return VehicleSimMath.SanitizeFinite(delta);
        }
    }

    /// <summary>Small PID controller for Section 11 speed tracking.</summary>
    [Serializable]
    public class VehicleSimPid
    {
        public float kp = 0.25f;
        public float ki = 0.03f;
        public float kd = 0.02f;
        public float integralLimit = 20f;
        public float outputMin = -1f;
        public float outputMax = 1f;

        float _integral;
        float _prevError;
        bool _hasPrev;

        public void Reset()
        {
            _integral = 0f;
            _prevError = 0f;
            _hasPrev = false;
        }

        public float Update(float error, float dt)
        {
            float d = Mathf.Max(1e-5f, dt);
            if (_hasPrev) _integral = Mathf.Clamp(_integral + error * d, -integralLimit, integralLimit);
            float deriv = _hasPrev ? (error - _prevError) / d : 0f;
            _prevError = error;
            _hasPrev = true;
            float u = kp * error + ki * _integral + kd * deriv;
            return VehicleSimMath.SanitizeFinite(Mathf.Clamp(u, outputMin, outputMax));
        }
    }
}
