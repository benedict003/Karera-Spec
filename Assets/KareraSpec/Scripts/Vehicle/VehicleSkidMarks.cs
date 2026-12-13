using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Phase 7 skid marks: ONE dynamic mesh (2048 preallocated quads, single
    /// baked Skid.mat) instead of the old 200 cubes x 200 materials. Emission
    /// uses the same slip-intensity formula as VehicleSmoke, gated by surface
    /// (no marks on grass/mud, faint on dirt/gravel/wet), stepping every
    /// 0.4 m of contact travel; the emit anchor follows the contact point
    /// whenever not slipping so marks never stretch across gaps. Fade is
    /// per-vertex alpha over 7 s. Zero per-frame managed allocations: uploads
    /// pass the cached arrays, colours only on fade frames, verts only on
    /// emit frames. The root is destroyed in OnDestroy (old pool leaked).
    /// </summary>
    public class VehicleSkidMarks : MonoBehaviour
    {
        public VehicleController controller;

        const int Cap = 2048;
        const float StepM = 0.4f;
        const float FadeSec = 7f;
        const float MaxAlpha = 0.62f;

        GameObject _root;
        Mesh _mesh;
        Vector3[] _verts;
        Color32[] _colors;
        float[] _ages;
        float[] _baseAlpha;
        int _next;
        bool _built;
        bool _vertsDirty;
        bool _colorsDirty;

        readonly Vector3[] _lastPos = new Vector3[4];
        readonly Vector3[] _lastNormal = new Vector3[4];
        readonly bool[] _hasLast = new bool[4];

        void Awake()
        {
            if (controller == null) controller = GetComponent<VehicleController>();
        }

        void OnDestroy()
        {
            if (_root != null) Destroy(_root);
            if (_mesh != null) Destroy(_mesh);
        }

        void BuildMesh()
        {
            _verts = new Vector3[Cap * 4];
            _colors = new Color32[Cap * 4];
            _ages = new float[Cap];
            _baseAlpha = new float[Cap];
            for (int i = 0; i < Cap; i++) _ages[i] = -1f;
            var tris = new int[Cap * 6];
            for (int i = 0; i < Cap; i++)
            {
                int v = i * 4, t = i * 6;
                tris[t] = v; tris[t + 1] = v + 2; tris[t + 2] = v + 1;
                tris[t + 3] = v; tris[t + 4] = v + 3; tris[t + 5] = v + 2;
            }
            _mesh = new Mesh { name = "SkidMarks" };
            _mesh.MarkDynamic();
            _mesh.vertices = _verts;
            _mesh.colors32 = _colors;
            _mesh.triangles = tris;
            _mesh.bounds = new Bounds(Vector3.zero, new Vector3(4000f, 200f, 4000f));

            var mat = Resources.Load<Material>("Materials/Skid");
            if (mat == null)
            {
                mat = Resources.Load<Material>("Materials/Smoke");
                Debug.LogWarning("VehicleSkidMarks: Skid.mat missing, falling back to Smoke.mat");
            }

            _root = new GameObject("SkidMarks");
            _root.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var rend = _root.AddComponent<MeshRenderer>();
            rend.sharedMaterial = mat;
            rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            rend.receiveShadows = false;
            rend.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            rend.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        }

        static float SurfaceFactor(SurfaceType t)
        {
            switch (t)
            {
                case SurfaceType.WetAsphalt: return 0.6f;
                case SurfaceType.Gravel: return 0.35f;
                case SurfaceType.Dirt: return 0.35f;
                case SurfaceType.Grass: return 0f;
                case SurfaceType.Mud: return 0f;
                default: return 1f;
            }
        }

        void EmitQuad(Vector3 from, Vector3 fromNormal, Vector3 to, Vector3 toNormal, float alpha, Color32 tint)
        {
            Vector3 dir = to - from;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f) return;
            dir.Normalize();
            float halfW = controller != null ? controller.wheelRadiusM * 0.45f : 0.14f;
            Vector3 perp = Vector3.Cross(toNormal, dir);
            if (perp.sqrMagnitude < 1e-6f) perp = Vector3.Cross(Vector3.up, dir);
            perp.Normalize();

            int slot = _next;
            _next = (_next + 1) % Cap;
            int v = slot * 4;
            _verts[v] = from - perp * halfW + fromNormal * 0.02f;
            _verts[v + 1] = from + perp * halfW + fromNormal * 0.02f;
            _verts[v + 2] = to + perp * halfW + toNormal * 0.02f;
            _verts[v + 3] = to - perp * halfW + toNormal * 0.02f;
            for (int k = 0; k < 4; k++) _colors[v + k] = new Color32(tint.r, tint.g, tint.b, (byte)(alpha * 255f));
            _ages[slot] = 0f;
            _baseAlpha[slot] = alpha;
            _vertsDirty = true;
            _colorsDirty = true;
        }

        void Update()
        {
            if (controller == null) controller = GetComponent<VehicleController>();
            if (controller == null || controller.wheels == null || controller.wheels.Length < 4) return;
            if (!_built) { BuildMesh(); _built = true; }
            float dt = Time.deltaTime;

            // Fade pass over preallocated arrays (plain for, no allocs).
            for (int s = 0; s < Cap; s++)
            {
                if (_ages[s] < 0f) continue;
                _ages[s] += dt;
                int v = s * 4;
                if (_ages[s] >= FadeSec)
                {
                    _ages[s] = -1f;
                    for (int k = 0; k < 4; k++) _colors[v + k].a = 0;
                }
                else
                {
                    byte a = (byte)(_baseAlpha[s] * (1f - _ages[s] / FadeSec) * 255f);
                    for (int k = 0; k < 4; k++) _colors[v + k].a = a;
                }
                _colorsDirty = true;
            }

            for (int i = 0; i < 4; i++)
            {
                var wc = controller.wheels[i];
                if (wc == null) continue;
                if (!wc.GetGroundHit(out var hit)) { _hasLast[i] = false; continue; }

                float lat = Mathf.Abs(controller.WheelSidewaysSlip[i]);
                float lon = Mathf.Abs(controller.WheelForwardSlip[i]);
                float intensity = Mathf.Clamp01((lat - 0.07f) / 0.22f);
                if (lon > 0.18f) intensity = Mathf.Max(intensity, Mathf.Clamp01((lon - 0.18f) / 0.45f));
                var surf = controller.WheelSurfaces != null && i < controller.WheelSurfaces.Length
                    ? controller.WheelSurfaces[i] : SurfaceType.DryAsphalt;
                float effective = intensity * SurfaceFactor(surf);

                if (!_hasLast[i])
                {
                    _lastPos[i] = hit.point;
                    _lastNormal[i] = hit.normal;
                    _hasLast[i] = true;
                }
                else if (effective <= 0.02f)
                {
                    // Gripping (or no-mark surface): anchor follows the contact
                    // point so no mark ever stretches across a non-slip gap.
                    _lastPos[i] = hit.point;
                    _lastNormal[i] = hit.normal;
                }
                else
                {
                    // Slipping: anchor stays put until the step distance is
                    // reached (slow slides accumulate instead of starving),
                    // then advances to the current contact (fast slides emit
                    // short sequential quads instead of one growing quad).
                    float d = Vector3.Distance(hit.point, _lastPos[i]);
                    if (d >= StepM)
                    {
                        var tint = (surf == SurfaceType.Dirt || surf == SurfaceType.Gravel)
                            ? new Color32(255, 214, 170, 255) : new Color32(255, 255, 255, 255);
                        EmitQuad(_lastPos[i], _lastNormal[i], hit.point, hit.normal, effective * MaxAlpha, tint);
                        _lastPos[i] = hit.point;
                        _lastNormal[i] = hit.normal;
                    }
                }
            }

            if (_vertsDirty) { _mesh.vertices = _verts; _vertsDirty = false; }
            if (_colorsDirty) { _mesh.colors32 = _colors; _colorsDirty = false; }
        }
    }
}
