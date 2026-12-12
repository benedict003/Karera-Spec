using UnityEngine;

namespace KareraSpec
{
    /// <summary>Always-on FPS readout in the top-right corner (smoothed,
    /// unscaled time so it stays truthful while paused/slow-motion).</summary>
    public class FpsCounter : MonoBehaviour
    {
        float _fps = 60f;

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt > 0.0001f)
            {
                float inst = 1f / dt;
                float a = 1f - Mathf.Exp(-3f * dt);
                _fps = Mathf.Lerp(_fps, inst, a);
            }
        }

        void OnGUI()
        {
            var f = Resources.Load<Font>("Fonts/Inter-Regular");
            Font prev = GUI.skin.font;
            if (f != null) GUI.skin.font = f;
            var style = new GUIStyle(GUI.skin.label)
            {
                fontSize = 16,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.UpperRight,
            };
            var rect = new Rect(Screen.width - 172, 10, 160, 28);
            GUI.Box(rect, "");
            style.normal.textColor = Color.white;
            style.richText = false;
            GUI.Label(rect, $"{Mathf.RoundToInt(_fps)} FPS", style);
            GUI.skin.font = prev;
        }
    }
}
