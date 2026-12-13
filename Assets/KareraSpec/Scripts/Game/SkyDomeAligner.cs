using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Keeps the camera-parented sky dome world-aligned (position follows the
    /// camera, orientation does not). Runs late ([DefaultExecutionOrder(100)])
    /// so it always counters the FINAL camera rotation for the frame —
    /// including chase-cam shake — instead of lagging one frame behind.
    /// Attached to the dome itself by GameManager when the dome is created.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class SkyDomeAligner : MonoBehaviour
    {
        void LateUpdate()
        {
            GameManager.AlignSkyDome(transform);
        }
    }
}
