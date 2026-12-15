using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Distance LOD + visibility for one merged mountain-rock chunk.
    /// Near chunks draw every rock (including tiny scatter) and cast shadows.
    /// Far chunks swap to a lighter mesh that keeps the large boulders only
    /// (so distant mountains still show detailed big rocks) with shadows off,
    /// and stay visible out to the fog end instead of popping at mid distance.
    /// Distance is measured to the chunk's world bounds, not its centre, so
    /// touching a chunk edge always selects the full-detail mesh.
    /// </summary>
    public class RockChunkLod : MonoBehaviour
    {
        public Renderer nearRenderer;
        public Renderer farRenderer;
        public float nearDist = 260f;   // far -> near (hysteresis)
        public float farDist = 310f;    // near -> far
        public float showDist = 1950f;  // reappear inside this distance
        public float hideDist = 2150f;  // hide beyond this (fog is ~88% there)

        Camera _cam;
        bool _near = true;
        bool _visible = true;
        bool _init;
        float _nearSq, _farSq, _showSq, _hideSq;
        Bounds _nearBounds;
        bool _hasBounds;

        void Awake()
        {
            _nearSq = nearDist * nearDist;
            _farSq = farDist * farDist;
            _showSq = showDist * showDist;
            _hideSq = hideDist * hideDist;
        }

        void Start()
        {
            // Chunks never move: cache the full-detail world bounds once while
            // the near renderer is enabled (disabled-renderer bounds are not
            // guaranteed to be valid across frames).
            if (nearRenderer != null)
            {
                _nearBounds = nearRenderer.bounds;
                _hasBounds = true;
            }
        }

        void LateUpdate()
        {
            if (_cam == null) _cam = Camera.main;
            if (_cam == null || nearRenderer == null || !_hasBounds) return;
            Vector3 camPos = _cam.transform.position;
            Vector3 cp = _nearBounds.ClosestPoint(camPos);
            float d2 = (cp - camPos).sqrMagnitude;
            if (!_init)
            {
                _init = true;
                _visible = true;
                _near = d2 < _farSq;
            }
            else
            {
                if (_visible)
                {
                    if (d2 > _hideSq) _visible = false;
                }
                else if (d2 < _showSq) _visible = true;
                if (_near)
                {
                    if (d2 > _farSq) _near = false;
                }
                else if (d2 < _nearSq) _near = true;
            }
            // When farRenderer is null the object is near-detail only: beyond
            // farDist it is hidden entirely (far = low quality / culled).
            bool nearOn = _visible && _near;
            bool farOn = _visible && !_near && farRenderer != null;
            if (nearRenderer.enabled != nearOn) nearRenderer.enabled = nearOn;
            if (farRenderer != null && farRenderer.enabled != farOn) farRenderer.enabled = farOn;
        }
    }
}
