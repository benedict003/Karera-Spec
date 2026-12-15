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
        // Fog runs 220-950 m. Hide beyond 520 m (fog ~41% there — distant
        // silhouettes like scenery-road houses stay visible from the playable
        // road), show within 380 m. Hysteresis prevents flicker at the boundary.
        const float HideDist = 520f;
        const float ShowDist = 380f;
        const float HideDistSq = HideDist * HideDist;
        const float ShowDistSq = ShowDist * ShowDist;

        readonly List<Renderer[]> _renderers = new List<Renderer[]>();
        readonly List<Collider[]> _colliders = new List<Collider[]>();
        readonly List<Behaviour[]> _behaviours = new List<Behaviour[]>();
        readonly List<bool> _shown = new List<bool>();
        readonly List<float> _hideSq = new List<float>();
        readonly List<float> _showSq = new List<float>();
        Camera _cam;
        int _cursor;

        public void Register(Transform root, float hideDist = HideDist, float showDist = ShowDist)
        {
            if (root == null) return;
            _renderers.Add(root.GetComponentsInChildren<Renderer>(true));
            _colliders.Add(root.GetComponentsInChildren<Collider>(true));
            // Also stop per-prop scripts (TreeFall/RockPush) while culled so
            // hundreds of hidden props cost no per-frame/physics callbacks.
            var behs = new List<Behaviour>();
            foreach (var b in root.GetComponentsInChildren<Behaviour>(true))
                if (b is TreeFall || b is RockPush) behs.Add(b);
            _behaviours.Add(behs.ToArray());
            _shown.Add(true);
            _hideSq.Add(hideDist * hideDist);
            _showSq.Add(showDist * showDist);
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
                float d2 = (root.position - camPos).sqrMagnitude;
                bool wantShown = _shown[i] ? d2 < _hideSq[i] : d2 < _showSq[i];
                if (wantShown == _shown[i]) continue;
                _shown[i] = wantShown;
                foreach (var r in _renderers[i]) if (r != null) r.enabled = wantShown;
                foreach (var c in _colliders[i]) if (c != null) c.enabled = wantShown;
                foreach (var b in _behaviours[i]) if (b != null) b.enabled = wantShown;
            }
        }
    }
}
