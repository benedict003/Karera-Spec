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
        }

        void OnGUI()
        {
            if (!showOverlay || controller == null) return;
            var f = Resources.Load<Font>("Fonts/Inter-Regular");
            Font prev = GUI.skin.font;
            if (f != null) GUI.skin.font = f;
            var style = new GUIStyle(GUI.skin.label) { fontSize = 14 };
            style.normal.textColor = Color.white;
            style.richText = false;
            GUI.Box(new Rect(10, 110, 450, 330), "");
            GUI.Label(new Rect(18, 118, 434, 314), controller.BuildTelemetryText(), style);
            GUI.skin.font = prev;
        }

        void OnDrawGizmosSelected()
        {
            if (controller == null || controller.wheels == null) return;
            for (int i = 0; i < controller.wheels.Length; i++)
            {
                var wc = controller.wheels[i];
                if (wc == null) continue;
                bool grounded = i < controller.WheelGrounded.Length && controller.WheelGrounded[i];
                Gizmos.color = grounded ? Color.green : Color.red;
                Gizmos.DrawLine(wc.transform.position, wc.transform.position - Vector3.up * (wc.suspensionDistance + wc.radius));
            }
        }
    }
}
