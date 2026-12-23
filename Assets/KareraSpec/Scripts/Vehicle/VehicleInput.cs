using UnityEngine;

namespace KareraSpec
{
    public struct VehicleInputState
    {
        public float Throttle;   // 0..1
        public float Steer;      // -1..1, smoothed
        public bool FrontBrake;  // S or Down axis
        public bool RearBrake;   // Space
        public bool Handbrake;   // H
        public bool Nitro;       // Shift
    }

    /// <summary>
    /// Keyboard input for the player vehicle: raw digital pedals, smoothed
    /// steering (approach/return rates), assist toggles (B/C/V), auto/manual
    /// gear toggle (T) and one-shot gear shift requests (E/Q).
    /// Controller gates everything with ControlsEnabled.
    /// </summary>
    public class VehicleInput : MonoBehaviour
    {
        public float steerResponseRate = 3.2f;
        public float steerReturnRate = 4.2f;

        public VehicleInputState State { get; private set; }
        public bool AbsOn { get; private set; } = true;
        public bool TcsOn { get; private set; } = true;
        public bool StabilityOn { get; private set; } = true;
        public bool ManualGears { get; private set; }
        public int GearShiftRequest { get; set; }

        // Scripted input for the built-in drive test (-driveTest): when
        // driveTestScripted is true Update() ignores the keyboard and uses
        // these held throttle / steering / brake / handbrake values instead.
        public bool driveTestScripted;
        public float driveTestSteerRaw;
        public float driveTestThrottle;
        public bool driveTestFrontBrake;
        public bool driveTestHandbrake;

        void Update()
        {
            // Batch-mode tests call Update via SendMessage when Time.deltaTime can be 0.
            float dt = Time.deltaTime > 0f ? Time.deltaTime : 1f / 60f;
            float steerTarget = driveTestScripted ? Mathf.Clamp(driveTestSteerRaw, -1f, 1f) : Input.GetAxisRaw("Horizontal");
            float rate = Mathf.Approximately(steerTarget, 0f) ? steerReturnRate : steerResponseRate;
            // Countersteering must snap across centre fast — recovery windows are fractions of a second.
            if (!Mathf.Approximately(steerTarget, 0f) && !Mathf.Approximately(State.Steer, 0f)
                && Mathf.Sign(steerTarget) != Mathf.Sign(State.Steer))
                rate = steerResponseRate * 3.12f; // +20% countersteer snap
            else if (!Mathf.Approximately(steerTarget, 0f) && Mathf.Sign(steerTarget) == Mathf.Sign(State.Steer))
            {
                // Hard turn-in delay: steering further into a full-lock turn
                // ramps up to 50% slower (smoothly with input hardness), so
                // turn-in is progressive instead of snapping the nose in —
                // steadier drift initiation. Countersteer/return unaffected.
                float hard = Mathf.SmoothStep(0.5f, 1f, Mathf.Abs(steerTarget));
                rate *= 1f - 0.5f * hard;
            }
            float steer = Mathf.MoveTowards(State.Steer, steerTarget, rate * dt);

            if (driveTestScripted)
            {
                State = new VehicleInputState
                {
                    Throttle = Mathf.Clamp01(driveTestThrottle),
                    Steer = steer,
                    FrontBrake = driveTestFrontBrake || driveTestThrottle < 0f,
                    RearBrake = false,
                    Handbrake = driveTestHandbrake,
                    Nitro = false,
                };
            }
            else
            {
                State = new VehicleInputState
                {
                    Throttle = Input.GetAxisRaw("Vertical") > 0 ? 1f : 0f,
                    Steer = steer,
                    FrontBrake = Input.GetKey(KeyCode.S) || Input.GetAxisRaw("Vertical") < 0,
                    RearBrake = Input.GetKey(KeyCode.Space),
                    Handbrake = Input.GetKey(KeyCode.H) || Input.GetKey(KeyCode.Space), // Space = handbrake: rears lock & slide
                    Nitro = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift),
                };

                if (Input.GetKeyDown(KeyCode.T)) { ManualGears = !ManualGears; Debug.Log(ManualGears ? "Manual gears (E/Q)" : "Automatic gears"); }
                if (Input.GetKeyDown(KeyCode.B)) { AbsOn = !AbsOn; Debug.Log(AbsOn ? "ABS on" : "ABS off"); }
                if (Input.GetKeyDown(KeyCode.C)) { TcsOn = !TcsOn; Debug.Log(TcsOn ? "TCS on" : "TCS off"); }
                if (Input.GetKeyDown(KeyCode.V)) { StabilityOn = !StabilityOn; Debug.Log(StabilityOn ? "Stability on" : "Stability off"); }
                if (Input.GetKeyDown(KeyCode.E)) GearShiftRequest = 1;
                if (Input.GetKeyDown(KeyCode.Q)) GearShiftRequest = -1;
            }
        }
    }
}
