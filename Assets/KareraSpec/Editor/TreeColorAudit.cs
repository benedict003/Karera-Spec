using UnityEngine;

namespace KareraSpec.Editor
{
    // TEMP audit v11: PackTree instances near malico start (s<400) — variant mesh names.
    public static class TreeColorAudit
    {
        public static void Run()
        {
            GameData.Load();
            var def = GameData.TrackById("malico");
            var go = new GameObject("TB_coloraudit11");
            var tb = go.AddComponent<TrackBuilder>();
            tb.BuildTrack(def);
            var profile = tb.Profile;
            int shown = 0;
            foreach (var r in tb.Root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.gameObject.name != "PackTreePart") continue;
                var root = r.transform.parent;
                if (root == null) continue;
                var pos = root.position;
                // nearest centreline s (coarse)
                float best = float.MaxValue; float bs = 0f;
                for (float s = 0f; s < profile.Length; s += 10f)
                {
                    var c = profile.FrameAt(s).Position;
                    float dx = pos.x - c.x, dz = pos.z - c.z;
                    float d2 = dx * dx + dz * dz;
                    if (d2 < best) { best = d2; bs = s; }
                }
                if (bs > 450f) continue;
                var mf = r.GetComponent<MeshFilter>();
                string meshName = mf != null && mf.sharedMesh != null ? mf.sharedMesh.name : "?";
                var cols = mf != null && mf.sharedMesh != null ? mf.sharedMesh.colors : null;
                Color avg = Color.white;
                if (cols != null && cols.Length > 0)
                {
                    Color s2 = Color.black;
                    for (int i = 0; i < cols.Length; i += 13) s2 += cols[i];
                    avg = s2 / Mathf.CeilToInt(cols.Length / 13f);
                }
                Debug.Log($"PACKTREE s={bs:0} mesh={meshName} scaleY={root.localScale.y:F2} vtxAvg=({avg.r:F2},{avg.g:F2},{avg.b:F2}) vcols={(cols != null ? cols.Length : 0)} pos=({pos.x:F0},{pos.z:F0})");
                if (++shown >= 40) break;
            }
            Debug.Log($"PACKTREE shown={shown}");
            Object.DestroyImmediate(go);
        }
    }
}
