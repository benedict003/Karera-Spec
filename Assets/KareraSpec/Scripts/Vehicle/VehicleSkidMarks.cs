using UnityEngine;
using UnityEngine.Rendering;

namespace KareraSpec
{
    /// <summary>
    /// Pooled skid-mark quads laid on the ground while a tyre is sliding
    /// (lateral slip in a drift, or longitudinal slip from wheelspin/lockup).
    /// Segments fade out over ~7 s and the pool wraps around.
    /// </summary>
    public class VehicleSkidMarks : MonoBehaviour
    {
        public VehicleController controller;

        class Seg
        {
            public GameObject Go;
            public Material Mat;
            public float Age;
            public bool Active;
        }

        readonly System.Collections.Generic.List<Seg> _pool = new System.Collections.Generic.List<Seg>();
        int _next;
        bool _built;
        readonly Vector3[] _lastPos = new Vector3[4];
        readonly bool[] _hasLast = new bool[4];
        readonly float[] _distAcc = new float[4];

        void Awake()
        {
            if (controller == null) controller = GetComponent<VehicleController>();
        }

        void BuildPool()
        {
            var root = new GameObject("SkidMarks");
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard") ?? Shader.Find("Sprites/Default");
            var baseMat = new Material(shader)
            {
                color = new Color(0.05f, 0.05f, 0.05f, 0.6f),
                renderQueue = 3000,
            };
            if (baseMat.HasProperty("_BaseColor")) baseMat.SetColor("_BaseColor", new Color(0.05f, 0.05f, 0.05f, 0.6f));
            baseMat.SetFloat("_Mode", 3f); // Built-in Standard fade (no-op on URP Lit)
            baseMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            baseMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            baseMat.SetInt("_ZWrite", 0);
            baseMat.EnableKeyword("_ALPHABLEND_ON");
            if (baseMat.HasProperty("_Surface")) baseMat.SetFloat("_Surface", 1f); // URP transparent
            if (baseMat.HasProperty("_Blend")) baseMat.SetFloat("_Blend", 0f);
            baseMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            for (int i = 0; i < 200; i++)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = $"SkidSeg{i}";
                go.transform.SetParent(root.transform, false);
                var col = go.GetComponent<Collider>();
                if (col != null) Destroy(col);
                var mat = new Material(baseMat);
                go.GetComponent<MeshRenderer>().sharedMaterial = mat;
                go.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                go.SetActive(false);
                _pool.Add(new Seg { Go = go, Mat = mat, Age = 0f, Active = false });
            }
        }

        void PlaceSeg(Vector3 from, Vector3 to, Vector3 normal)
        {
            if (_pool.Count == 0) return;
            var seg = _pool[_next];
            _next = (_next + 1) % _pool.Count;
            Vector3 dir = to - from;
            dir.y = 0f;
            float len = dir.magnitude;
            if (len < 0.01f) return;
            dir.Normalize();
            seg.Go.transform.position = (from + to) * 0.5f + normal * 0.03f;
            seg.Go.transform.rotation = Quaternion.LookRotation(dir, normal);
            seg.Go.transform.localScale = new Vector3(0.30f, 0.02f, len + 0.30f);
            seg.Go.SetActive(true);
            seg.Active = true;
            seg.Age = 0f;
            var c = seg.Mat.color;
            c.a = 0.6f;
            seg.Mat.color = c;
        }

        void Update()
        {
            if (controller == null) controller = GetComponent<VehicleController>();
            if (controller == null || controller.wheels == null || controller.wheels.Length < 4) return;
            if (!_built) { BuildPool(); _built = true; }
            float dt = Time.deltaTime;

            foreach (var seg in _pool)
            {
                if (!seg.Active) continue;
                seg.Age += dt;
                if (seg.Age >= 7f)
                {
                    seg.Active = false;
                    seg.Go.SetActive(false);
                }
                else
                {
                    var c = seg.Mat.color;
                    c.a = Mathf.Clamp01(1f - seg.Age / 7f) * 0.6f;
                    seg.Mat.color = c;
                }
            }

            for (int i = 0; i < 4; i++)
            {
                var wc = controller.wheels[i];
                if (wc == null) continue;
                if (!wc.GetGroundHit(out var hit)) { _hasLast[i] = false; continue; }
                if (!_hasLast[i])
                {
                    _lastPos[i] = hit.point;
                    _hasLast[i] = true;
                    _distAcc[i] = 0f;
                    continue;
                }
                float d = Vector3.Distance(hit.point, _lastPos[i]);
                _distAcc[i] += d;
                float lat = Mathf.Abs(controller.WheelSidewaysSlip[i]);
                float lon = Mathf.Abs(controller.WheelForwardSlip[i]);
                bool slipping = lat > 0.10f || lon > 0.22f;
                if (_distAcc[i] > 0.7f)
                {
                    if (slipping && d > 0.01f) PlaceSeg(_lastPos[i], hit.point, hit.normal);
                    _lastPos[i] = hit.point;
                    _distAcc[i] = 0f;
                }
            }
        }
    }
}
