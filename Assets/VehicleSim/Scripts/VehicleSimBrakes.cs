using UnityEngine;

namespace VehicleSim
{
    /// <summary>
    /// Section 1, Step 8 (Sections 4 & 6): Service brakes, handbrake, ABS pressure scaling,
    /// ESC wheel brake torque, and zero-crossing-safe wheel omega braking integration.
    /// </summary>
    public class VehicleSimBrakes : MonoBehaviour
    {
        /// <summary>
        /// Step 8: Computes per-wheel brake torque (service brake * bias * ABS + handbrake + ESC)
        /// and integrates brake effect on wheel omega without reversing wheel direction.
        /// </summary>
        public void StepBrakes(VehicleInputCommand cmd, float dt, VehicleSimConfig cfg,
                               VehicleSimAssists assists, WheelSimState[] wheels)
        {
            if (cfg == null || wheels == null || wheels.Length < WheelIndex.Count) return;

            float safeDt = Mathf.Max(1e-6f, dt);
            float iw = Mathf.Max(1e-5f, cfg.wheelInertia);
            float brakeIn = Mathf.Clamp01(cmd.brake);
            float frontShare = Mathf.Clamp01(cfg.brakeBias) * 0.5f;
            float rearShare = (1f - Mathf.Clamp01(cfg.brakeBias)) * 0.5f;

            for (int i = 0; i < WheelIndex.Count; i++)
            {
                ref WheelSimState w = ref wheels[i];
                bool isFront = i == WheelIndex.FL || i == WheelIndex.FR;

                float absMult = assists != null && assists.absEnabled
                    ? Mathf.Clamp01(assists.AbsPressure[i])
                    : 1f;
                float escTorque = assists != null && assists.escEnabled
                    ? Mathf.Max(0f, assists.EscWheelBrakeTorque[i])
                    : 0f;

                float share = isFront ? frontShare : rearShare;
                float tService = cfg.maxBrakeTorqueNm * brakeIn * share * absMult;
                float tHandbrake = (!isFront && cmd.handbrake) ? cfg.handbrakeTorqueNm : 0f;
                float tBrake = Mathf.Max(0f, VehicleSimMath.SanitizeFinite(tService + tHandbrake + escTorque));

                w.brakeTorque = tBrake;
                w.absPressure = absMult;

                if (tBrake <= 0f) continue;

                // Section 4: prevent brake torque from reversing wheel rotation direction.
                float dOmegaBrake = (tBrake * safeDt) / iw;
                if (Mathf.Abs(w.omega) <= dOmegaBrake)
                    w.omega = 0f;
                else
                    w.omega -= Mathf.Sign(w.omega) * dOmegaBrake;

                w.omega = VehicleSimMath.SanitizeFinite(w.omega);
            }
        }
    }
}
