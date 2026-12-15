using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Traffic cone ("pylon") meshes extracted from the user's road+tool.obj:
    /// orange body + white reflective band, base-centred pivots. (The earlier
    /// picket/guardrail pieces were superseded by the railings-fbx.zip barrier
    /// pack in RailingBarrierFactory.)
    /// </summary>
    public static class RoadToolFactory
    {
        public static Mesh ConeMesh { get; private set; }
        public static Mesh ConeBandMesh { get; private set; }
        public static Vector3 ConeSize { get; private set; }

        static bool _tried;

        public static void Ensure()
        {
            if (_tried) return;
            _tried = true;
            ConeMesh = Load("roadtool-cone", out var cs);
            ConeSize = cs;
            ConeBandMesh = Load("roadtool-cone-band", out _);
            if (ConeMesh == null)
                Debug.LogWarning("RoadToolFactory: road-tool cone model missing");
            else
                Debug.Log($"RoadToolFactory: loaded road cone {ConeSize.x:0.00}x{ConeSize.y:0.00} band={(ConeBandMesh != null)}");
        }

        static Mesh Load(string name, out Vector3 size)
        {
            size = Vector3.zero;
            var prefab = Resources.Load<GameObject>("Models/Props/" + name);
            if (prefab == null) return null;
            var mf = prefab.GetComponentInChildren<MeshFilter>(true);
            if (mf == null || mf.sharedMesh == null) return null;
            var mesh = mf.sharedMesh;
            size = mesh.bounds.size;
            return mesh;
        }
    }
}
