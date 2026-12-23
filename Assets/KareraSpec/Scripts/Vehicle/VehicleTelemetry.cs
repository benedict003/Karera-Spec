using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Optional debug overlay (Tab toggles) + editor Gizmos for wheel contact.
    /// Data comes from VehicleController's per-wheel telemetry arrays.
    /// </summary>
    public class VehicleTelemetry : MonoBehaviour
    {
        public VehicleController controller;
        public bool showOverlay;

        static bool s_overlayVisible; // persists across car rebuilds (restart/garage)
        float _simLogTimer;

        void Awake()
        {
            if (controller == null) controller = GetComponent<VehicleController>();
            showOverlay = s_overlayVisible;
        }

        void Update()
        {
            if (Input.GetKeyDown(KeyCode.Tab))
            {
                showOverlay = !showOverlay;
                s_overlayVisible = showOverlay;
            }
            // Validation logging (only while overlay is on): 4 Hz CSV-ish lines
            // for 0-100 / braking-distance / slip analysis from Player.log.
            if (showOverlay && controller != null)
            {
                _simLogTimer += Time.deltaTime;
                if (_simLogTimer >= 0.25f)
                {
                    _simLogTimer = 0f;
                    var c = controller;
                    Debug.Log($"SIMLOG t={Time.time:F2} kmh={c.SpeedKmh:F1} rpm={c.EngineRpmLive:F0} gear={c.GearIndex} thr={c.ThrottleInput:F2} slipF={(c.WheelForwardSlip[0] + c.WheelForwardSlip[1]) * 0.5f:F2} slipR={(c.WheelForwardSlip[2] + c.WheelForwardSlip[3]) * 0.5f:F2} latF={(c.WheelSidewaysSlip[0] + c.WheelSidewaysSlip[1]) * 0.5f:F2} latR={(c.WheelSidewaysSlip[2] + c.WheelSidewaysSlip[3]) * 0.5f:F2} fzF={(c.WheelLoadN[0] + c.WheelLoadN[1]) * 0.5f:F0} fzR={(c.WheelLoadN[2] + c.WheelLoadN[3]) * 0.5f:F0} pos=({c.transform.position.x:F1},{c.transform.position.z:F1})");
                }
            }
        }

        static Font s_font;
        static bool s_fontTried;

        void OnGUI()
        {
            if (!showOverlay || controller == null) return;
            if (!s_fontTried) { s_fontTried = true; s_font = Resources.Load<Font>("Fonts/Inter-Regular"); }
            Font prev = GUI.skin.font;
            if (s_font != null) GUI.skin.font = s_font;
            // Phase 8: sit BELOW the TopLeft lap/position panel (y 24..150 at
            // 1080p reference) instead of overlapping it, and scale with the
            // actual screen height so small windows stay readable.
            float sc = Mathf.Clamp(Screen.height / 1080f, 0.6f, 1.15f);
            var style = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(11, Mathf.RoundToInt(14 * sc)) };
            style.normal.textColor = Color.white;
            style.richText = false;
            GUI.Box(new Rect(10 * sc, 160 * sc, 450 * sc, 300 * sc), "");
            GUI.Label(new Rect(18 * sc, 168 * sc, 434 * sc, 284 * sc), controller.BuildTelemetryText(), style);
            GUI.skin.font = prev;
        }

        void OnDrawGizmosSelected()
        {
            if (controller == null || controller.WheelContactPoint == null) return;
            for (int i = 0; i < 4; i++)
            {
                bool grounded = i < controller.WheelGrounded.Length && controller.WheelGrounded[i];
                Gizmos.color = grounded ? Color.green : Color.red;
                Vector3 p = controller.WheelContactPoint[i];
                Vector3 n = controller.WheelContactNormal[i].sqrMagnitude > 0.01f ? controller.WheelContactNormal[i] : Vector3.up;
                Gizmos.DrawLine(p, p + n * (grounded ? 0.4f : -0.4f));
                Gizmos.DrawWireSphere(p, 0.08f);
            }
        }
    }
}
