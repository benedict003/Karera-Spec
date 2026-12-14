using UnityEngine;

namespace KareraSpec
{
    /// <summary>Always-on FPS readout in the top-right corner (smoothed,
    /// unscaled time so it stays truthful while paused/slow-motion).
    /// Zero steady-state allocations: the font and style are cached once and
    /// the label string only changes 4x a second.</summary>
    public class FpsCounter : MonoBehaviour
    {
        float _fps = 60f;
        float _nextUpdate;
        string _label = "60 FPS";
        GUIStyle _style;

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt > 0.0001f)
            {
                float inst = 1f / dt;
                float a = 1f - Mathf.Exp(-3f * dt);
                _fps = Mathf.Lerp(_fps, inst, a);
            }
            // IMGUI text only changes 4x a second: rebuilding it every frame is
            // wasted CPU (and a string alloc per event).
            if (Time.unscaledTime >= _nextUpdate)
            {
                _nextUpdate = Time.unscaledTime + 0.25f;
                _label = Mathf.RoundToInt(_fps) + " FPS";
            }
        }

        void OnGUI()
        {
            // OnGUI runs for Layout and input events too - only Repaint draws.
            if (Event.current != null && Event.current.type != EventType.Repaint) return;
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 16,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.UpperRight,
                    richText = false,
                };
                var f = Resources.Load<Font>("Fonts/Inter-Regular");
                if (f != null) _style.font = f;
                _style.normal.textColor = Color.white;
            }
            var rect = new Rect(Screen.width - 172, 10, 160, 28);
            GUI.Box(rect, "");
            GUI.Label(rect, _label, _style);
        }
    }
}
