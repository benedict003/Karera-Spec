using UnityEngine;

namespace VehicleSim
{
    /// <summary>
    /// Section 1, Step 1: Read driver input -> throttle, brake, steer, handbrake, shift.
    /// Supports both live keyboard controls and deterministic scripted inputs for tests.
    /// </summary>
    public class VehicleSimInput : MonoBehaviour
    {
        [Header("Scripted Test Override")]
        public bool useScriptedInput;
        public VehicleInputCommand scriptedCommand;

        int _pendingShift;

        void Update()
        {
            if (useScriptedInput) return;

            if (Input.GetKeyDown(KeyCode.E)) _pendingShift = 1;
            else if (Input.GetKeyDown(KeyCode.Q)) _pendingShift = -1;
        }

        /// <summary>
        /// Reads and clamps inputs for one physics tick, consuming any pending shift request.
        /// </summary>
        public VehicleInputCommand ReadInput()
        {
            if (useScriptedInput)
            {
                var cmd = scriptedCommand;
                cmd.throttle = Mathf.Clamp01(VehicleSimMath.SanitizeFinite(cmd.throttle));
                cmd.brake = Mathf.Clamp01(VehicleSimMath.SanitizeFinite(cmd.brake));
                cmd.steer = Mathf.Clamp(VehicleSimMath.SanitizeFinite(cmd.steer), -1f, 1f);
                cmd.shift = Mathf.Clamp(cmd.shift, -1, 1);
                return cmd;
            }

            float v = Input.GetAxisRaw("Vertical");
            float h = Input.GetAxisRaw("Horizontal");

            var live = new VehicleInputCommand
            {
                throttle = Mathf.Clamp01(v),
                brake = Mathf.Clamp01(-v),
                steer = Mathf.Clamp(h, -1f, 1f),
                handbrake = Input.GetKey(KeyCode.Space),
                shift = _pendingShift
            };
            _pendingShift = 0;
            return live;
        }
    }
}
