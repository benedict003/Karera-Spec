using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace KareraSpec
{
    public class BuiltCar
    {
        public GameObject Root;
        public GameObject VisualRoot;
        public VehicleController Controller;
        public Transform[] SteerPivots;
        public Transform[] SpinPivots;
        public Transform[] ExhaustTips;
        public Vector3[] WheelPositions;
        public float WheelRadius = 0.32f;
        public Vector3 BodyColliderSize = new Vector3(1.8f, 0.5f, 4.4f);
        public Vector3 BodyColliderCenter = new Vector3(0f, 0.58f, 0f);
        public readonly List<Material> Materials = new List<Material>();

        public void SetWheelVisual(int i, float steerDeg, float spinDeg)
        {
            if (SteerPivots != null && i < SteerPivots.Length && SteerPivots[i] != null)
                SteerPivots[i].localRotation = Quaternion.Euler(0f, steerDeg, 0f);
            if (SpinPivots != null && i < SpinPivots.Length && SpinPivots[i] != null)
                SpinPivots[i].localRotation = Quaternion.Euler(spinDeg, 0f, 0f);
        }

        public void Dispose()
        {
            if (Root != null) Object.Destroy(Root);
            foreach (var m in Materials) if (m != null) Object.Destroy(m);
            Materials.Clear();
        }
    }

    /// <summary>
    /// Builds a drivable (or visual-only) car for any catalogue def:
    /// detailed FBX models for every car that ships one at
    /// Resources/Models/&lt;id&gt;.fbx (converted from the web packs with
    /// Tools/import_car_obj.py — separate named wheel nodes become steer/spin
    /// pivots), procedural clay cars for all the others.
    /// Wheel order: 0 FL, 1 FR, 2 RL, 3 RR. Built at the origin, ground at y=0,
    /// facing +Z; callers position/rotate the root.
    /// </summary>
    public static class CarVisualFactory
    {
        // Real-world overall lengths (m): AE86 Sprinter Trueno 4,210 mm;
        // Civic Type R (FK8) 4,557 mm. Add the real length here for every newly
        // imported car model (CarVisualFactory scales the model to it; defs
        // without an entry keep the model's own length).
        static readonly Dictionary<string, float> TargetLengths = new Dictionary<string, float>
        {
            { "trueno", 4.21f }, { "civic", 4.56f }, { "impreza22b", 4.39f }, { "wrxsti", 4.675f },
            { "gtr35", 4.71f }, { "rx7fc", 4.3f }, { "rx7", 4.3f }, { "challenger", 5.03f },
            { "lancer", 4.50f },
        };

        // Wheel layout profile per model car (see Docs/AgentsCookbook.md
        // "Wheel layout profiles"). Track = lateral multiplier on the authored
        // wheel centres, Width = tyre width multiplier (across the wheel),
        // Diam = tyre diameter multiplier, Inset = gap between the fitted tyre
        // outer face and the body max |x| at wheel height. Profiled cars are
        // authored with a flush track, so Track stays 1; the shrink/inset
        // values are tuned per model against its arches (Civic and GT-R R35
        // keep almost full-size wheels, the Forza/OBJ packs shrink more).
        public struct WheelProfile
        {
            public float Track;
            public float Width;
            public float Diam;
            public float Inset;
        }
        static readonly WheelProfile DefaultWheelProfile = new WheelProfile { Track = 1f, Width = 0.80f, Diam = 0.88f, Inset = 0.06f };
        static readonly Dictionary<string, WheelProfile> WheelProfiles = new Dictionary<string, WheelProfile>
        {
            // id       Track  Width  Diam   Inset
            // Fujiwara's Hachiroku pack: wheels are authored flush in the flared
            // arches, so keep them full size (raw outer 0.778 vs body 0.809).
            { "trueno",    new WheelProfile { Track = 1f, Width = 1.00f, Diam = 1.00f, Inset = 0.02f } },
            // Honda Civic Type R FK8 OBJ: flush wheels (raw outer 0.936 vs body 0.952 in band).
            { "civic",     new WheelProfile { Track = 1f, Width = 0.88f, Diam = 0.98f, Inset = 0.03f } },
            { "impreza22b",new WheelProfile { Track = 1f, Width = 0.80f, Diam = 0.88f, Inset = 0.06f } },
            { "wrxsti",    new WheelProfile { Track = 1f, Width = 0.80f, Diam = 0.88f, Inset = 0.06f } },
            { "gtr35",     new WheelProfile { Track = 1f, Width = 0.90f, Diam = 0.96f, Inset = 0.03f } },
            { "rx7fc",     new WheelProfile { Track = 1f, Width = 0.90f, Diam = 0.96f, Inset = 0.03f } },
            // Sketchfab RX-7 FD GLB: flush wheels (raw outer 0.882 vs body 0.901 in band).
            { "rx7",       new WheelProfile { Track = 1f, Width = 0.90f, Diam = 0.96f, Inset = 0.03f } },
            // Dodge Challenger OBJ (Touareg wheel meshes): raw centre 0.817, half width
            // 0.135, radius 0.362, outer 0.952 vs body 0.965 in the wheel band.
            { "challenger",new WheelProfile { Track = 1f, Width = 0.90f, Diam = 0.96f, Inset = 0.03f } },
            // Mitsubishi Lancer Evolution X OBJ: flush wheels (raw centre 0.735 front /
            // 0.752 rear, half width 0.155, radius 0.339, outer 0.891/0.907 vs body
            // 0.912 in the wheel band).
            { "lancer",    new WheelProfile { Track = 1f, Width = 0.90f, Diam = 0.98f, Inset = 0.03f } },
        };

        // Real-world dimensions (m) for the procedural cars:
        // length, width, height, wheelbase, tyre outer radius.
        // Sources: manufacturer overall dimensions for the named models
        // (Silvia S13, Impreza WRX GD, BMW M3 E30, Mustang GT S550, RX-7 FD,
        // Supra MK4, Sport quattro, 911 Carrera 991, GT-R R35); the generic
        // catalogue cars use their archetype's typical dimensions.
        static readonly Dictionary<string, (float L, float W, float H, float WB, float R)> RealDims =
            new Dictionary<string, (float, float, float, float, float)>
        {
            { "coupe",     (4.45f, 1.83f, 1.37f, 2.68f, 0.32f) },
            { "eco",       (4.10f, 1.75f, 1.48f, 2.55f, 0.30f) },
            { "speedster", (3.96f, 1.74f, 1.25f, 2.32f, 0.31f) },
            { "silvia",    (4.30f, 1.69f, 1.30f, 2.48f, 0.31f) },
            { "turbo",     (4.35f, 1.80f, 1.35f, 2.60f, 0.32f) },
            { "wrx",       (4.42f, 1.73f, 1.44f, 2.53f, 0.33f) },
            { "m3",        (4.34f, 1.68f, 1.37f, 2.56f, 0.32f) },
            { "mustang",   (4.78f, 1.92f, 1.39f, 2.72f, 0.35f) },
            { "rx7",       (4.30f, 1.75f, 1.24f, 2.43f, 0.32f) },
            { "supra",     (4.52f, 1.81f, 1.27f, 2.58f, 0.33f) },
            { "quattro",   (4.08f, 1.80f, 1.34f, 2.52f, 0.33f) },
            { "porsche",   (4.49f, 1.85f, 1.30f, 2.45f, 0.33f) },
            { "gtr",       (4.72f, 1.90f, 1.37f, 2.78f, 0.36f) },
        };

        public static BuiltCar Build(CarDef def, string paintHex, bool drivable, Tuning tuning)
        {
            var built = new BuiltCar();
            var root = new GameObject($"Car_{def.id}");
            built.Root = root;
            // Visual container under the physics root: impact jiggle offsets this
            // without touching physics/collider transforms.
            var visualRoot = new GameObject("VisualRoot");
            visualRoot.transform.SetParent(root.transform, false);
            built.VisualRoot = visualRoot;
            Color paint = !string.IsNullOrEmpty(paintHex) ? GameData.Hex(paintHex, def.BodyColor()) : def.BodyColor();

            // Reusable model pipeline: any catalogue car can ship a real model at
            // Resources/Models/<id>.fbx (converted with Tools/import_car_obj.py,
            // sources archived under Models/sources/) and it is picked up with no
            // code changes; defs without a model fall back to the procedural
            // clay builder below.
            GameObject prefab = Resources.Load<GameObject>($"Models/{def.id}");
            if (prefab != null) BuildFromModel(visualRoot, prefab, def, paint, built);
            else BuildProcedural(visualRoot, def, paint, built);

            // Real factory dimensions at 0.85 (15% smaller than 1:1, per the
            // player request): roads are drawn at real OSM widths
            // (ROAD_WIDTH_SCALE = 1.0 in convert_fullmap.js). CarScale stays
            // the single alignment hook for visual rig / wheel rig / collider /
            // physics worldScale (L^3 mass, L^2 springs, L^4 torque; the HUD
            // divides world speed by worldScale so the dash reads full-size
            // numbers).
            const float CarScale = 0.85f;
            visualRoot.transform.localScale *= CarScale;
            if (built.WheelPositions != null)
                for (int i = 0; i < built.WheelPositions.Length; i++) built.WheelPositions[i] *= CarScale;
            built.WheelRadius *= CarScale;
            built.BodyColliderSize *= CarScale;
            built.BodyColliderCenter *= CarScale;

            // Strip every visual collider (WheelColliders are added below and kept).
            foreach (var c in root.GetComponentsInChildren<Collider>(true))
                if (!(c is WheelCollider)) Object.Destroy(c);

            if (drivable)
            {
                // Chassis box collider: real body collisions (trees, rocks, poles).
                // WheelColliders alone don't collide with the world as a body.
                var bodyCol = root.AddComponent<BoxCollider>();
                bodyCol.size = built.BodyColliderSize;
                bodyCol.center = built.BodyColliderCenter;
                // Low-friction body so a road lip or kerb slides under the
                // bumper instead of grabbing it (the default 0.6 friction made
                // junction steps feel like a wall).
                bodyCol.sharedMaterial = new PhysicsMaterial("CarBodySlide")
                {
                    dynamicFriction = 0.1f,
                    staticFriction = 0.1f,
                    frictionCombine = PhysicsMaterialCombine.Minimum,
                    bounciness = 0f,
                    bounceCombine = PhysicsMaterialCombine.Minimum,
                };
                // No WheelColliders: VehicleSimBody runs raycast suspension and
                // tire forces on the Rigidbody (one script per subsystem).
                var ctrl = root.AddComponent<VehicleController>();
                ctrl.steerPivots = built.SteerPivots;
                ctrl.spinPivots = built.SpinPivots;
                ctrl.exhaustTips = built.ExhaustTips;
                ctrl.wheelRadiusM = built.WheelRadius;
                ctrl.visualRoot = built.VisualRoot != null ? built.VisualRoot.transform : null;
                // Physics follows the visual size: the controller scales mass
                // (L^3), speed limits (L), spring rates (L^2) and powertrain
                // torque (L^4) from this single value (see worldScale docs).
                ctrl.worldScale = CarScale;
                ctrl.ApplyDef(def, tuning ?? new Tuning());
                ctrl.ConfigureWheels();
                built.Controller = ctrl;
            }
            return built;
        }

        static void MakePivots(GameObject root, Vector3[] positions, BuiltCar built)
        {
            built.WheelPositions = positions;
            built.SteerPivots = new Transform[4];
            built.SpinPivots = new Transform[4];
            for (int i = 0; i < 4; i++)
            {
                var steer = new GameObject($"SteerPivot{i}");
                steer.transform.SetParent(root.transform, false);
                steer.transform.localPosition = positions[i];
                var spin = new GameObject($"SpinPivot{i}");
                spin.transform.SetParent(steer.transform, false);
                built.SteerPivots[i] = steer.transform;
                built.SpinPivots[i] = spin.transform;
            }
        }

        static bool IsWheelTransform(Transform t)
        {
            for (Transform c = t; c != null; c = c.parent)
                if (c.name.Contains("Wheel")) return true;
            return false;
        }

        static Bounds BoundsOf(IEnumerable<Renderer> renderers)
        {
            var b = new Bounds();
            bool any = false;
            foreach (var r in renderers)
            {
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            return any ? b : new Bounds(Vector3.zero, Vector3.one);
        }

        static void BuildFromModel(GameObject root, GameObject prefab, CarDef def, Color paint, BuiltCar built)
        {
            var model = Object.Instantiate(prefab);
            model.name = "Model";
            model.transform.SetParent(root.transform, false);

            var allTransforms = model.GetComponentsInChildren<Transform>(true);
            var wheelNodes = allTransforms.Where(t => t.name.Contains("Wheel") && t.GetComponent<Renderer>() != null).ToList();
            var bodyRenderers = model.GetComponentsInChildren<Renderer>(true).Where(r => !IsWheelTransform(r.transform)).ToList();

            // Orient by the NAMED front wheels (robust to whatever axis the FBX importer chose):
            // rotate the model so the FL/FR axle points along +Z.
            var frontNode = wheelNodes.FirstOrDefault(t => t.name.Contains("_FL") || t.name.EndsWith("FL"));
            var rearNode = wheelNodes.FirstOrDefault(t => t.name.Contains("_RL") || t.name.EndsWith("RL"));
            if (frontNode != null && rearNode != null)
            {
                Vector3 facing = frontNode.position - rearNode.position;
                facing.y = 0f;
                if (facing.sqrMagnitude > 0.0001f)
                {
                    float yawDeg = -Mathf.Atan2(facing.x, facing.z) * Mathf.Rad2Deg;
                    model.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);
                }
            }

            // Recenter (body centre XZ -> 0; overall min Y incl. wheels -> 0 so tyres touch the ground),
            // then scale to catalogue length, then recenter again.
            var allRenderers = model.GetComponentsInChildren<Renderer>(true).ToList();
            void Recenter()
            {
                var bb = BoundsOf(bodyRenderers);
                var ba = BoundsOf(allRenderers);
                model.transform.position += new Vector3(-bb.center.x, -ba.min.y, -bb.center.z);
            }
            Recenter();
            var bounds = BoundsOf(bodyRenderers);
            float target = TargetLengths.TryGetValue(def.id, out var tl) ? tl : Mathf.Max(bounds.size.x, bounds.size.z);
            float len = Mathf.Max(bounds.size.z, 0.01f);
            float s = target / len;
            if (Mathf.Abs(s - 1f) > 0.001f) model.transform.localScale = Vector3.one * s;
            Recenter();
            var finalBounds = BoundsOf(bodyRenderers);
            built.BodyColliderSize = new Vector3(finalBounds.size.x * 0.92f, 0.4f, finalBounds.size.z * 0.94f);
            // Bottom at 0.45 m: above the kerb/junction-lip band the wheel and
            // bump stop can absorb, so the bumper does not act as a wall.
            built.BodyColliderCenter = new Vector3(0f, 0.65f, 0f);

            // Paint: replace Paint_* material slots on body renderers (two-tone models keep their dark paint;
            // dominant light paint follows the custom colour).
            var paintMat = MatUtil.CreatePaint(paint);
            paintMat.name = "CustomPaint";
            built.Materials.Add(paintMat);
            foreach (var r in bodyRenderers)
            {
                var mats = r.sharedMaterials;
                bool changed = false;
                for (int j = 0; j < mats.Length; j++)
                {
                    var m = mats[j];
                    if (m != null && m.name.Contains("Paint")) { mats[j] = paintMat; changed = true; }
                }
                if (changed) r.sharedMaterials = mats;
            }

            // Stock exhaust anchor on the LEFT rear, matching the models' own
            // baked exhaust tip (visible under the rear bumper): smoke only —
            // no added pipe mesh and no flame. The FBX exports no exhaust node,
            // so the anchor is derived from final bounds (left rear corner).
            {
                float rearZ = finalBounds.center.z - finalBounds.size.z * 0.5f - 0.06f;
                float tipX = finalBounds.size.x * 0.28f;
                var anchor = new GameObject("ExhaustTip");
                anchor.transform.SetParent(root.transform, false);
                anchor.transform.localPosition = new Vector3(-tipX, 0.28f, rearZ);
                built.ExhaustTips = new[] { anchor.transform };
            }

            // Phase 5: FBX glass/tyre slots keep their imported shared
            // materials (often dull flat). Clone-and-tune those slots only:
            // glass becomes dark mirror (metallic, high smoothness), tyres
            // stay rough. Clones are registered in built.Materials so
            // Dispose() frees them; the prefab assets are never mutated.
            {
                var clones = new Dictionary<Material, Material>();
                Material TunedClone(Material orig, bool glass, bool rim = false)
                {
                    if (clones.TryGetValue(orig, out var c)) return c;
                    c = new Material(orig) { name = orig.name + (rim ? "_RimTuned" : glass ? "_GlassTuned" : "_TyreTuned") };
                    if (c.HasProperty("_Metallic")) c.SetFloat("_Metallic", rim ? 0.85f : glass ? 0.9f : 0f);
                    if (c.HasProperty("_Smoothness")) c.SetFloat("_Smoothness", rim ? 0.55f : glass ? 0.95f : 0.3f);
                    if (c.HasProperty("_Glossiness")) c.SetFloat("_Glossiness", rim ? 0.55f : glass ? 0.95f : 0.3f);
                    // The AE86 zip model's windows use the opaque "tint" slot;
                    // turn it into real see-through URP glass.
                    if (glass && orig.name.ToLowerInvariant().StartsWith("tint"))
                    {
                        var gc = new Color(0.66f, 0.74f, 0.82f, 0.15f);
                        if (c.HasProperty("_BaseColor")) c.SetColor("_BaseColor", gc); else c.color = gc;
                        if (c.HasProperty("_Surface")) c.SetFloat("_Surface", 1f);
                        if (c.HasProperty("_Blend")) c.SetFloat("_Blend", 0f);
                        if (c.HasProperty("_SrcBlend")) c.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                        if (c.HasProperty("_DstBlend")) c.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                        if (c.HasProperty("_ZWrite")) c.SetFloat("_ZWrite", 0f);
                        c.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                        c.SetOverrideTag("RenderType", "Transparent");
                        c.renderQueue = 3000;
                    }
                    clones[orig] = c;
                    built.Materials.Add(c);
                    return c;
                }
                foreach (var r in allRenderers)
                {
                    var mats = r.sharedMaterials;
                    bool changed = false;
                    for (int j = 0; j < mats.Length; j++)
                    {
                        var m = mats[j];
                        if (m == null) continue;
                        string ln = m.name.ToLowerInvariant();
                        bool isGlass = ln.Contains("glass") || ln.Contains("window") || ln.StartsWith("tint");
                        bool isTyre = ln.Contains("tyre") || ln.Contains("tire");
                        bool isRim = ln.Contains("wheel_rim");
                        if (isRim) { mats[j] = TunedClone(m, false, true); changed = true; }
                        else if (isGlass && !ln.Contains("paint")) { mats[j] = TunedClone(m, true); changed = true; }
                        else if (isTyre) { mats[j] = TunedClone(m, false); changed = true; }
                    }
                    if (changed) r.sharedMaterials = mats;
                }
            }

            // Rear tail-light cluster: the Trueno's rear lamp lenses use
            // AE86.Taillight / AE86.Brakelight slots (Fujiwara's Hachiroku
            // pack). Rebuild both slots as one solid red lens so the back
            // lights read red in every lighting condition.
            if (def.id == "trueno")
            {
                var tailMat = MatUtil.Create(new Color(0.78f, 0.04f, 0.04f), 0f, 0.55f);
                tailMat.name = "TailLightRed";
                if (tailMat.HasProperty("_EmissionColor"))
                {
                    tailMat.EnableKeyword("_EMISSION");
                    tailMat.SetColor("_EmissionColor", new Color(0.35f, 0.012f, 0.012f));
                }
                built.Materials.Add(tailMat);
                foreach (var r in allRenderers)
                {
                    var mats = r.sharedMaterials;
                    bool changed = false;
                    for (int j = 0; j < mats.Length; j++)
                    {
                        var m = mats[j];
                        if (m == null) continue;
                        // Fujiwara's Hachiroku rear lamp slots.
                        if (m.name == "AE86.Taillight" || m.name == "AE86.Brakelight") { mats[j] = tailMat; changed = true; }
                    }
                    if (changed) r.sharedMaterials = mats;
                }
            }

            // Wheel corners from the normalized model positions. Detailed wheels have
            // several sub-meshes (tyre/rim/disc) sharing one centre — cluster by
            // proximity first, then order the (four) wheel groups.
            var wheelData = wheelNodes.Select(t => new { Node = t, Pos = root.transform.InverseTransformPoint(t.position) }).ToList();
            var clusters = new List<List<Transform>>();
            var clusterCentres = new List<Vector3>();
            foreach (var wd in wheelData)
            {
                int found = -1;
                for (int c = 0; c < clusters.Count; c++)
                    if (Vector3.Distance(clusterCentres[c], wd.Pos) < 0.30f) { found = c; break; }
                if (found < 0)
                {
                    found = clusters.Count;
                    clusters.Add(new List<Transform>());
                    clusterCentres.Add(wd.Pos);
                }
                clusters[found].Add(wd.Node);
            }
            var groups = clusters.Select((nodes, idx) => new { Nodes = nodes, Pos = clusterCentres[idx] }).ToList();
            var front = groups.OrderByDescending(w => w.Pos.z).Take(2).ToList();
            var rear = groups.Except(front).ToList();
            var ordered = new[]
            {
                front.OrderBy(w => w.Pos.x).First(),  // FL (left = -X facing +Z)
                front.OrderByDescending(w => w.Pos.x).First(), // FR
                rear.OrderBy(w => w.Pos.x).First(),   // RL
                rear.OrderByDescending(w => w.Pos.x).First(),  // RR
            };
            var positions = ordered.Select(w => w.Pos).ToArray();

            // Per-car wheel layout profile (Track/Width/Diam/Inset). Track is
            // 1 for every profiled model (all are authored with a flush track),
            // so the wheels keep their authored lateral positions in the arches.
            WheelProfile wheelProfile = WheelProfiles.TryGetValue(def.id, out var wp) ? wp : DefaultWheelProfile;
            float trackWiden = wheelProfile.Track;
            if (Mathf.Abs(trackWiden - 1f) > 0.001f)
            {
                for (int i = 0; i < positions.Length; i++) positions[i].x *= trackWiden;
                for (int i = 0; i < 4; i++)
                    foreach (var node in ordered[i].Nodes)
                        node.position = new Vector3(node.position.x * trackWiden, node.position.y, node.position.z);
            }

            // Wheel radius from the visual wheels' bounds (largest sub-mesh per wheel = the tyre).
            float rSum = 0f; int rCount = 0;
            foreach (var g in ordered)
            {
                float gMax = 0f;
                foreach (var node in g.Nodes)
                {
                    var rend = node.GetComponent<Renderer>();
                    if (rend != null) gMax = Mathf.Max(gMax, Mathf.Max(rend.bounds.size.y, rend.bounds.size.z) * 0.5f);
                }
                if (gMax > 0f) { rSum += gMax; rCount++; }
            }
            built.WheelRadius = rCount > 0 ? Mathf.Clamp(rSum / rCount, 0.26f, 0.37f) : 0.32f;

            MakePivots(root, positions, built);
            for (int i = 0; i < 4; i++)
                foreach (var node in ordered[i].Nodes)
                    node.SetParent(built.SpinPivots[i], true);

            // Centre each wheel group's geometry on its spin axis (perpendicular axes
            // only; lateral track offset kept). Off-centre geometry orbits while
            // spinning — visible as a turned-wheel wobble, worst on the steered fronts.
            for (int i = 0; i < 4; i++)
            {
                var pivot = built.SpinPivots[i];
                var groupBounds = new Bounds();
                bool hasBounds = false;
                foreach (var node in ordered[i].Nodes)
                {
                    var rend = node.GetComponent<Renderer>();
                    if (rend == null) continue;
                    if (!hasBounds) { groupBounds = rend.bounds; hasBounds = true; }
                    else groupBounds.Encapsulate(rend.bounds);
                }
                if (!hasBounds) continue;
                Vector3 centreLocal = pivot.InverseTransformPoint(groupBounds.center);
                var delta = new Vector3(0f, centreLocal.y, centreLocal.z);
                if (delta.sqrMagnitude < 0.0001f) continue;
                foreach (var node in ordered[i].Nodes)
                    node.localPosition -= delta;
            }

            // Fit the imported wheels to the body with the car's wheel layout
            // profile. The model's tyres are as wide as the widest body point
            // and the body narrows behind the wheel, so from the chase camera
            // the tyres read as separate drums bolted on beside the
            // fender/bumper corner. Shrink each wheel about its spin centre
            // (width x WheelProfile.Width, diameter x WheelProfile.Diam) and
            // pull it inboard until the tyre's outer face sits WheelProfile.Inset
            // inside the body line at wheel height. The wheel centre drops by
            // the same radius change so the tyre still touches the ground, and
            // WheelRadius follows so physics matches the visual wheel.
            {
                float wheelWidthScale = wheelProfile.Width;   // across the tyre
                float wheelDiamScale = wheelProfile.Diam;     // tyre diameter
                float wheelInset = wheelProfile.Inset;        // outer face inside body max |x|
                var centreX = new float[4];
                var outerX = new float[4];
                float yMin = float.MaxValue, yMax = float.MinValue;
                for (int i = 0; i < 4; i++)
                {
                    var gb = new Bounds();
                    bool has = false;
                    foreach (var node in ordered[i].Nodes)
                    {
                        var rend = node.GetComponent<Renderer>();
                        if (rend == null) continue;
                        if (!has) { gb = rend.bounds; has = true; }
                        else gb.Encapsulate(rend.bounds);
                    }
                    if (!has) continue;
                    Vector3 c = root.transform.InverseTransformPoint(gb.center);
                    centreX[i] = c.x;
                    // Root sits at the origin, unscaled: world extents == root-local extents.
                    outerX[i] = Mathf.Abs(c.x) + gb.extents.x;
                    yMin = Mathf.Min(yMin, gb.min.y);
                    yMax = Mathf.Max(yMax, gb.max.y);
                }
                float bodyHalf = BodyHalfWidthBetween(bodyRenderers, yMin, yMax);
                if (bodyHalf > 0.01f)
                {
                    for (int i = 0; i < 4; i++)
                    {
                        var steer = built.SteerPivots[i];
                        if (steer == null) continue;
                        steer.localScale = new Vector3(wheelWidthScale, wheelDiamScale, wheelDiamScale);
                        float halfW = outerX[i] - Mathf.Abs(centreX[i]);
                        float newOuter = Mathf.Abs(centreX[i]) + halfW * wheelWidthScale;
                        float shift = Mathf.Min(0f, (bodyHalf - wheelInset) - newOuter); // inboard only
                        float sign = centreX[i] >= 0f ? 1f : -1f;
                        Vector3 p = steer.localPosition;
                        p.x += sign * shift;
                        p.y *= wheelDiamScale; // centre = new radius above ground (y = 0)
                        steer.localPosition = p;
                        built.WheelPositions[i] = p;
                    }
                    built.WheelRadius *= wheelDiamScale;
                }
            }
        }

        // Largest |x| of the body meshes inside a height band (world space).
        // Mirrors and the roof are above the wheel band, so they do not count.
        static float BodyHalfWidthBetween(List<Renderer> bodyRenderers, float yMin, float yMax)
        {
            float max = 0f;
            foreach (var r in bodyRenderers)
            {
                var mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var verts = mf.sharedMesh.vertices;
                var mtx = r.transform.localToWorldMatrix;
                for (int i = 0; i < verts.Length; i++)
                {
                    Vector3 w = mtx.MultiplyPoint3x4(verts[i]);
                    if (w.y < yMin || w.y > yMax) continue;
                    float ax = Mathf.Abs(w.x);
                    if (ax > max) max = ax;
                }
            }
            return max;
        }

        static GameObject Box(GameObject parent, string name, Vector3 size, Vector3 pos, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent.transform, false);
            go.transform.position = pos;
            go.transform.localScale = size;
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;
            return go;
        }

        // Phase 6: visible tailpipe + flame anchor at pos (rear face).
        static Transform AddTailpipe(GameObject parent, Vector3 pos, Material mat, string name)
        {
            var pipe = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pipe.name = name + "Pipe";
            pipe.transform.SetParent(parent.transform, false);
            pipe.transform.localPosition = pos;
            pipe.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            pipe.transform.localScale = new Vector3(0.09f, 0.16f, 0.09f);
            pipe.GetComponent<MeshRenderer>().sharedMaterial = mat;
            var tip = new GameObject(name);
            tip.transform.SetParent(parent.transform, false);
            tip.transform.localPosition = pos + new Vector3(0f, 0f, -0.09f);
            return tip.transform;
        }

        static void BuildProcedural(GameObject root, CarDef def, Color paint, BuiltCar built)
        {
            // True-size body: real length/width/height/wheelbase per model
            // (fallback: the old top-speed-derived length for unknown ids).
            float L, W, H, wb, R;
            if (RealDims.TryGetValue(def.id, out var dims)) { L = dims.L; W = dims.W; H = dims.H; wb = dims.WB; R = dims.R; }
            else
            {
                L = Mathf.Clamp(4.3f + (def.topSpeed - 60f) * 0.025f, 4.05f, 4.95f);
                W = 1.82f; H = 1.35f; wb = L * 0.62f; R = 0.32f;
            }
            float track = W * 0.90f;
            built.WheelRadius = R;
            built.BodyColliderSize = new Vector3(W, 0.4f, L * 0.94f);
            built.BodyColliderCenter = new Vector3(0f, 0.65f, 0f);

            var paintMat = MatUtil.CreatePaint(paint);
            var accentMat = MatUtil.Create(def.AccentColor(), 0.35f, 0.65f);
            var glassMat = MatUtil.Create(new Color(0.07f, 0.09f, 0.12f), 0.9f, 0.95f); // dark mirror glass
            var darkMat = MatUtil.Create(new Color(0.12f, 0.12f, 0.13f), 0f, 0.4f);
            var tyreMat = MatUtil.Create(new Color(0.06f, 0.06f, 0.06f), 0f, 0.25f);
            var hubMat = MatUtil.Create(new Color(0.62f, 0.64f, 0.66f), 0.9f, 0.65f);
            var lampMat = MatUtil.Create(new Color(0.95f, 0.92f, 0.72f), 0f, 0.55f);
            var tailMat = MatUtil.Create(new Color(0.62f, 0.08f, 0.08f), 0f, 0.55f);
            built.Materials.AddRange(new[] { paintMat, accentMat, glassMat, darkMat, tyreMat, hubMat, lampMat, tailMat });

            Box(root, "Body", new Vector3(W, 0.52f, L * 0.92f), new Vector3(0f, 0.58f, 0f), paintMat);
            Box(root, "Nose", new Vector3(W * 0.94f, 0.34f, L * 0.30f), new Vector3(0f, 0.46f, L * 0.36f), paintMat);
            // Cabin/roof sized to the model's real overall height (glasshouse
            // from the body top, 0.78 m, to 80 mm below the roof skin).
            float cabinTop = H - 0.08f, cabinBot = 0.78f;
            float cabinH = Mathf.Max(cabinTop - cabinBot, 0.25f);
            Box(root, "Cabin", new Vector3(W * 0.80f, cabinH, L * 0.44f), new Vector3(0f, cabinBot + cabinH * 0.5f, -L * 0.04f), glassMat);
            Box(root, "Roof", new Vector3(W * 0.82f, 0.08f, L * 0.30f), new Vector3(0f, H - 0.04f, -L * 0.04f), paintMat);
            Box(root, "BumperF", new Vector3(W, 0.22f, 0.18f), new Vector3(0f, 0.36f, L * 0.47f), darkMat);
            Box(root, "BumperR", new Vector3(W, 0.22f, 0.18f), new Vector3(0f, 0.36f, -L * 0.47f), darkMat);
            Box(root, "HeadL", new Vector3(0.34f, 0.12f, 0.06f), new Vector3(-W * 0.28f, 0.62f, L * 0.465f), lampMat);
            Box(root, "HeadR", new Vector3(0.34f, 0.12f, 0.06f), new Vector3(W * 0.28f, 0.62f, L * 0.465f), lampMat);
            Box(root, "TailL", new Vector3(0.36f, 0.12f, 0.06f), new Vector3(-W * 0.28f, 0.64f, -L * 0.465f), tailMat);
            Box(root, "TailR", new Vector3(0.36f, 0.12f, 0.06f), new Vector3(W * 0.28f, 0.64f, -L * 0.465f), tailMat);
            // Stock single exhaust on the LEFT rear (matches the FBX models'
            // own tip side); smoke only, no flame.
            built.ExhaustTips = new[]
            {
                AddTailpipe(root, new Vector3(-0.5f, 0.30f, -L * 0.47f), darkMat, "ExhaustTip"),
            };
            if (def.profile == "muscle" || def.profile == "drift" || def.profile == "road" || def.rarity == "Legendary" || def.rarity == "Icon")
            {
                Box(root, "WingStrutL", new Vector3(0.08f, 0.35f, 0.08f), new Vector3(-W * 0.3f, 0.98f, -L * 0.42f), darkMat);
                Box(root, "WingStrutR", new Vector3(0.08f, 0.35f, 0.08f), new Vector3(W * 0.3f, 0.98f, -L * 0.42f), darkMat);
                Box(root, "Wing", new Vector3(W * 0.92f, 0.07f, 0.34f), new Vector3(0f, 1.18f, -L * 0.44f), accentMat);
            }

            var positions = new[]
            {
                new Vector3(-track / 2f, R, wb / 2f),
                new Vector3(track / 2f, R, wb / 2f),
                new Vector3(-track / 2f, R, -wb / 2f),
                new Vector3(track / 2f, R, -wb / 2f),
            };
            MakePivots(root, positions, built);
            for (int i = 0; i < 4; i++)
            {
                var spin = built.SpinPivots[i];
                // Real tyre section widths (~0.20-0.29 m), not the old 0.12 m slabs.
                float tyreW = Mathf.Clamp(W * 0.135f, 0.20f, 0.29f);
                var tyre = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                tyre.name = "Tyre";
                tyre.transform.SetParent(spin, false);
                tyre.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                tyre.transform.localScale = new Vector3(R * 2f, tyreW, R * 2f);
                tyre.GetComponent<MeshRenderer>().sharedMaterial = tyreMat;
                var hub = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                hub.name = "Hub";
                hub.transform.SetParent(spin, false);
                hub.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                hub.transform.localScale = new Vector3(R * 1.05f, tyreW + 0.01f, R * 1.05f);
                hub.GetComponent<MeshRenderer>().sharedMaterial = hubMat;
            }
        }
    }
}
