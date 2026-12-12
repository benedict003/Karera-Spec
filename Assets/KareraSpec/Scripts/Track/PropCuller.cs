using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Distance culling for trees/rocks: far props (beyond fog-faded range)
    /// have their renderers and colliders disabled, re-enabled as the
    /// camera approaches (hysteresis prevents flicker at the boundary).
    /// Checks are sliced across frames so the whole set is re-evaluated
    /// roughly every 0.5 s. Far props are already heavily fogged, so
    /// hiding them is visually seamless; colliders are toggled together
    /// with renderers so there are never invisible collisions.
    /// </summary>
    public class PropCuller : MonoBehaviour
    {
        const float HideDist = 500f;
        const float ShowDist = 380f;

        readonly List<Renderer[]> _renderers = new List<Renderer[]>();
        readonly List<Collider[]> _colliders = new List<Collider[]>();
        readonly List<bool> _shown = new List<bool>();
        Camera _cam;
        int _cursor;

        public void Register(Transform root)
        {
            if (root == null) return;
            _renderers.Add(root.GetComponentsInChildren<Renderer>(true));
            _colliders.Add(root.GetComponentsInChildren<Collider>(true));
            _shown.Add(true);
            // Distance is measured to the root transform; store roots via
            // the renderer list owner by keeping a parallel transform list.
            _roots.Add(root);
        }

        readonly List<Transform> _roots = new List<Transform>();

        void LateUpdate()
        {
            if (_cam == null) _cam = Camera.main;
            if (_cam == null || _roots.Count == 0) return;
            int perFrame = Mathf.Max(1, _roots.Count / 40);
            Vector3 camPos = _cam.transform.position;
            for (int k = 0; k < perFrame; k++)
            {
                int i = _cursor % _roots.Count;
                _cursor++;
                var root = _roots[i];
                if (root == null) continue;
                float d = Vector3.Distance(camPos, root.position);
                bool wantShown = _shown[i] ? d < HideDist : d < ShowDist;
                if (wantShown == _shown[i]) continue;
                _shown[i] = wantShown;
                foreach (var r in _renderers[i]) if (r != null) r.enabled = wantShown;
                foreach (var c in _colliders[i]) if (c != null) c.enabled = wantShown;
            }
        }
    }
}
