using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace KareraSpec
{
    /// <summary>
    /// 3D FullMap editor (-mapEditor): free-fly camera in the real game world
    /// with the real terrain shader, roads, trees and buildings.
    /// Tools: Place (trees / buildings / props from the pack FBX models),
    /// Terrain sculpt (raise / lower / smooth / flatten -> mountains, hills),
    /// Road (draw drivable road polylines), Select (move / rotate / scale /
    /// delete), Delete. F5 saves StreamingAssets/fullmap_edits.json, which the
    /// normal game reads on the next FullMap load.
    /// </summary>
    public class FullMapEditorController : MonoBehaviour
    {
        enum Tool { Fly, Select, Place, Terrain, Road, Delete }
        enum TerrainMode { Raise, Lower, Smooth, Flatten, Noise, Terrace, Sharpen }
        enum BrushFalloff { Soft, Linear, Plateau }

        const float GX0 = -10400f, GX1 = 10400f, GZ0 = -15234.96f, GZ1 = 13000f;
        const float GridStep = 25f;

        Camera _cam;
        TrackBuilder _tb;
        Transform _carRoot;
        Transform _worldRoot;

        // ---- edits (in memory) ----
        TrackBuilder.FmEditData _data;
        float[] _delta, _pending;
        int _gridNx, _gridNz;
        bool _pendingAny;
        int _pI0, _pJ0, _pI1, _pJ1;
        readonly Dictionary<int, GameObject> _itemGos = new Dictionary<int, GameObject>();
        int _nextId = 1;

        // ---- resources palette ----
        readonly List<string> _models = new List<string>();
        readonly List<string> _textures = new List<string>();
        string _modelFilter = "";
        string _selectedModel;
        string _selectedTexture;
        Vector2 _modelScroll, _texScroll;

        // ---- camera ----
        Vector3 _camPos;
        float _yaw, _pitch, _flySpeed = 70f;
        float _lastMouseX, _lastMouseY;

        // ---- tools ----
        Tool _tool = Tool.Select;
        TerrainMode _terrainMode = TerrainMode.Raise;
        BrushFalloff _brushFalloff = BrushFalloff.Soft;
        float _brushRadius = 150f, _strength = 20f, _flattenH;
        float _noiseSize = 160f, _terraceStep = 20f;
        float _roadWidth = 8f, _texSize = 40f;
        bool _sculpting;
        // Arc-length stroke: dabs are spaced by distance, not by frame time,
        // so one drag gives the same hill at any mouse speed or frame rate.
        // Holding still adds a slower dwell effect.
        Vector3 _sculptLast;
        bool _sculptHasLast;
        float _sculptDwell;
        int _sculptStrokeSamples;
        const float SculptVirtualSpeed = 80f; // m/s assumed for strength units
        float _lastFlush;

        // ---- cursor / previews ----
        bool _cursorOnGround;
        Vector3 _cursorPoint;
        LineRenderer _ring, _ringInner, _pointerRing, _pointerDot, _roadPreview, _placePreviewRing;
        Material _ringMat, _ringMatInner, _pointerRingMat, _pointerDotMat, _placePreviewRingMat, _placePreviewMat;
        GameObject _placePreview;
        string _placePreviewModel;
        float _placePreviewRadius = 2f;
        readonly List<Vector2> _draft = new List<Vector2>();

        // ---- selection ----
        int _selKind = -1, _selId = -1;
        FmEditorItem _dragItem;
        Vector3 _dragStartGround;
        float[] _dragStartPts;
        float _dragStartX, _dragStartZ;
        float _lastRebuild;

        // ---- full map overlay (M) with 24-tile teleport ----
        bool _mapOpen;
        Texture2D _mapTex;
        float _mapMinX, _mapMinZ, _mapSpanM;

        // ---- selected existing map object (building / oak) ----
        // _selKind 3 = map building, 4 = map tree; _selId = cell id,
        // _selIndex = building hull index / oak spot index.
        int _selIndex = -1;
        TrackBuilder.FmBakedPick _mapPick;
        bool _dragBaked;
        float _dragBakedDX, _dragBakedDZ;
        float _lastBakedRebuild;

        // ---- selected FullMap road (baked ribbon) ----
        const int SelBakedRoad = 20;
        TrackBuilder.FmBakedRoadPick _roadPick;
        int _roadEditId = -1;
        float _roadOrigW, _roadOrigL;
        readonly List<Vector3> _selRoadLine = new List<Vector3>();

        // ---- road point handles (edit dots) ----
        class RoadHandle { public GameObject go; public int index; public bool mid; }
        readonly List<RoadHandle> _handles = new List<RoadHandle>();
        int _handlesRoadId = -1, _handlesDim = -1;
        int _hoverHandle = -1, _dragHandleIdx = -1;
        bool _dragHandleMid, _handleHistoryPushed;
        Mesh _dotMesh;
        Material _matHandlePt, _matHandleMid, _matHandleHot;
        LineRenderer _selRing;

        // ---- undo / redo / clipboard ----
        class Snapshot
        {
            public string label;
            public int nextId;
            public TrackBuilder.FmEditObject[] objects;
            public TrackBuilder.FmEditRoad[] roads;
            public TrackBuilder.FmEditTexture[] textures;
            public TrackBuilder.FmEditMapObj[] mapObjects;
            public TrackBuilder.FmEditBakedRoad[] bakedRoads;
            public float[] delta;
        }
        const int HistoryCap = 20;
        readonly List<Snapshot> _undo = new List<Snapshot>();
        readonly List<Snapshot> _redo = new List<Snapshot>();
        int _clipKind = -1;
        TrackBuilder.FmEditObject _clipObj;
        TrackBuilder.FmEditRoad _clipRoad;
        TrackBuilder.FmEditTexture _clipTex;
        bool _dragHistoryDone, _dragHistoryPushed;
        float _lastSliderUndo;

        // ---- ui ----
        string _status = "";
        float _statusUntil;
        bool _typing;
        float _uiScale = 1f;
        Rect _leftRect, _rightRect;
        bool _showPalette = true;

        // ---- headless self test ----
        bool _testMode;
        int _testStep;
        float _testT;

        public void Init(Camera cam, TrackBuilder tb, Transform carRoot)
        {
            _cam = cam;
            _tb = tb;
            _carRoot = carRoot;
            _testMode = Array.IndexOf(Environment.GetCommandLineArgs(), "-editorTest") >= 0;
            if (!_testMode && Array.IndexOf(Environment.GetCommandLineArgs(), "-mapEditor") >= 0)
                Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
            _tb.FmEditorMode = true;

            var rootGo = new GameObject("FmEditorWorld");
            rootGo.transform.SetParent(_tb.Root != null ? _tb.Root.transform : null, false);
            _worldRoot = rootGo.transform;

            _gridNx = Mathf.FloorToInt((GX1 - GX0) / GridStep) + 1;
            _gridNz = Mathf.FloorToInt((GZ1 - GZ0) / GridStep) + 1;
            _delta = new float[_gridNx * _gridNz];
            _pending = new float[_gridNx * _gridNz];

            LoadManifests();
            LoadEditsAndSpawn();

            // camera starts above/behind the parked car, looking forward along the road
            Vector3 cp = _carRoot != null ? _carRoot.position : Vector3.zero;
            float cy = _carRoot != null ? _carRoot.eulerAngles.y : 0f;
            _yaw = cy; _pitch = 14f;
            _camPos = cp - Quaternion.Euler(0, _yaw, 0) * Vector3.forward * 9f + Vector3.up * 5f;
            ApplyCamera();

            _ring = MakeLine("EditorBrushRing", new Color(1f, 0.82f, 0.15f, 0.95f), 1.2f);
            _ringInner = MakeLine("EditorBrushInnerRing", new Color(1f, 0.82f, 0.15f, 0.55f), 0.8f);
            _ringMat = _ring.material; _ringMatInner = _ringInner.material;
            _pointerRing = MakeLine("EditorPointerRing", new Color(1f, 1f, 1f, 0.95f), 0.9f);
            _pointerDot = MakeLine("EditorPointerDot", new Color(1f, 0.45f, 0.10f, 1f), 2.4f);
            _pointerRingMat = _pointerRing.material; _pointerDotMat = _pointerDot.material;
            _roadPreview = MakeLine("EditorRoadPreview", new Color(0.35f, 0.85f, 1f, 0.95f), 1.2f);
            _placePreviewRing = MakeLine("EditorPlacePreviewRing", new Color(0.25f, 0.92f, 1f, 0.95f), 1.3f);
            _placePreviewRingMat = _placePreviewRing.material;
            _ring.enabled = false; _ringInner.enabled = false; _pointerRing.enabled = false; _pointerDot.enabled = false; _roadPreview.enabled = false; _placePreviewRing.enabled = false;
            EnsureEditorCursor();
            _selRing = MakeLine("EditorSelectionRing", new Color(0.25f, 0.92f, 1f, 1f), 2.2f);
            _selRing.enabled = false;
            _matHandlePt = MakeUnlitMat(new Color(1f, 0.72f, 0.16f, 1f));
            _matHandleMid = MakeUnlitMat(new Color(0.25f, 0.85f, 1f, 1f));
            _matHandleHot = MakeUnlitMat(new Color(1f, 0.97f, 0.75f, 1f));
            _dotMesh = MakeDotMesh();

            if (_selectedModel == null && _models.Count > 0) _selectedModel = _models[0];
            if (_selectedTexture == null && _textures.Count > 0) _selectedTexture = _textures[0];
            _status = "3D FullMap Editor ready.";
            _statusUntil = Time.unscaledTime + 6f;
            Debug.Log($"FullMapEditor3D: ready models={_models.Count} textures={_textures.Count} objects={(_data.objects != null ? _data.objects.Length : 0)} roads={(_data.roads != null ? _data.roads.Length : 0)} patches={(_data.textures != null ? _data.textures.Length : 0)} camPos={_camPos}");
        }

        void LoadManifests()
        {
            try
            {
                string mp = Path.Combine(Application.streamingAssetsPath, "fullmap_editor_models.txt");
                if (File.Exists(mp))
                    foreach (var l in File.ReadAllLines(mp)) if (!string.IsNullOrWhiteSpace(l)) _models.Add(l.Trim());
                string tp = Path.Combine(Application.streamingAssetsPath, "fullmap_editor_textures.txt");
                if (File.Exists(tp))
                    foreach (var l in File.ReadAllLines(tp)) if (!string.IsNullOrWhiteSpace(l)) _textures.Add(l.Trim());
            }
            catch (Exception e) { Debug.LogWarning("FullMapEditor3D: manifest read failed: " + e.Message); }
        }

        void LoadEditsAndSpawn()
        {
            _data = _tb.FmEditorData;
            if (_data == null || _data.version == 0)
                _data = new TrackBuilder.FmEditData { version = 1 };
            if (_data.heightPatches == null) _data.heightPatches = new TrackBuilder.FmEditHeightPatch[0];
            if (_data.objects == null) _data.objects = new TrackBuilder.FmEditObject[0];
            if (_data.roads == null) _data.roads = new TrackBuilder.FmEditRoad[0];
            if (_data.textures == null) _data.textures = new TrackBuilder.FmEditTexture[0];
            if (_data.mapObjects == null) _data.mapObjects = new TrackBuilder.FmEditMapObj[0];
            if (_data.bakedRoads == null) _data.bakedRoads = new TrackBuilder.FmEditBakedRoad[0];
            _tb.FmEditorSetData(_data);
            foreach (var p in _data.heightPatches) ApplyPatchToDelta(p);
            foreach (var o in _data.objects) { FixObj(o); _nextId = Mathf.Max(_nextId, o.id + 1); SpawnObjectLive(o); }
            foreach (var r in _data.roads) { _nextId = Mathf.Max(_nextId, r.id + 1); RebuildRoadLive(r); }
            foreach (var t in _data.textures) { _nextId = Mathf.Max(_nextId, t.id + 1); RebuildTexLive(t); }
        }

        static void FixObj(TrackBuilder.FmEditObject o)
        {
            if (o == null) return;
            if (o.sx <= 0.001f) o.sx = 1f;
            if (o.sy <= 0.001f) o.sy = 1f;
            if (o.sz <= 0.001f) o.sz = 1f;
        }

        void ApplyPatchToDelta(TrackBuilder.FmEditHeightPatch p)
        {
            if (p == null || p.d == null || p.nx < 2 || p.nz < 2 || p.step <= 0f || p.d.Length < p.nx * p.nz) return;
            float x1 = p.x0 + (p.nx - 1) * p.step, z1 = p.z0 + (p.nz - 1) * p.step;
            int i0 = Mathf.Max(0, Mathf.CeilToInt((p.x0 - GX0) / GridStep));
            int i1 = Mathf.Min(_gridNx - 1, Mathf.FloorToInt((x1 - GX0) / GridStep));
            int j0 = Mathf.Max(0, Mathf.CeilToInt((p.z0 - GZ0) / GridStep));
            int j1 = Mathf.Min(_gridNz - 1, Mathf.FloorToInt((z1 - GZ0) / GridStep));
            for (int j = j0; j <= j1; j++)
            {
                float wz = GZ0 + j * GridStep;
                float fz = (wz - p.z0) / p.step;
                int kz = Mathf.Min(p.nz - 2, (int)fz); float tz = fz - kz;
                for (int i = i0; i <= i1; i++)
                {
                    float wx = GX0 + i * GridStep, fx = (wx - p.x0) / p.step;
                    int kx = Mathf.Min(p.nx - 2, (int)fx); float tx = fx - kx;
                    int a = kz * p.nx + kx;
                    float d = Mathf.Lerp(Mathf.Lerp(p.d[a], p.d[a + 1], tx), Mathf.Lerp(p.d[a + p.nx], p.d[a + p.nx + 1], tx), tz);
                    _delta[j * _gridNx + i] += d;
                }
            }
        }

        // ------------------------------------------------------------------
        // live item management
        // ------------------------------------------------------------------
        static int Key(int kind, int id) => kind * 1000000 + id;

        GameObject GoOf(int kind, int id)
        {
            return _itemGos.TryGetValue(Key(kind, id), out var go) ? go : null;
        }

        void DestroyGo(GameObject go)
        {
            if (go != null) Destroy(go);
        }

        void SpawnObjectLive(TrackBuilder.FmEditObject o)
        {
            var go = _tb.FmEditorSpawnObject(_worldRoot, o);
            if (go != null) _itemGos[Key(0, o.id)] = go;
        }

        void UpdateObjectGo(TrackBuilder.FmEditObject o)
        {
            var go = GoOf(0, o.id);
            if (go == null) { SpawnObjectLive(o); return; }
            go.transform.position = new Vector3(o.x, _tb.FullMapHeightAt(o.x, o.z) + o.y, o.z);
            go.transform.rotation = Quaternion.Euler(0f, o.yaw, 0f);
            go.transform.localScale = new Vector3(o.sx > 0.001f ? o.sx : 1f, o.sy > 0.001f ? o.sy : 1f, o.sz > 0.001f ? o.sz : 1f);
        }

        void RebuildRoadLive(TrackBuilder.FmEditRoad r)
        {
            var old = GoOf(1, r.id);
            if (old != null) { _itemGos.Remove(Key(1, r.id)); Destroy(old); }
            var go = _tb.FmEditorBuildRoad(_worldRoot, r);
            if (go != null) _itemGos[Key(1, r.id)] = go;
        }

        void RebuildTexLive(TrackBuilder.FmEditTexture t)
        {
            var old = GoOf(2, t.id);
            if (old != null) { _itemGos.Remove(Key(2, t.id)); Destroy(old); }
            var go = _tb.FmEditorBuildTexture(_worldRoot, t);
            if (go != null) _itemGos[Key(2, t.id)] = go;
        }

        TrackBuilder.FmEditObject FindObj(int id)
        {
            foreach (var o in _data.objects) if (o != null && o.id == id) return o;
            return null;
        }
        TrackBuilder.FmEditRoad FindRoad(int id)
        {
            foreach (var r in _data.roads) if (r != null && r.id == id) return r;
            return null;
        }
        TrackBuilder.FmEditTexture FindTex(int id)
        {
            foreach (var t in _data.textures) if (t != null && t.id == id) return t;
            return null;
        }

        void RemoveItem(int kind, int id)
        {
            if (kind == SelBakedRoad) { SetStatus("Map roads can be resized, not deleted. Delete removes editor items and map objects.", 2.5f); return; }
            if (kind >= 3)
            {
                if (_selIndex < 0) return;
                if (FindMapOverride(kind - 3, _selId, _selIndex) != null && FindMapOverride(kind - 3, _selId, _selIndex).del == 1) return;
                PushUndo("Delete map object");
                var m = EnsureMapOverride(kind - 3, _selId, _selIndex);
                m.del = 1;
                _tb.FmEditorSetData(_data);
                _tb.FmEditorRebuildCellId(m.cell);
                ClearSelection();
                SetStatus("Map object removed. Ctrl+Z = undo.", 2f);
                return;
            }
            PushUndo("Delete");
            RemoveItemRaw(kind, id);
            SetStatus("Deleted. Ctrl+Z = undo.", 2f);
        }

        void RemoveItemRaw(int kind, int id)
        {
            if (kind == 0) _data.objects = Array.FindAll(_data.objects, o => o == null || o.id != id);
            else if (kind == 1) _data.roads = Array.FindAll(_data.roads, r => r == null || r.id != id);
            else _data.textures = Array.FindAll(_data.textures, t => t == null || t.id != id);
            var go = GoOf(kind, id);
            if (go != null) { _itemGos.Remove(Key(kind, id)); Destroy(go); }
            if (_selKind == kind && _selId == id) ClearSelection();
        }

        void ClearSelection() { _selKind = -1; _selId = -1; _selIndex = -1; _dragBaked = false; _mapPick = default; _roadEditId = -1; _roadPick = default; _selRoadLine.Clear(); }

        // ------------------------------------------------------------------
        // existing map objects (buildings / oak trees)
        // ------------------------------------------------------------------
        TrackBuilder.FmEditMapObj FindMapOverride(int kind, int cell, int index)
        {
            if (_data.mapObjects == null) return null;
            for (int i = 0; i < _data.mapObjects.Length; i++)
            {
                var m = _data.mapObjects[i];
                if (m != null && m.kind == kind && m.cell == cell && m.index == index) return m;
            }
            return null;
        }

        TrackBuilder.FmEditMapObj EnsureMapOverride(int kind, int cell, int index)
        {
            var m = FindMapOverride(kind, cell, index);
            if (m != null) return m;
            m = new TrackBuilder.FmEditMapObj { kind = kind, cell = cell, index = index, scale = 1f };
            var l = new List<TrackBuilder.FmEditMapObj>(_data.mapObjects ?? new TrackBuilder.FmEditMapObj[0]);
            l.Add(m);
            _data.mapObjects = l.ToArray();
            return m;
        }

        void RecalcMapPick()
        {
            if (_selKind < 3 || _selIndex < 0) return;
            var m = FindMapOverride(_selKind - 3, _selId, _selIndex);
            float sc = (m != null && m.scale > 0.001f) ? m.scale : 1f;
            float dx = m != null ? m.dx : 0f, dz = m != null ? m.dz : 0f;
            float dy = m != null ? m.dy : 0f, dyaw = m != null ? m.dyaw : 0f;
            _mapPick.center = new Vector3(_mapPick.baseX + dx, _mapPick.baseY + dy, _mapPick.baseZ + dz);
            _mapPick.yaw = _mapPick.baseYaw + dyaw;
            _mapPick.radius = _mapPick.baseRadius * sc;
            _mapPick.height = _mapPick.baseHeight * sc;
            _mapPick.halfW = _mapPick.baseHalfW * sc;
            _mapPick.halfD = _mapPick.baseHalfD * sc;
            _mapPick.halfH = _mapPick.baseHalfH * sc;
        }

        void CommitMapOverride(TrackBuilder.FmEditMapObj m, bool rebuild)
        {
            if (m == null) return;
            _tb.FmEditorSetData(_data);
            if (rebuild) _tb.FmEditorRebuildCellId(m.cell);
            RecalcMapPick();
        }

        void FinishBakedDrag()
        {
            if (!_dragBaked) return;
            _dragBaked = false;
            if (_selKind < 3 || _selIndex < 0) return;
            var m = FindMapOverride(_selKind - 3, _selId, _selIndex);
            if (m != null)
            {
                _tb.FmEditorSetData(_data);
                _tb.FmEditorRebuildCellId(m.cell);
                RecalcMapPick();
                SetStatus((_selKind == 3 ? "Building" : "Tree") + " moved. Ctrl+Z = undo.", 2f);
            }
        }

        static string MapKindName(int k)
        {
            switch (k)
            {
                case 0: return "Building";
                case 1: return "Oak tree";
                case 2: return "Road object";
                case 3: return "Tree";
                case 4: return "Bush or plant";
                case 5: return "Oak bush";
                case 6: return "Flower bush";
                case 7: return "Grass tuft";
                case 8: return "Mango tree";
                case 9: return "Banana plant";
                case 10: return "Yard tree";
                default: return "Rock";
            }
        }

        void MapEditRotate(float d)
        {
            if (_selKind < 3 || _selIndex < 0) return;
            PushUndo("Rotate map object");
            var m = EnsureMapOverride(_selKind - 3, _selId, _selIndex);
            m.dyaw += d;
            CommitMapOverride(m, true);
            SetStatus(MapKindName(_selKind - 3) + $" rotated ({m.dyaw:0} deg).", 1.5f);
        }

        void MapEditScale(float k)
        {
            if (_selKind < 3 || _selIndex < 0) return;
            if (_selKind == 5) { SetStatus("Road objects can be moved, rotated or deleted. They cannot be scaled.", 2.5f); return; }
            PushUndo("Scale map object");
            var m = EnsureMapOverride(_selKind - 3, _selId, _selIndex);
            float sc = m.scale > 0.001f ? m.scale : 1f;
            m.scale = Mathf.Clamp(sc * k, 0.15f, 12f);
            CommitMapOverride(m, true);
            SetStatus(MapKindName(_selKind - 3) + $" scale {m.scale:0.00}x.", 1.5f);
        }

        void MapEditReset()
        {
            if (_selKind < 3 || _selIndex < 0) return;
            PushUndo("Reset map object");
            var m = EnsureMapOverride(_selKind - 3, _selId, _selIndex);
            m.dx = m.dz = m.dy = m.dyaw = 0f;
            m.scale = 1f;
            m.del = 0;
            CommitMapOverride(m, true);
            SetStatus("Map object reset to its original place.", 2f);
        }

        // ------------------------------------------------------------------
        // FullMap road editing: select a baked road ribbon and change its
        // width (Narrow / Medium / Large / Wide) and its length.
        // ------------------------------------------------------------------
        static TrackBuilder.FmEditBakedRoad CloneBakedRoad(TrackBuilder.FmEditBakedRoad e)
        {
            if (e == null) return null;
            return new TrackBuilder.FmEditBakedRoad { id = e.id, seedCell = e.seedCell, seedTri = e.seedTri, widthMul = e.widthMul, lengthMul = e.lengthMul, origWidth = e.origWidth, origLength = e.origLength, ribbon = e.ribbon != null ? (int[])e.ribbon.Clone() : null };
        }

        TrackBuilder.FmEditBakedRoad FindBakedRoadEdit(int id)
        {
            if (_data.bakedRoads == null) return null;
            foreach (var e in _data.bakedRoads) if (e != null && e.id == id) return e;
            return null;
        }

        void SelectBakedRoad(TrackBuilder.FmBakedRoadPick rp)
        {
            ClearSelection();
            // Junction sliver pieces are re-seeded to the nearest real road ribbon.
            int rc = rp.cell, rt = rp.tri;
            if (_tb.FmEditorResolveBakedRoadSeed(ref rc, ref rt)) { rp.cell = rc; rp.tri = rt; }
            _selKind = SelBakedRoad;
            _roadPick = rp;
            _dragItem = null;
            RefreshBakedRoadSelection();
            _tool = Tool.Select;
            SetStatus($"Selected map road (width {_roadOrigW:0.#} m, length {_roadOrigL:0} m). Edit width and length in the left panel.", 3f);
        }

        void RefreshBakedRoadSelection()
        {
            if (_selKind != SelBakedRoad) return;
            _roadEditId = -1;
            if (_data.bakedRoads != null)
                foreach (var e in _data.bakedRoads)
                {
                    if (e == null) continue;
                    if ((e.seedCell == _roadPick.cell && e.seedTri == _roadPick.tri) || _tb.FmEditorBakedRoadContains(e.ribbon, e.seedCell, e.seedTri, _roadPick.cell, _roadPick.tri))
                    {
                        _roadEditId = e.id;
                        _roadOrigW = e.origWidth > 0.5f ? e.origWidth : 0f;
                        _roadOrigL = e.origLength > 0.5f ? e.origLength : 0f;
                        break;
                    }
                }
            if (_tb.FmEditorBakedRoadMetrics(_roadPick.cell, _roadPick.tri, out _, out _, out float ow, out float ol))
            {
                if (_roadOrigW <= 0.5f) _roadOrigW = ow;
                if (_roadOrigL <= 0.5f) _roadOrigL = ol;
            }
            RebuildRoadSelLine();
        }

        void RebuildRoadSelLine()
        {
            _selRoadLine.Clear();
            if (_selKind != SelBakedRoad) return;
            int sc = _roadPick.cell, st = _roadPick.tri;
            if (_roadEditId >= 0)
            {
                var e = FindBakedRoadEdit(_roadEditId);
                if (e != null) { sc = e.seedCell; st = e.seedTri; }
                _tb.FmEditorBakedRoadCenterline(e != null ? e.ribbon : null, sc, st, _selRoadLine);
                return;
            }
            _tb.FmEditorBakedRoadCenterline(null, sc, st, _selRoadLine);
        }

        TrackBuilder.FmEditBakedRoad EnsureBakedRoadEdit()
        {
            var e = _roadEditId >= 0 ? FindBakedRoadEdit(_roadEditId) : null;
            if (e != null) return e;
            if (_selKind != SelBakedRoad) return null;
            int[] ribbon = _tb.FmEditorCollectBakedRoadRibbon(_roadPick.cell, _roadPick.tri, out float cw, out float cl);
            if (ribbon == null || ribbon.Length == 0)
            {
                SetStatus("This road cannot be edited.", 2f);
                return null;
            }
            if (_data.bakedRoads == null) _data.bakedRoads = new TrackBuilder.FmEditBakedRoad[0];
            e = new TrackBuilder.FmEditBakedRoad
            {
                id = _nextId++, seedCell = _roadPick.cell, seedTri = _roadPick.tri,
                widthMul = 1f, lengthMul = 1f, origWidth = cw, origLength = cl, ribbon = ribbon
            };
            float ow = cw, ol = cl;
            var l = new List<TrackBuilder.FmEditBakedRoad>(_data.bakedRoads); l.Add(e); _data.bakedRoads = l.ToArray();
            _roadEditId = e.id; _roadOrigW = ow; _roadOrigL = ol;
            return e;
        }

        void ApplyBakedRoadEdit(TrackBuilder.FmEditBakedRoad e)
        {
            if (e == null) return;
            _tb.FmEditorSetData(_data);
            var touched = new List<int>();
            _tb.FmEditorApplyBakedRoad(e.ribbon, e.seedCell, e.seedTri, e.widthMul, e.lengthMul, touched);
            _tb.FmEditorRefreshRoadCells(touched);
            RebuildRoadSelLine();
        }

        void BakedRoadSetWidth(float wMul)
        {
            var e = EnsureBakedRoadEdit();
            if (e == null) return;
            PushUndo("Road width");
            e.widthMul = Mathf.Clamp(wMul, 0.2f, 8f);
            ApplyBakedRoadEdit(e);
            SetStatus($"Road width {_roadOrigW * e.widthMul:0.#} m. Ctrl+Z = undo.", 2f);
        }

        void BakedRoadSetLength(float lMul)
        {
            var e = EnsureBakedRoadEdit();
            if (e == null) return;
            PushUndo("Road length");
            e.lengthMul = Mathf.Clamp(lMul, 0.25f, 2.5f);
            ApplyBakedRoadEdit(e);
            SetStatus($"Road length {_roadOrigL * e.lengthMul:0} m. Ctrl+Z = undo.", 2f);
        }

        void BakedRoadReset()
        {
            var e = EnsureBakedRoadEdit();
            if (e == null) return;
            PushUndo("Reset road size");
            e.widthMul = 1f; e.lengthMul = 1f;
            ApplyBakedRoadEdit(e);
            SetStatus("Road size reset to the original.", 2f);
        }

        void SetStatus(string s, float sec = 4f)
        {
            _status = s;
            _statusUntil = Time.unscaledTime + sec;
        }

        // ------------------------------------------------------------------
        // undo / redo / copy / cut / paste (whole-world snapshots)
        // ------------------------------------------------------------------
        static TrackBuilder.FmEditObject CloneObj(TrackBuilder.FmEditObject o)
        {
            if (o == null) return null;
            return new TrackBuilder.FmEditObject { id = o.id, model = o.model, tex = o.tex, x = o.x, z = o.z, y = o.y, yaw = o.yaw, sx = o.sx, sy = o.sy, sz = o.sz };
        }

        static TrackBuilder.FmEditRoad CloneRoad(TrackBuilder.FmEditRoad r)
        {
            if (r == null) return null;
            return new TrackBuilder.FmEditRoad { id = r.id, width = r.width, kind = r.kind, pts = r.pts != null ? (float[])r.pts.Clone() : null };
        }

        static TrackBuilder.FmEditTexture CloneTex(TrackBuilder.FmEditTexture t)
        {
            if (t == null) return null;
            return new TrackBuilder.FmEditTexture { id = t.id, tex = t.tex, x = t.x, z = t.z, size = t.size, yaw = t.yaw };
        }

        static TrackBuilder.FmEditMapObj CloneMapObj(TrackBuilder.FmEditMapObj m)
        {
            if (m == null) return null;
            return new TrackBuilder.FmEditMapObj { kind = m.kind, cell = m.cell, index = m.index, del = m.del, dx = m.dx, dz = m.dz, dy = m.dy, dyaw = m.dyaw, scale = m.scale };
        }

        Snapshot Capture(string label)
        {
            var s = new Snapshot { label = label ?? "Edit", nextId = _nextId, delta = (float[])_delta.Clone() };
            s.objects = new TrackBuilder.FmEditObject[_data.objects.Length];
            for (int i = 0; i < s.objects.Length; i++) s.objects[i] = CloneObj(_data.objects[i]);
            s.roads = new TrackBuilder.FmEditRoad[_data.roads.Length];
            for (int i = 0; i < s.roads.Length; i++) s.roads[i] = CloneRoad(_data.roads[i]);
            s.textures = new TrackBuilder.FmEditTexture[_data.textures.Length];
            for (int i = 0; i < s.textures.Length; i++) s.textures[i] = CloneTex(_data.textures[i]);
            var mos = _data.mapObjects ?? new TrackBuilder.FmEditMapObj[0];
            s.mapObjects = new TrackBuilder.FmEditMapObj[mos.Length];
            for (int i = 0; i < mos.Length; i++) s.mapObjects[i] = CloneMapObj(mos[i]);
            var brs = _data.bakedRoads ?? new TrackBuilder.FmEditBakedRoad[0];
            s.bakedRoads = new TrackBuilder.FmEditBakedRoad[brs.Length];
            for (int i = 0; i < brs.Length; i++) s.bakedRoads[i] = CloneBakedRoad(brs[i]);
            return s;
        }

        void PushUndo(string label)
        {
            _undo.Add(Capture(label));
            if (_undo.Count > HistoryCap) _undo.RemoveAt(0);
            _redo.Clear();
        }

        public void Undo()
        {
            if (_undo.Count == 0) { SetStatus("Nothing to undo.", 1.5f); return; }
            var s = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            _redo.Add(Capture(s.label));
            if (_redo.Count > HistoryCap) _redo.RemoveAt(0);
            ApplySnapshot(s);
            SetStatus($"Undo: {s.label}  ({_undo.Count} undo, {_redo.Count} redo)", 2f);
        }

        public void Redo()
        {
            if (_redo.Count == 0) { SetStatus("Nothing to redo.", 1.5f); return; }
            var s = _redo[_redo.Count - 1];
            _redo.RemoveAt(_redo.Count - 1);
            _undo.Add(Capture(s.label));
            if (_undo.Count > HistoryCap) _undo.RemoveAt(0);
            ApplySnapshot(s);
            SetStatus($"Redo: {s.label}  ({_undo.Count} undo, {_redo.Count} redo)", 2f);
        }

        void ApplySnapshot(Snapshot s)
        {
            if (s == null) return;
            _pendingAny = false;
            _sculpting = false;
            _dragItem = null;
            // terrain: additive diff between the current delta grid and the snapshot grid
            var target = s.delta;
            int i0 = _gridNx, j0 = _gridNz, i1 = -1, j1 = -1;
            for (int j = 0; j < _gridNz; j++)
                for (int i = 0; i < _gridNx; i++)
                {
                    int idx = j * _gridNx + i;
                    if (Mathf.Abs(target[idx] - _delta[idx]) > 0.0001f)
                    {
                        if (i < i0) i0 = i; if (i > i1) i1 = i;
                        if (j < j0) j0 = j; if (j > j1) j1 = j;
                    }
                }
            if (i1 >= 0)
            {
                PadSculptBounds(ref i0, ref j0, ref i1, ref j1);
                int nx = i1 - i0 + 1, nz = j1 - j0 + 1;
                var d = new float[nx * nz];
                for (int j = 0; j < nz; j++)
                    for (int i = 0; i < nx; i++)
                    {
                        int idx = (j0 + j) * _gridNx + (i0 + i);
                        d[j * nx + i] = target[idx] - _delta[idx];
                    }
                Array.Copy(target, _delta, target.Length);
                _tb.FmEditorApplyDelta(GX0 + i0 * GridStep, GZ0 + j0 * GridStep, nx, nz, GridStep, d);
            }
            // items
            _data.objects = new TrackBuilder.FmEditObject[s.objects.Length];
            for (int i = 0; i < s.objects.Length; i++) _data.objects[i] = CloneObj(s.objects[i]);
            _data.roads = new TrackBuilder.FmEditRoad[s.roads.Length];
            for (int i = 0; i < s.roads.Length; i++) _data.roads[i] = CloneRoad(s.roads[i]);
            _data.textures = new TrackBuilder.FmEditTexture[s.textures.Length];
            for (int i = 0; i < s.textures.Length; i++) _data.textures[i] = CloneTex(s.textures[i]);
            _nextId = s.nextId;
            var touchedCells = new HashSet<int>();
            if (_data.mapObjects != null)
                foreach (var m in _data.mapObjects) if (m != null) touchedCells.Add(m.cell);
            _data.mapObjects = new TrackBuilder.FmEditMapObj[s.mapObjects.Length];
            for (int i = 0; i < s.mapObjects.Length; i++)
            {
                _data.mapObjects[i] = CloneMapObj(s.mapObjects[i]);
                if (_data.mapObjects[i] != null) touchedCells.Add(_data.mapObjects[i].cell);
            }
            _tb.FmEditorSetData(_data);
            // baked map roads: restore every ribbon involved (current + snapshot)
            // from its stored triangle list, then apply the snapshot's sizes.
            var oldEdits = _data.bakedRoads ?? new TrackBuilder.FmEditBakedRoad[0];
            _data.bakedRoads = new TrackBuilder.FmEditBakedRoad[s.bakedRoads.Length];
            for (int i = 0; i < s.bakedRoads.Length; i++) _data.bakedRoads[i] = CloneBakedRoad(s.bakedRoads[i]);
            _tb.FmEditorSetData(_data);
            if (oldEdits.Length > 0 || _data.bakedRoads.Length > 0)
            {
                var roadTouched = new List<int>();
                var restored = new HashSet<long>();
                foreach (var e in oldEdits)
                {
                    if (e == null) continue;
                    long k = ((long)e.seedCell << 32) | (uint)e.seedTri;
                    if (!restored.Add(k)) continue;
                    _tb.FmEditorApplyBakedRoad(e.ribbon, e.seedCell, e.seedTri, 1f, 1f, roadTouched);
                }
                foreach (var e in _data.bakedRoads)
                {
                    if (e == null) continue;
                    long k = ((long)e.seedCell << 32) | (uint)e.seedTri;
                    if (!restored.Add(k)) continue;
                    _tb.FmEditorApplyBakedRoad(e.ribbon, e.seedCell, e.seedTri, 1f, 1f, roadTouched);
                }
                foreach (var e in _data.bakedRoads)
                {
                    if (e == null) continue;
                    _tb.FmEditorApplyBakedRoad(e.ribbon, e.seedCell, e.seedTri, e.widthMul > 0.001f ? e.widthMul : 1f, e.lengthMul > 0.001f ? e.lengthMul : 1f, roadTouched);
                }
                _tb.FmEditorRefreshRoadCells(roadTouched);
            }
            foreach (int cid in touchedCells) _tb.FmEditorRebuildCellId(cid);
            RebuildAllLive();
            if (_selKind == SelBakedRoad)
            {
                RefreshBakedRoadSelection();
                return;
            }
            if (_selKind >= 0)
            {
                bool stillThere = (_selKind == 0 && FindObj(_selId) != null) || (_selKind == 1 && FindRoad(_selId) != null) || (_selKind == 2 && FindTex(_selId) != null)
                    || (_selKind >= 3 && _selIndex >= 0 && FindMapOverride(_selKind - 3, _selId, _selIndex) != null);
                if (!stillThere) ClearSelection();
                else RecalcMapPick();
            }
        }

        // ------------------------------------------------------------------
        // road point handles
        // ------------------------------------------------------------------
        static Material MakeUnlitMat(Color c)
        {
            var sh = Shader.Find("Sprites/Default");
            var m = sh != null ? new Material(sh) : new Material(Shader.Find("Unlit/Color"));
            m.color = c;
            return m;
        }

        static Mesh MakeDotMesh()
        {
            var tmp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var mf = tmp.GetComponent<MeshFilter>();
            var m = mf != null ? mf.sharedMesh : null;
            Destroy(tmp);
            return m;
        }

        void ClearHandles()
        {
            for (int i = 0; i < _handles.Count; i++)
                if (_handles[i].go != null) Destroy(_handles[i].go);
            _handles.Clear();
            _handlesRoadId = -1; _handlesDim = -1;
            _hoverHandle = -1; _dragHandleIdx = -1;
        }

        void AddHandle(int roadId, int index, bool mid)
        {
            var go = new GameObject(mid ? $"RoadSegDot_{index}" : $"RoadPointDot_{index}");
            go.transform.SetParent(_worldRoot, false);
            go.AddComponent<MeshFilter>().sharedMesh = _dotMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mid ? _matHandleMid : _matHandlePt;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            var h = go.AddComponent<FmEditorItem>();
            h.kind = 1; h.id = roadId; h.index = index; h.mid = mid;
            _handles.Add(new RoadHandle { go = go, index = index, mid = mid });
        }

        void RebuildHandles(TrackBuilder.FmEditRoad r)
        {
            ClearHandles();
            if (r == null || r.pts == null) return;
            int np = r.pts.Length / 2;
            _handlesRoadId = r.id; _handlesDim = np;
            for (int i = 0; i < np; i++) AddHandle(r.id, i, false);
            for (int i = 0; i + 1 < np; i++) AddHandle(r.id, i, true);
            LayoutHandles();
        }

        void SyncHandles()
        {
            var r = (_tool == Tool.Select && _selKind == 1) ? FindRoad(_selId) : null;
            if (r == null || r.pts == null)
            {
                if (_handles.Count > 0 || _handlesRoadId != -1) ClearHandles();
                return;
            }
            int np = r.pts.Length / 2;
            if (_handlesRoadId != r.id || _handlesDim != np) RebuildHandles(r);
            else LayoutHandles();
        }

        void LayoutHandles()
        {
            var r = _selKind == 1 ? FindRoad(_selId) : null;
            if (r == null || r.pts == null) return;
            int np = r.pts.Length / 2;
            for (int i = 0; i < _handles.Count; i++)
            {
                var h = _handles[i];
                if (h.go == null) continue;
                float x, z, lift, s;
                if (!h.mid)
                {
                    if (h.index >= np) { h.go.SetActive(false); continue; }
                    x = r.pts[h.index * 2]; z = r.pts[h.index * 2 + 1]; lift = 1.0f;
                    float dist = Vector3.Distance(_camPos, new Vector3(x, _tb.FullMapHeightAt(x, z) + lift, z));
                    s = Mathf.Clamp(dist * 0.022f, 0.7f, 90f);
                }
                else
                {
                    if (h.index + 1 >= np) { h.go.SetActive(false); continue; }
                    x = (r.pts[h.index * 2] + r.pts[h.index * 2 + 2]) * 0.5f;
                    z = (r.pts[h.index * 2 + 1] + r.pts[h.index * 2 + 3]) * 0.5f;
                    lift = 0.8f;
                    float dist = Vector3.Distance(_camPos, new Vector3(x, _tb.FullMapHeightAt(x, z) + lift, z));
                    s = Mathf.Clamp(dist * 0.014f, 0.45f, 60f);
                }
                h.go.transform.position = new Vector3(x, _tb.FullMapHeightAt(x, z) + lift, z);
                h.go.transform.localScale = Vector3.one * s;
                bool hot;
                if (!h.mid) hot = (_dragHandleIdx == h.index && !_dragHandleMid) || (_dragHandleIdx < 0 && _hoverHandle == i);
                else hot = (_hoverHandle == i && _dragHandleIdx < 0);
                var mr = h.go.GetComponent<MeshRenderer>();
                if (mr != null) mr.sharedMaterial = hot ? _matHandleHot : (h.mid ? _matHandleMid : _matHandlePt);
            }
        }

        int HandleIndexUnderCursor(Vector3 screenPos)
        {
            int best = -1; float bestD = float.MaxValue;
            for (int i = 0; i < _handles.Count; i++)
            {
                var h = _handles[i];
                if (h.go == null || !h.go.activeSelf) continue;
                Vector3 sp = _cam.WorldToScreenPoint(h.go.transform.position);
                if (sp.z <= 0f) continue;
                float dx = sp.x - screenPos.x, dy = sp.y - screenPos.y;
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                float radius = HandlePickRadius(h);
                if (d <= radius && d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        float HandlePickRadius(RoadHandle h)
        {
            if (h.go == null || _cam == null) return 0f;
            float worldR = h.go.transform.localScale.x * 0.5f;
            float dist = Mathf.Max(1f, Vector3.Distance(_camPos, h.go.transform.position));
            float px = worldR * (Screen.height * 0.5f) / (dist * Mathf.Tan(_cam.fieldOfView * 0.5f * Mathf.Deg2Rad));
            return Mathf.Clamp(px, 10f, 28f);
        }

        void InsertRoadPoint(int roadId, int segIndex)
        {
            var r = FindRoad(roadId);
            if (r == null || r.pts == null) return;
            int np = r.pts.Length / 2;
            if (segIndex < 0 || segIndex + 1 >= np) return;
            PushUndo("Add road point");
            float mx = (r.pts[segIndex * 2] + r.pts[segIndex * 2 + 2]) * 0.5f;
            float mz = (r.pts[segIndex * 2 + 1] + r.pts[segIndex * 2 + 3]) * 0.5f;
            var pts = new float[r.pts.Length + 2];
            Array.Copy(r.pts, 0, pts, 0, (segIndex + 1) * 2);
            pts[(segIndex + 1) * 2] = mx; pts[(segIndex + 1) * 2 + 1] = mz;
            Array.Copy(r.pts, (segIndex + 1) * 2, pts, (segIndex + 1) * 2 + 2, r.pts.Length - (segIndex + 1) * 2);
            r.pts = pts;
            RebuildRoadLive(r);
            RebuildHandles(r);
            SetStatus($"Point added. Road #{r.id} now has {np + 1} points.", 2f);
        }

        void RemoveRoadPoint(int roadId, int index)
        {
            var r = FindRoad(roadId);
            if (r == null || r.pts == null) return;
            int np = r.pts.Length / 2;
            if (np <= 2) { SetStatus("A road needs at least 2 points.", 2f); return; }
            if (index < 0 || index >= np) return;
            PushUndo("Remove road point");
            var pts = new float[r.pts.Length - 2];
            Array.Copy(r.pts, 0, pts, 0, index * 2);
            Array.Copy(r.pts, index * 2 + 2, pts, index * 2, r.pts.Length - (index + 1) * 2);
            r.pts = pts;
            RebuildRoadLive(r);
            RebuildHandles(r);
            SetStatus($"Point removed. Road #{r.id} now has {np - 1} points. Ctrl+Z = undo.", 2f);
        }

        void RebuildAllLive()
        {
            foreach (var kv in _itemGos) if (kv.Value != null) Destroy(kv.Value);
            _itemGos.Clear();
            foreach (var o in _data.objects) { if (o != null) { FixObj(o); SpawnObjectLive(o); } }
            foreach (var r in _data.roads) { if (r != null) RebuildRoadLive(r); }
            foreach (var t in _data.textures) { if (t != null) RebuildTexLive(t); }
        }

        void CopySelected()
        {
            if (_selKind < 0) { SetStatus("Nothing selected to copy. Select an item first (tool 2).", 2f); return; }
            if (_selKind == SelBakedRoad) { SetStatus("Map roads can be resized but not copied.", 2.5f); return; }
            if (_selKind >= 3) { SetStatus("Copy works only for items you placed in the editor. Map objects can be moved, rotated, scaled or deleted.", 3f); return; }
            if (_selKind == 0)
            {
                var o = FindObj(_selId); if (o == null) return;
                _clipKind = 0; _clipObj = CloneObj(o); _clipRoad = null; _clipTex = null;
            }
            else if (_selKind == 1)
            {
                var r = FindRoad(_selId); if (r == null) return;
                _clipKind = 1; _clipRoad = CloneRoad(r); _clipObj = null; _clipTex = null;
            }
            else
            {
                var t = FindTex(_selId); if (t == null) return;
                _clipKind = 2; _clipTex = CloneTex(t); _clipObj = null; _clipRoad = null;
            }
            SetStatus("Copied. Press Ctrl+V to paste.", 2f);
        }

        void CutSelected()
        {
            if (_selKind < 0) { SetStatus("Nothing selected to cut. Select an item first (tool 2).", 2f); return; }
            if (_selKind == SelBakedRoad) { SetStatus("Map roads can be resized, not cut.", 2.5f); return; }
            if (_selKind >= 3) { SetStatus("Cut works only for items you placed in the editor. Press Delete to remove a map object.", 3f); return; }
            CopySelected();
            if (_clipKind < 0) return;
            int kind = _selKind, id = _selId;
            PushUndo("Cut");
            RemoveItemRaw(kind, id);
            SetStatus("Cut. Press Ctrl+V to paste. Ctrl+Z = undo.", 2f);
        }

        void PasteClipboard()
        {
            if (_clipKind < 0) { SetStatus("Clipboard is empty. Select an item and press Ctrl+C or Ctrl+X.", 2f); return; }
            PushUndo("Paste");
            if (_clipKind == 0 && _clipObj != null)
            {
                var o2 = CloneObj(_clipObj); o2.id = _nextId++;
                if (_cursorOnGround) { o2.x = _cursorPoint.x; o2.z = _cursorPoint.z; } else { o2.x += 8f; o2.z += 8f; }
                var l = new List<TrackBuilder.FmEditObject>(_data.objects); l.Add(o2); _data.objects = l.ToArray();
                SpawnObjectLive(o2);
                _selKind = 0; _selId = o2.id; _tool = Tool.Select;
                SetStatus($"Pasted object #{o2.id} ({o2.model}).", 2f);
            }
            else if (_clipKind == 1 && _clipRoad != null)
            {
                var r2 = CloneRoad(_clipRoad); r2.id = _nextId++;
                int np = r2.pts != null ? r2.pts.Length / 2 : 0;
                float cx = 0f, cz = 0f;
                for (int i = 0; i < np; i++) { cx += r2.pts[i * 2]; cz += r2.pts[i * 2 + 1]; }
                if (np > 0) { cx /= np; cz /= np; }
                float ox = _cursorOnGround ? _cursorPoint.x - cx : 8f, oz = _cursorOnGround ? _cursorPoint.z - cz : 8f;
                for (int i = 0; i < np; i++) { r2.pts[i * 2] += ox; r2.pts[i * 2 + 1] += oz; }
                var l = new List<TrackBuilder.FmEditRoad>(_data.roads); l.Add(r2); _data.roads = l.ToArray();
                RebuildRoadLive(r2);
                _selKind = 1; _selId = r2.id; _tool = Tool.Select;
                SetStatus($"Pasted road #{r2.id}.", 2f);
            }
            else if (_clipKind == 2 && _clipTex != null)
            {
                var t2 = CloneTex(_clipTex); t2.id = _nextId++;
                if (_cursorOnGround) { t2.x = _cursorPoint.x; t2.z = _cursorPoint.z; } else { t2.x += 8f; t2.z += 8f; }
                var l = new List<TrackBuilder.FmEditTexture>(_data.textures); l.Add(t2); _data.textures = l.ToArray();
                RebuildTexLive(t2);
                _selKind = 2; _selId = t2.id; _tool = Tool.Select;
                SetStatus($"Pasted texture patch #{t2.id}.", 2f);
            }
        }

        // ------------------------------------------------------------------
        // ground / cursor helpers
        // ------------------------------------------------------------------
        bool GroundPoint(Vector3 screenPos, out Vector3 point, out float dist)
        {
            point = default; dist = 0;
            if (_cam == null) return false;
            Physics.SyncTransforms();
            Ray ray = _cam.ScreenPointToRay(screenPos);
            var hits = Physics.RaycastAll(ray, 2000f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue; bool found = false;
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.collider == null) continue;
                if (_carRoot != null && h.collider.transform.IsChildOf(_carRoot)) continue;
                var cgo = h.collider.gameObject;
                string cname = cgo.name;
                bool groundCol = cname.StartsWith("FmTerrainCol", StringComparison.Ordinal)
                    || cname.StartsWith("FmRoadCol", StringComparison.Ordinal)
                    || cname.StartsWith("FmShoulderCol", StringComparison.Ordinal);
                if (!groundCol)
                {
                    string tg = cgo.tag;
                    if (tg != "SurfaceGrass" && tg != "SurfaceDry" && tg != "SurfaceDirt") continue;
                    if (h.collider.GetComponentInParent<FmEditorItem>() != null) continue;
                }
                if (h.distance < best) { best = h.distance; point = h.point; found = true; }
            }
            if (found) { dist = best; return true; }
            // Camera below the terrain surface (for example after raising a hill
            // under the editor camera): use the ground right under the camera so
            // sculpting never dead-ends.
            Vector3 ro = ray.origin, rd = ray.direction;
            float originDiff = ro.y - _tb.FullMapHeightAt(ro.x, ro.z);
            if (originDiff <= 0f)
            {
                point = new Vector3(ro.x, _tb.FullMapHeightAt(ro.x, ro.z), ro.z);
                dist = Mathf.Abs(originDiff);
                return true;
            }
            // Terrain height march (works at any distance and without a cell
            // collider; no fixed start distance so low rays still find ground).
            float t = 0f;
            bool prevAbove = true;
            float step = 1.5f;
            while (t < 6500f)
            {
                float tn = t + step;
                Vector3 p = ro + rd * tn;
                bool above = p.y - _tb.FullMapHeightAt(p.x, p.z) > 0f;
                if (prevAbove && !above)
                {
                    float a = t, b = tn;
                    for (int k = 0; k < 16; k++)
                    {
                        float m = (a + b) * 0.5f;
                        Vector3 q = ro + rd * m;
                        if (q.y - _tb.FullMapHeightAt(q.x, q.z) > 0f) a = m; else b = m;
                    }
                    float tt = (a + b) * 0.5f;
                    Vector3 hp = ro + rd * tt;
                    hp.y = _tb.FullMapHeightAt(hp.x, hp.z);
                    point = hp; dist = tt; return true;
                }
                prevAbove = above;
                t = tn;
                step = Mathf.Min(240f, step * 1.08f + 0.35f);
            }
            return false;
        }

        FmEditorItem ItemUnderCursor(Vector3 screenPos)
        {
            if (_cam == null) return null;
            Physics.SyncTransforms();
            Ray ray = _cam.ScreenPointToRay(screenPos);
            var hits = Physics.RaycastAll(ray, 4000f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue; FmEditorItem found = null;
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.collider == null) continue;
                var it = h.collider.GetComponentInParent<FmEditorItem>();
                if (it == null) continue;
                if (h.distance < best) { best = h.distance; found = it; }
            }
            if (found != null) return found;
            // Fallback for thin / tiny items: pick the item nearest to the cursor on screen.
            float bestPx = 48f; FmEditorItem near = null;
            for (int kind = 0; kind < 3; kind++)
            {
                if (kind == 0)
                {
                    foreach (var o in _data.objects)
                    {
                        if (o == null) continue;
                        var go = GoOf(0, o.id); if (go == null) continue;
                        Vector3 c = go.transform.position + Vector3.up * 2.5f;
                        float d = ScreenDistance(c, screenPos, out float depth);
                        if (depth > 0f && d < bestPx) { bestPx = d; near = go.GetComponent<FmEditorItem>(); }
                    }
                }
                else if (kind == 1)
                {
                    foreach (var r in _data.roads)
                    {
                        if (r == null || r.pts == null) continue;
                        for (int i = 0; i + 1 < r.pts.Length; i += 2)
                        {
                            Vector3 c = new Vector3(r.pts[i], _tb.FullMapHeightAt(r.pts[i], r.pts[i + 1]) + 0.6f, r.pts[i + 1]);
                            float d = ScreenDistance(c, screenPos, out float depth);
                            if (depth > 0f && d < bestPx)
                            {
                                bestPx = d;
                                var go = GoOf(1, r.id); if (go != null) near = go.GetComponent<FmEditorItem>();
                            }
                        }
                    }
                }
                else
                {
                    foreach (var t in _data.textures)
                    {
                        if (t == null) continue;
                        Vector3 c = new Vector3(t.x, _tb.FullMapHeightAt(t.x, t.z) + 0.5f, t.z);
                        float d = ScreenDistance(c, screenPos, out float depth);
                        if (depth > 0f && d < bestPx)
                        {
                            bestPx = d;
                            var go = GoOf(2, t.id); if (go != null) near = go.GetComponent<FmEditorItem>();
                        }
                    }
                }
            }
            return near;
        }

        float ScreenDistance(Vector3 world, Vector3 screenPos, out float depth)
        {
            Vector3 sp = _cam.WorldToScreenPoint(world);
            depth = sp.z;
            if (sp.z <= 0f) return float.MaxValue;
            float dx = sp.x - screenPos.x, dy = sp.y - screenPos.y;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        void UpdateSelectionRing()
        {
            if (_selKind < 0 || _tool != Tool.Select) { if (_selRing.enabled) _selRing.enabled = false; return; }
            float cx = 0f, cz = 0f, rad = 3f;
            if (_selKind == 0)
            {
                var o = FindObj(_selId); if (o == null) { _selRing.enabled = false; return; }
                cx = o.x; cz = o.z;
                var go = GoOf(0, o.id);
                if (go != null)
                {
                    var rs = go.GetComponentsInChildren<Renderer>();
                    if (rs.Length > 0)
                    {
                        Bounds b = rs[0].bounds;
                        for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
                        rad = Mathf.Clamp(Mathf.Max(b.extents.x, b.extents.z) * 1.15f, 2f, 400f);
                    }
                }
            }
            else if (_selKind == 2)
            {
                var t = FindTex(_selId); if (t == null) { _selRing.enabled = false; return; }
                cx = t.x; cz = t.z; rad = Mathf.Max(2f, t.size * 0.5f);
            }
            if (_selKind == SelBakedRoad)
            {
                if (_selRoadLine.Count < 2) { _selRing.enabled = false; return; }
                _selRing.enabled = true;
                _selRing.loop = false;
                _selRing.positionCount = _selRoadLine.Count;
                for (int i = 0; i < _selRoadLine.Count; i++) _selRing.SetPosition(i, _selRoadLine[i]);
                return;
            }
            else if (_selKind >= 3)
            {
                if (_selIndex < 0) { _selRing.enabled = false; return; }
                RecalcMapPick();
                cx = _mapPick.center.x; cz = _mapPick.center.z;
                rad = _selKind == 3 ? Mathf.Max(_mapPick.radius * 1.15f, 2f) : Mathf.Max(_mapPick.radius * 1.35f, 1.8f);
            }
            else
            {
                var r = FindRoad(_selId); if (r == null || r.pts == null) { _selRing.enabled = false; return; }
                int np = r.pts.Length / 2;
                _selRing.enabled = true;
                _selRing.loop = false;
                _selRing.positionCount = np;
                for (int i = 0; i < np; i++)
                {
                    float x = r.pts[i * 2], z = r.pts[i * 2 + 1];
                    _selRing.SetPosition(i, new Vector3(x, _tb.FullMapHeightAt(x, z) + 0.55f, z));
                }
                return;
            }
            const int N = 48;
            _selRing.enabled = true;
            _selRing.loop = false;
            _selRing.positionCount = N + 1;
            for (int i = 0; i <= N; i++)
            {
                float a = i * Mathf.PI * 2f / N;
                float x = cx + Mathf.Cos(a) * rad, z = cz + Mathf.Sin(a) * rad;
                _selRing.SetPosition(i, new Vector3(x, _tb.FullMapHeightAt(x, z) + 1.2f, z));
            }
        }

        LineRenderer MakeLine(string name, Color c, float width)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_worldRoot, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.widthMultiplier = width;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            var sh = Shader.Find("Sprites/Default");
            if (sh != null)
            {
                var m = new Material(sh);
                m.color = c;
                lr.material = m;
            }
            lr.startColor = c; lr.endColor = c;
            lr.positionCount = 0;
            return lr;
        }

        // ------------------------------------------------------------------
        // terrain sculpt
        // ------------------------------------------------------------------
        static float Smooth01(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / Mathf.Max(1e-5f, b - a));
            return t * t * (3f - 2f * t);
        }

        // C1 falloff kernels (0 at the rim, 1 at the centre). Soft is the
        // cosine bell, Linear is a cone, Plateau keeps a flat top then fades.
        float FalloffWeight(float d01)
        {
            switch (_brushFalloff)
            {
                case BrushFalloff.Linear: return 1f - d01;
                case BrushFalloff.Plateau: return 1f - Smooth01(0.62f, 1f, d01);
                default: return 0.5f + 0.5f * Mathf.Cos(Mathf.PI * d01);
            }
        }

        static float BrushHash(int x, int z)
        {
            uint h = (uint)(x * 374761393 + z * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / 8388607.5f - 1f;
        }

        static float ValueNoise(float x, float z)
        {
            int xi = Mathf.FloorToInt(x), zi = Mathf.FloorToInt(z);
            float tx = x - xi, tz = z - zi;
            tx = tx * tx * (3f - 2f * tx); tz = tz * tz * (3f - 2f * tz);
            float a = BrushHash(xi, zi), b = BrushHash(xi + 1, zi);
            float c = BrushHash(xi, zi + 1), d = BrushHash(xi + 1, zi + 1);
            return Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), tz);
        }

        static float FractalNoise(float x, float z)
        {
            return ValueNoise(x, z) * 0.62f
                + ValueNoise(x * 2.03f + 17.3f, z * 2.03f - 9.1f) * 0.26f
                + ValueNoise(x * 4.11f - 5.7f, z * 4.11f + 23.4f) * 0.12f;
        }

        // Current sculpted height at a delta-grid node: tile DEM plus the
        // pending (not flushed) delta, so repeated dabs in one stroke compound.
        float SculptHeight(int i, int j)
        {
            i = Mathf.Clamp(i, 0, _gridNx - 1); j = Mathf.Clamp(j, 0, _gridNz - 1);
            float wx = GX0 + i * GridStep, wz = GZ0 + j * GridStep;
            return _tb.FullMapHeightAt(wx, wz) + _pending[j * _gridNx + i];
        }

        void ApplySculptDab(Vector3 pt, float dt)
        {
            float r = Mathf.Max(1f, _brushRadius);
            // The sculpt/save grid is 25 m. Keep a minimum influence radius of
            // one grid cell so small brushes (10-25 m) always change the
            // nearest ground cell instead of sampling no node at all.
            float rInfl = Mathf.Max(r, GridStep);
            int i0 = Mathf.Max(0, Mathf.FloorToInt((pt.x - rInfl - GX0) / GridStep));
            int i1 = Mathf.Min(_gridNx - 1, Mathf.CeilToInt((pt.x + rInfl - GX0) / GridStep));
            int j0 = Mathf.Max(0, Mathf.FloorToInt((pt.z - rInfl - GZ0) / GridStep));
            int j1 = Mathf.Min(_gridNz - 1, Mathf.CeilToInt((pt.z + rInfl - GZ0) / GridStep));
            bool invert = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            float invR = 1f / rInfl;
            for (int j = j0; j <= j1; j++)
            {
                float wz = GZ0 + j * GridStep;
                for (int i = i0; i <= i1; i++)
                {
                    float wx = GX0 + i * GridStep;
                    float d = Mathf.Sqrt((wx - pt.x) * (wx - pt.x) + (wz - pt.z) * (wz - pt.z));
                    if (d > rInfl) continue;
                    float f = FalloffWeight(d * invR);
                    if (f <= 0.0001f) continue;
                    int idx = j * _gridNx + i;
                    float cur = SculptHeight(i, j);
                    float delta = 0f;
                    switch (_terrainMode)
                    {
                        case TerrainMode.Raise:
                            delta = _strength * f * dt * (invert ? -1f : 1f);
                            break;
                        case TerrainMode.Lower:
                            delta = -_strength * f * dt * (invert ? -1f : 1f);
                            break;
                        case TerrainMode.Smooth:
                        {
                            float avg = (SculptHeight(i - 1, j) + SculptHeight(i + 1, j)
                                + SculptHeight(i, j - 1) + SculptHeight(i, j + 1)) * 0.25f;
                            delta = (avg - cur) * f * Mathf.Min(1f, dt * 6f);
                            break;
                        }
                        case TerrainMode.Flatten:
                            delta = (_flattenH - cur) * f * Mathf.Min(1f, dt * 6f);
                            break;
                        case TerrainMode.Noise:
                        {
                            float ns = Mathf.Max(20f, _noiseSize);
                            float n = FractalNoise(wx / ns + 512f, wz / ns + 512f);
                            delta = _strength * f * dt * n * 0.9f;
                            break;
                        }
                        case TerrainMode.Terrace:
                        {
                            float st = Mathf.Max(2f, _terraceStep);
                            float target = Mathf.Round(cur / st) * st;
                            delta = (target - cur) * f * Mathf.Min(1f, dt * 6f);
                            break;
                        }
                        case TerrainMode.Sharpen:
                        {
                            float avg = (SculptHeight(i - 1, j) + SculptHeight(i + 1, j)
                                + SculptHeight(i, j - 1) + SculptHeight(i, j + 1)) * 0.25f;
                            delta = (cur - avg) * f * Mathf.Min(0.6f, dt * 4f);
                            break;
                        }
                    }
                    if (Mathf.Abs(delta) < 0.0005f) continue;
                    _delta[idx] += delta;
                    _pending[idx] += delta;
                    if (!_pendingAny) { _pendingAny = true; _pI0 = _pI1 = i; _pJ0 = _pJ1 = j; }
                    else
                    {
                        if (i < _pI0) _pI0 = i; if (i > _pI1) _pI1 = i;
                        if (j < _pJ0) _pJ0 = j; if (j > _pJ1) _pJ1 = j;
                    }
                }
            }
        }

        void BeginSculptStroke()
        {
            PushUndo("Sculpt");
            _sculpting = true;
            _sculptStrokeSamples = 0;
            _flattenH = _cursorPoint.y;
            _sculptLast = _cursorPoint;
            _sculptHasLast = true;
            _sculptDwell = 0f;
            float stepDist = Mathf.Max(4f, _brushRadius * 0.18f);
            ApplySculptDab(_cursorPoint, stepDist / SculptVirtualSpeed * 0.5f);
        }

        void EndSculptStroke()
        {
            _sculpting = false;
            _sculptHasLast = false;
            _sculptStrokeSamples += FlushPending();
            // Never leave the editor camera buried inside a hill it just raised.
            if (_tb != null)
            {
                float gy = _tb.FullMapHeightAt(_camPos.x, _camPos.z);
                if (_camPos.y < gy + 8f) _camPos.y = gy + 8f;
            }
            if (_sculptStrokeSamples > 0)
                SetStatus($"Terrain updated ({_sculptStrokeSamples} tile samples, mode {_terrainMode}).", 2.5f);
            else
                SetStatus($"No ground changed (mode {_terrainMode}). Point at the ground and drag.", 2.5f);
            Debug.Log($"FullMapEditor3D: sculpt mode={_terrainMode} falloff={_brushFalloff} radius={_brushRadius:0}m strength={_strength:0} samples={_sculptStrokeSamples} at=({_sculptLast.x:0},{_sculptLast.z:0})");
        }

        // The sculpt grid is 25 m and the tile DEM lattice is ~30 m. Patches
        // need at least 2x2 nodes plus a one-node zero ring so every edit -
        // even a 10 m brush that touched a single node - always covers the
        // nearest DEM samples and is accepted by FmEditorApplyDelta / load.
        void PadSculptBounds(ref int i0, ref int j0, ref int i1, ref int j1)
        {
            if (i1 - i0 < 1) { if (i0 > 0) i0--; else if (i1 < _gridNx - 1) i1++; }
            if (j1 - j0 < 1) { if (j0 > 0) j0--; else if (j1 < _gridNz - 1) j1++; }
            if (i0 > 0) i0--;
            if (j0 > 0) j0--;
            if (i1 < _gridNx - 1) i1++;
            if (j1 < _gridNz - 1) j1++;
        }

        int FlushPending()
        {
            if (!_pendingAny) return 0;
            _pendingAny = false;
            int i0 = _pI0, j0 = _pJ0, i1 = _pI1, j1 = _pJ1;
            PadSculptBounds(ref i0, ref j0, ref i1, ref j1);
            int nx = i1 - i0 + 1, nz = j1 - j0 + 1;
            var d = new float[nx * nz];
            for (int j = 0; j < nz; j++)
                for (int i = 0; i < nx; i++)
                {
                    int gi = (j0 + j) * _gridNx + (i0 + i);
                    d[j * nx + i] = _pending[gi];
                    _pending[gi] = 0f;
                }
            float x0 = GX0 + i0 * GridStep, z0 = GZ0 + j0 * GridStep;
            int n = _tb.FmEditorApplyDelta(x0, z0, nx, nz, GridStep, d);
            UpdateObjectGroundAll();
            if (_cam != null)
            {
                float gy = _tb.FullMapHeightAt(_camPos.x, _camPos.z);
                if (_camPos.y < gy + 8f) _camPos.y = gy + 8f;
            }
            return n;
        }

        void UpdateObjectGroundAll()
        {
            // keep editor items sitting on the sculpted ground
            foreach (var o in _data.objects) { if (o != null) UpdateObjectGo(o); }
            foreach (var r in _data.roads) { if (r != null) RebuildRoadLive(r); }
            foreach (var t in _data.textures) { if (t != null) RebuildTexLive(t); }
        }

        // ------------------------------------------------------------------
        // save
        // ------------------------------------------------------------------
        TrackBuilder.FmEditHeightPatch[] BuildPatches()
        {
            int i0 = _gridNx, j0 = _gridNz, i1 = -1, j1 = -1;
            for (int j = 0; j < _gridNz; j++)
                for (int i = 0; i < _gridNx; i++)
                    if (Mathf.Abs(_delta[j * _gridNx + i]) > 0.005f)
                    {
                        if (i < i0) i0 = i; if (i > i1) i1 = i;
                        if (j < j0) j0 = j; if (j > j1) j1 = j;
                    }
            if (i1 < 0) return new TrackBuilder.FmEditHeightPatch[0];
            PadSculptBounds(ref i0, ref j0, ref i1, ref j1);
            int nx = i1 - i0 + 1, nz = j1 - j0 + 1;
            var d = new float[nx * nz];
            for (int j = 0; j < nz; j++)
                for (int i = 0; i < nx; i++)
                {
                    float v = _delta[(j0 + j) * _gridNx + (i0 + i)];
                    d[j * nx + i] = Mathf.Round(v * 100f) / 100f;
                }
            return new[]
            {
                new TrackBuilder.FmEditHeightPatch
                {
                    x0 = GX0 + i0 * GridStep, z0 = GZ0 + j0 * GridStep, step = GridStep, nx = nx, nz = nz, d = d
                }
            };
        }

        public void SaveEdits(string path = null)
        {
            if (path == null) path = TrackBuilder.FmEditorEditsPath;
            _data.heightPatches = BuildPatches();
            bool ok = _tb.FmEditorSaveFile(_data, path);
            if (ok)
                SetStatus($"Saved: objects={_data.objects.Length} roads={_data.roads.Length} patches={_data.textures.Length} heightPatches={_data.heightPatches.Length} -> {path}", 8f);
            else SetStatus("SAVE FAILED (see player log)", 8f);
            Debug.Log("FullMapEditor3D: " + _status);
        }

        // ------------------------------------------------------------------
        // update: camera, input, tools
        // ------------------------------------------------------------------
        void ApplyCamera()
        {
            if (_cam == null) return;
            _cam.transform.position = _camPos;
            _cam.transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
        }

        // The editor always shows the normal mouse pointer, except while the
        // right mouse button is held to look around. Called every frame so a
        // lost window focus or an earlier lock can never hide the pointer.
        void EnsureEditorCursor()
        {
            bool look = !_typing && !_mapOpen && Input.GetMouseButton(1);
            if (look)
            {
                if (Cursor.lockState != CursorLockMode.Locked) Cursor.lockState = CursorLockMode.Locked;
                if (Cursor.visible) Cursor.visible = false;
            }
            else
            {
                if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
                if (!Cursor.visible) Cursor.visible = true;
            }
        }

        void UpdateCameraFly(float dt)
        {
            // hold right mouse button to look around (cursor locks while held)
            if (Input.GetMouseButton(1))
            {
                _yaw += Input.GetAxisRaw("Mouse X") * 3.0f;
                _pitch = Mathf.Clamp(_pitch - Input.GetAxisRaw("Mouse Y") * 3.0f, -88f, 88f);
            }
            // arrow keys as a look alternative
            if (!_typing && !Input.GetMouseButton(1))
            {
                if (Input.GetKey(KeyCode.LeftArrow)) _yaw -= 70f * dt;
                if (Input.GetKey(KeyCode.RightArrow)) _yaw += 70f * dt;
                if (Input.GetKey(KeyCode.UpArrow)) _pitch = Mathf.Clamp(_pitch - 55f * dt, -88f, 88f);
                if (Input.GetKey(KeyCode.DownArrow)) _pitch = Mathf.Clamp(_pitch + 55f * dt, -88f, 88f);
            }
            if (_typing) return;
            float wheel = Input.GetAxisRaw("Mouse ScrollWheel");
            if (Mathf.Abs(wheel) > 0.001f) _flySpeed = Mathf.Clamp(_flySpeed * (1f - wheel * 2.5f), 2f, 900f);

            float spd = _flySpeed * (Input.GetKey(KeyCode.LeftShift) ? 5f : 1f) * (Input.GetKey(KeyCode.LeftControl) ? 0.2f : 1f);
            Quaternion rot = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 f = rot * Vector3.forward, r = rot * Vector3.right;
            Vector3 mv = Vector3.zero;
            if (Input.GetKey(KeyCode.W)) mv += f;
            if (Input.GetKey(KeyCode.S)) mv -= f;
            if (Input.GetKey(KeyCode.D)) mv += r;
            if (Input.GetKey(KeyCode.A)) mv -= r;
            if (Input.GetKey(KeyCode.E)) mv += Vector3.up;
            if (Input.GetKey(KeyCode.Q)) mv -= Vector3.up;
            if (mv.sqrMagnitude > 0.001f) _camPos += mv.normalized * spd * dt;
            _camPos.x = Mathf.Clamp(_camPos.x, GX0 - 2000f, GX1 + 2000f);
            _camPos.z = Mathf.Clamp(_camPos.z, GZ0 - 2000f, GZ1 + 2000f);
            _camPos.y = Mathf.Clamp(_camPos.y, -50f, 3000f);
        }

        bool PointerOverUI()
        {
            Vector3 mp = Input.mousePosition;
            float mx = mp.x / _uiScale;
            float my = (Screen.height - mp.y) / _uiScale;
            return _leftRect.Contains(new Vector2(mx, my)) || _rightRect.Contains(new Vector2(mx, my));
        }

        void Update()
        {
            if (_tb == null) return;
            EnsureEditorCursor();
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            if (_testMode) { RunSelfTest(dt); return; }
            if (!_typing && Input.GetKeyDown(KeyCode.M)) ToggleMap();
            if (_mapOpen)
            {
                if (Input.GetKeyDown(KeyCode.Escape)) _mapOpen = false;
                UpdatePreviews();
                return;
            }
            UpdateCameraFly(dt);
            ApplyCamera();

            Vector3 mouse = Input.mousePosition;
            bool overUi = PointerOverUI();
            _cursorOnGround = !overUi && GroundPoint(mouse, out _cursorPoint, out float cdist);

            // road edit dots + hover highlight
            SyncHandles();
            _hoverHandle = (!overUi && _tool == Tool.Select && _handles.Count > 0) ? HandleIndexUnderCursor(mouse) : -1;
            if (_handles.Count > 0) LayoutHandles();

            // keyboard shortcuts (unless typing in the search box)
            if (!_typing)
            {
                if (Input.GetKeyDown(KeyCode.F5)) SaveEdits();
                bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) || Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand);
                if (ctrl)
                {
                    bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                    if (Input.GetKeyDown(KeyCode.Z)) { if (shift) Redo(); else Undo(); }
                    else if (Input.GetKeyDown(KeyCode.Y)) Redo();
                    else if (Input.GetKeyDown(KeyCode.C)) CopySelected();
                    else if (Input.GetKeyDown(KeyCode.X)) CutSelected();
                    else if (Input.GetKeyDown(KeyCode.V)) PasteClipboard();
                }
                else
                {
                if (Input.GetKeyDown(KeyCode.Alpha1)) { _tool = Tool.Fly; CancelDraft(); }
                if (Input.GetKeyDown(KeyCode.Alpha2)) { _tool = Tool.Select; CancelDraft(); }
                if (Input.GetKeyDown(KeyCode.Alpha3)) { _tool = Tool.Place; CancelDraft(); }
                if (Input.GetKeyDown(KeyCode.Alpha4)) { _tool = Tool.Terrain; CancelDraft(); }
                if (Input.GetKeyDown(KeyCode.Alpha5)) { _tool = Tool.Road; CancelDraft(); }
                if (Input.GetKeyDown(KeyCode.Alpha6)) { _tool = Tool.Delete; CancelDraft(); }
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    if (_draft.Count > 0) CancelDraft();
                    else ClearSelection();
                }
                if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                {
                    if (_tool == Tool.Road && _draft.Count >= 2) FinishRoad();
                }
                if (Input.GetKeyDown(KeyCode.Backspace) && _tool == Tool.Road && _draft.Count > 0)
                {
                    _draft.RemoveAt(_draft.Count - 1);
                    SetStatus($"Road point removed ({_draft.Count} left).", 2f);
                }
                if (Input.GetKeyDown(KeyCode.Backspace) && _tool == Tool.Select && _selKind == 1)
                {
                    var srB = FindRoad(_selId);
                    if (srB != null && srB.pts != null && srB.pts.Length >= 4) RemoveRoadPoint(srB.id, srB.pts.Length / 2 - 1);
                }
                if (Input.GetKeyDown(KeyCode.Delete) && _selKind >= 0) RemoveItem(_selKind, _selId);
                if (_selKind == 0)
                {
                    var so = FindObj(_selId);
                    if (so != null)
                    {
                        if (Input.GetKeyDown(KeyCode.R)) { PushUndo("Rotate"); so.yaw -= 15f; if (so.yaw < 0f) so.yaw += 360f; UpdateObjectGo(so); SetStatus($"Yaw {so.yaw:0} deg", 1.5f); }
                        if (Input.GetKeyDown(KeyCode.T)) { PushUndo("Rotate"); so.yaw += 15f; if (so.yaw >= 360f) so.yaw -= 360f; UpdateObjectGo(so); SetStatus($"Yaw {so.yaw:0} deg", 1.5f); }
                        if (Input.GetKeyDown(KeyCode.F)) { PushUndo("Scale"); ScaleSelected(so, 0.9f); }
                        if (Input.GetKeyDown(KeyCode.G)) { PushUndo("Scale"); ScaleSelected(so, 1.1f); }
                        if (Input.GetKeyDown(KeyCode.X)) { PushUndo("Drop"); so.y = 0f; UpdateObjectGo(so); }
                    }
                }
                else if (_selKind >= 3 && _selIndex >= 0)
                {
                    if (Input.GetKeyDown(KeyCode.R)) MapEditRotate(-15f);
                    if (Input.GetKeyDown(KeyCode.T)) MapEditRotate(15f);
                    if (Input.GetKeyDown(KeyCode.F)) MapEditScale(0.9f);
                    if (Input.GetKeyDown(KeyCode.G)) MapEditScale(1.1f);
                }
                }
            }

            // previews
            UpdatePreviews();

            if (overUi)
            {
                if (_dragBaked && !Input.GetMouseButton(0)) FinishBakedDrag();
                if (_sculpting) { _sculpting = false; _sculptHasLast = false; _sculptStrokeSamples += FlushPending(); }
                _dragItem = null; return;
            }

            bool down = Input.GetMouseButtonDown(0);
            bool held = Input.GetMouseButton(0);

            if (_tool == Tool.Select)
            {
                if (down)
                {
                    int hi = HandleIndexUnderCursor(mouse);
                    if (hi >= 0)
                    {
                        var hh = _handles[hi];
                        bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
                        if (hh.mid) InsertRoadPoint(_selId, hh.index);
                        else if (alt) RemoveRoadPoint(_selId, hh.index);
                        else { _dragHandleIdx = hh.index; _dragHandleMid = false; _handleHistoryPushed = false; _dragItem = null; }
                    }
                    else
                    {
                    var it = ItemUnderCursor(mouse);
                    if (it != null)
                    {
                        _selKind = it.kind; _selId = it.id; _dragItem = it;
                        _dragStartGround = _cursorPoint;
                        _dragStartX = 0f; _dragStartZ = 0f;
                        _dragHistoryPushed = false;
                        if (it.kind == 0) { var so = FindObj(it.id); if (so != null) { _dragStartX = so.x; _dragStartZ = so.z; } }
                        else if (it.kind == 1) { var sr = FindRoad(it.id); if (sr != null && sr.pts != null) _dragStartPts = (float[])sr.pts.Clone(); }
                        else { var st = FindTex(it.id); if (st != null) { _dragStartX = st.x; _dragStartZ = st.z; } }
                        SetStatus($"Selected {(it.kind == 0 ? "object" : it.kind == 1 ? "road" : "texture patch")} #{it.id}", 2f);
                    }
                    else
                    {
                        Ray selRay = _cam.ScreenPointToRay(mouse);
                        bool gotObj = _tb.FmEditorPickBaked(selRay, 900f, out var bpk);
                        bool gotRoad = _tb.FmEditorPickBakedRoad(selRay, 900f, out var rpk);
                        // The road surface wins when it is at the same depth as the
                        // picked object, so tree canopies, grass and road props near
                        // the road never steal a click on the road itself.
                        if (gotRoad && (!gotObj || rpk.hitDist <= bpk.hitDist + 2.5f))
                        {
                            _dragBaked = false;
                            SelectBakedRoad(rpk);
                        }
                        else if (gotObj)
                        {
                            // An object already in the map (building, oak, road object or plant).
                            _selKind = 3 + bpk.kind; _selId = bpk.cell; _selIndex = bpk.index;
                            _mapPick = bpk; _dragItem = null;
                            var mv = FindMapOverride(bpk.kind, bpk.cell, bpk.index);
                            _dragBakedDX = mv != null ? mv.dx : 0f; _dragBakedDZ = mv != null ? mv.dz : 0f;
                            _dragStartGround = _cursorPoint;
                            _dragHistoryPushed = false; _dragBaked = true;
                            SetStatus("Selected " + MapKindName(bpk.kind).ToLowerInvariant() + ". Drag to move. R/T rotate. Delete removes.", 3f);
                        }
                        else { ClearSelection(); _dragItem = null; }
                    }
                    }
                }
                else if (held && _dragHandleIdx >= 0 && _cursorOnGround)
                {
                    var r = _selKind == 1 ? FindRoad(_selId) : null;
                    if (r != null && r.pts != null && _dragHandleIdx * 2 + 1 < r.pts.Length)
                    {
                        if (!_handleHistoryPushed) { PushUndo("Move road point"); _handleHistoryPushed = true; }
                        r.pts[_dragHandleIdx * 2] = _cursorPoint.x;
                        r.pts[_dragHandleIdx * 2 + 1] = _cursorPoint.z;
                        if (Time.unscaledTime - _lastRebuild > 0.08f) { _lastRebuild = Time.unscaledTime; RebuildRoadLive(r); }
                    }
                }
                else if (held && _dragBaked && _cursorOnGround && _selKind >= 3 && _selIndex >= 0)
                {
                    Vector3 d = _cursorPoint - _dragStartGround;
                    d.y = 0f;
                    if (d.sqrMagnitude > 0.0001f)
                    {
                        if (!_dragHistoryPushed) { PushUndo("Move map object"); _dragHistoryPushed = true; }
                        var m = EnsureMapOverride(_selKind - 3, _selId, _selIndex);
                        m.dx = _dragBakedDX + d.x; m.dz = _dragBakedDZ + d.z;
                        _tb.FmEditorSetData(_data);
                        if (Time.unscaledTime - _lastBakedRebuild > 0.25f)
                        {
                            _lastBakedRebuild = Time.unscaledTime;
                            _tb.FmEditorRebuildCellId(m.cell);
                            RecalcMapPick();
                        }
                    }
                }
                else if (held && _dragItem != null && _cursorOnGround)
                {
                    Vector3 d = _cursorPoint - _dragStartGround;
                    d.y = 0f;
                    if (d.sqrMagnitude > 0.0001f)
                    {
                        if (!_dragHistoryPushed) { PushUndo("Move"); _dragHistoryPushed = true; }
                        if (_dragItem.kind == 0)
                        {
                            var so = FindObj(_dragItem.id);
                            if (so != null) { so.x = _dragStartX + d.x; so.z = _dragStartZ + d.z; UpdateObjectGo(so); }
                        }
                        else if (_dragItem.kind == 1)
                        {
                            var sr = FindRoad(_dragItem.id);
                            if (sr != null && _dragStartPts != null && sr.pts != null && sr.pts.Length == _dragStartPts.Length)
                            {
                                for (int i = 0; i + 1 < sr.pts.Length; i += 2) { sr.pts[i] = _dragStartPts[i] + d.x; sr.pts[i + 1] = _dragStartPts[i + 1] + d.z; }
                                if (Time.unscaledTime - _lastRebuild > 0.12f) { _lastRebuild = Time.unscaledTime; RebuildRoadLive(sr); }
                            }
                        }
                        else
                        {
                            var st = FindTex(_dragItem.id);
                            if (st != null) { st.x = _dragStartX + d.x; st.z = _dragStartZ + d.z; if (Time.unscaledTime - _lastRebuild > 0.12f) { _lastRebuild = Time.unscaledTime; RebuildTexLive(st); } }
                        }
                    }
                }
                if (Input.GetMouseButtonUp(0))
                {
                    if (_dragHandleIdx >= 0)
                    {
                        var r = _selKind == 1 ? FindRoad(_selId) : null;
                        if (r != null) { RebuildRoadLive(r); SetStatus($"Road #{r.id} point {_dragHandleIdx + 1} moved.", 2f); }
                        _dragHandleIdx = -1;
                    }
                    if (_dragItem != null)
                    {
                        if (_dragItem.kind == 1) { var sr = FindRoad(_dragItem.id); if (sr != null) RebuildRoadLive(sr); }
                        else if (_dragItem.kind == 2) { var st = FindTex(_dragItem.id); if (st != null) RebuildTexLive(st); }
                    }
                    if (_dragBaked) FinishBakedDrag();
                    _dragItem = null;
                }
            }
            else if (_tool == Tool.Place)
            {
                if (down && _cursorOnGround)
                {
                    if (string.IsNullOrEmpty(_selectedModel)) { SetStatus("Pick a model in the palette first.", 2f); return; }
                    var o = new TrackBuilder.FmEditObject
                    {
                        id = _nextId++, model = _selectedModel, tex = "", x = _cursorPoint.x, z = _cursorPoint.z, y = 0f,
                        yaw = Mathf.Round(_yaw / 15f) * 15f, sx = 1f, sy = 1f, sz = 1f
                    };
                    if (o.yaw < 0f) o.yaw += 360f;
                    PushUndo("Place");
                    var list = new List<TrackBuilder.FmEditObject>(_data.objects); list.Add(o); _data.objects = list.ToArray();
                    SpawnObjectLive(o);
                    SetStatus($"Placed {o.model} at ({o.x:0},{o.z:0}).", 2f);
                }
            }
            else if (_tool == Tool.Terrain)
            {
                float stepDist = Mathf.Max(4f, _brushRadius * 0.18f);
                float stepDt = stepDist / SculptVirtualSpeed;
                if (down && _cursorOnGround)
                {
                    BeginSculptStroke();
                }
                else if (down)
                {
                    SetStatus("Point the cursor at the ground, then drag to sculpt.", 2f);
                }
                if (_sculpting && held)
                {
                    if (_cursorOnGround && _sculptHasLast)
                    {
                        float mdx = _cursorPoint.x - _sculptLast.x, mdz = _cursorPoint.z - _sculptLast.z;
                        float dist = Mathf.Sqrt(mdx * mdx + mdz * mdz);
                        if (dist >= stepDist)
                        {
                            // Walk the stroke in fixed metre steps so fast drags
                            // never leave gaps and slow drags never pile up.
                            int steps = Mathf.Min(32, Mathf.FloorToInt(dist / stepDist));
                            for (int s = 1; s <= steps; s++)
                            {
                                float t = s * stepDist / dist;
                                Vector3 p = Vector3.Lerp(_sculptLast, _cursorPoint, t);
                                p.y = _tb.FullMapHeightAt(p.x, p.z);
                                ApplySculptDab(p, stepDt);
                            }
                            float tLast = steps * stepDist / dist;
                            _sculptLast = Vector3.Lerp(_sculptLast, _cursorPoint, tLast);
                            _sculptLast.y = _tb.FullMapHeightAt(_sculptLast.x, _sculptLast.z);
                            _sculptDwell = 0f;
                        }
                        else
                        {
                            // Pointer still: slower dwell so holding builds hills
                            // without running away.
                            _sculptDwell += dt;
                            while (_sculptDwell >= 0.12f)
                            {
                                _sculptDwell -= 0.12f;
                                ApplySculptDab(_cursorPoint, 0.12f * 0.5f);
                            }
                        }
                    }
                    if (Time.unscaledTime - _lastFlush > 0.14f)
                    {
                        _lastFlush = Time.unscaledTime;
                        _sculptStrokeSamples += FlushPending();
                    }
                }
                if (Input.GetMouseButtonUp(0))
                {
                    if (_sculpting) EndSculptStroke();
                    else if (_cursorOnGround && !down)
                    {
                        // A very quick click can press and release inside one
                        // frame gap; still apply one dab so a click never does nothing.
                        BeginSculptStroke();
                        EndSculptStroke();
                    }
                }
                // also allow sculpting when pointer stops moving
                if (_sculpting && !held) EndSculptStroke();
            }
            else if (_tool == Tool.Road)
            {
                if (down && _cursorOnGround)
                {
                    Vector2 p = new Vector2(_cursorPoint.x, _cursorPoint.z);
                    if (_draft.Count == 0 || Vector2.Distance(_draft[_draft.Count - 1], p) > 1f)
                    {
                        _draft.Add(p);
                        SetStatus($"Road point {_draft.Count}. Enter/Finish to build, Backspace removes, Esc cancels.", 2f);
                    }
                }
            }
            else if (_tool == Tool.Delete)
            {
                if (down)
                {
                    var it = ItemUnderCursor(mouse);
                    if (it != null) { RemoveItem(it.kind, it.id); }
                    else if (_tb.FmEditorPickBaked(_cam.ScreenPointToRay(mouse), 900f, out var bpk))
                    {
                        _selKind = 3 + bpk.kind; _selId = bpk.cell; _selIndex = bpk.index; _mapPick = bpk;
                        RemoveItem(_selKind, _selId);
                    }
                }
            }
        }

        void ScaleSelected(TrackBuilder.FmEditObject so, float k)
        {
            so.sx = Mathf.Clamp((so.sx > 0.001f ? so.sx : 1f) * k, 0.02f, 500f);
            so.sy = Mathf.Clamp((so.sy > 0.001f ? so.sy : 1f) * k, 0.02f, 500f);
            so.sz = Mathf.Clamp((so.sz > 0.001f ? so.sz : 1f) * k, 0.02f, 500f);
            UpdateObjectGo(so);
            SetStatus($"Scale {so.sx:0.00}", 1.5f);
        }

        void CancelDraft()
        {
            if (_draft.Count > 0) { _draft.Clear(); SetStatus("Road draft cancelled.", 1.5f); }
        }

        void FinishRoad()
        {
            if (_draft.Count < 2) { SetStatus("Add at least 2 road points.", 2f); return; }
            PushUndo("Road");
            var pts = new float[_draft.Count * 2];
            for (int i = 0; i < _draft.Count; i++) { pts[i * 2] = _draft[i].x; pts[i * 2 + 1] = _draft[i].y; }
            var r = new TrackBuilder.FmEditRoad { id = _nextId++, width = _roadWidth, kind = 1, pts = pts };
            var list = new List<TrackBuilder.FmEditRoad>(_data.roads); list.Add(r); _data.roads = list.ToArray();
            _draft.Clear();
            RebuildRoadLive(r);
            SetStatus($"Road #{r.id} built ({pts.Length / 2} points, width {r.width:0.#} m).", 3f);
        }

        // Brush ring colour per mode so the active tool is easy to read.
        Color BrushRingColor()
        {
            switch (_terrainMode)
            {
                case TerrainMode.Lower: return new Color(1f, 0.46f, 0.30f, 0.95f);
                case TerrainMode.Smooth: return new Color(0.35f, 0.88f, 1f, 0.95f);
                case TerrainMode.Flatten: return new Color(0.45f, 0.95f, 0.55f, 0.95f);
                case TerrainMode.Noise: return new Color(0.82f, 0.58f, 1f, 0.95f);
                case TerrainMode.Terrace: return new Color(1f, 0.62f, 0.20f, 0.95f);
                case TerrainMode.Sharpen: return new Color(1f, 0.42f, 0.78f, 0.95f);
                default: return new Color(1f, 0.82f, 0.15f, 0.95f);
            }
        }

        readonly Vector3[] _ringPts = new Vector3[40];
        readonly bool[] _ringVis = new bool[40];

        // Draw a ring draped on the ground. Vertices behind the camera or
        // closer than minCamDist are dropped and only one continuous visible
        // arc is drawn: LineRenderer ribbons near the camera fill the screen
        // with huge bands otherwise.
        void DrawBrushRing(LineRenderer lr, Material mat, float radius, Color c, float alpha, float width = 0f, float minCamDist = 0f)
        {
            const int N = 40;
            if (width > 0f) lr.widthMultiplier = width;
            lr.startColor = c; lr.endColor = c;
            if (mat != null) { Color mc = c; mc.a = alpha; mat.color = mc; }
            Transform ct = _cam != null ? _cam.transform : null;
            int visCount = 0;
            for (int i = 0; i < N; i++)
            {
                float a = i * Mathf.PI * 2f / N;
                float x = _cursorPoint.x + Mathf.Cos(a) * radius;
                float z = _cursorPoint.z + Mathf.Sin(a) * radius;
                float y = _tb.FullMapHeightAt(x, z) + 1.2f;
                Vector3 p = new Vector3(x, y, z);
                _ringPts[i] = p;
                Vector3 lp = ct != null ? ct.InverseTransformPoint(p) : p;
                bool vis = lp.z > 1.5f && lp.magnitude > minCamDist;
                _ringVis[i] = vis;
                if (vis) visCount++;
            }
            if (visCount == 0) { lr.enabled = false; return; }
            lr.enabled = true;
            lr.loop = false;
            if (visCount == N)
            {
                lr.positionCount = N + 1;
                for (int i = 0; i <= N; i++) lr.SetPosition(i, _ringPts[i % N]);
                return;
            }
            int bestStart = -1, bestLen = 0;
            for (int i = 0; i < N; i++)
            {
                if (!_ringVis[i] || _ringVis[(i + N - 1) % N]) continue;
                int len = 0;
                while (len < N && _ringVis[(i + len) % N]) len++;
                if (len > bestLen) { bestLen = len; bestStart = i; }
            }
            if (bestLen < 2) { lr.enabled = false; return; }
            lr.positionCount = bestLen;
            for (int k = 0; k < bestLen; k++) lr.SetPosition(k, _ringPts[(bestStart + k) % N]);
        }

        void UpdatePreviews()
        {
            UpdatePlacePreview();
            // Visible editor pointer: a white ring and an orange centre dot on
            // the ground under the mouse, so the edit point is always visible
            // in every tool (the OS mouse pointer can hide over the game view).
            bool showPointer = _cursorOnGround && !_typing && !_mapOpen;
            if (showPointer)
            {
                // Scale with camera distance so the pointer stays readable
                // from close-up and from high above.
                float pd = Vector3.Distance(_camPos, _cursorPoint);
                float pr = Mathf.Clamp(pd * 0.02f, 0.7f, 60f);
                DrawBrushRing(_pointerRing, _pointerRingMat, pr, new Color(1f, 1f, 1f, 0.95f), 0.95f, Mathf.Clamp(pr * 0.30f, 0.2f, 16f));
                DrawBrushRing(_pointerDot, _pointerDotMat, Mathf.Max(0.25f, pr * 0.22f), new Color(1f, 0.45f, 0.10f, 1f), 1f, Mathf.Clamp(pr * 0.55f, 0.25f, 26f));
            }
            else { _pointerRing.enabled = false; _pointerDot.enabled = false; }

            // brush rings draped on the terrain at the cursor: outer rim and
            // the falloff shoulder (plateau edge or half radius)
            if (_tool == Tool.Terrain && _cursorOnGround && !_typing && !_mapOpen)
            {
                Color rc = BrushRingColor();
                float bd = Vector3.Distance(_camPos, _cursorPoint);
                float bw = Mathf.Clamp(bd * 0.005f, 0.15f, 8f);
                DrawBrushRing(_ring, _ringMat, _brushRadius, rc, 0.80f, bw, 14f);
                float inner = _brushRadius * (_brushFalloff == BrushFalloff.Plateau ? 0.62f : 0.5f);
                DrawBrushRing(_ringInner, _ringMatInner, inner, rc, 0.45f, bw * 0.7f, 14f);
            }
            else { _ring.enabled = false; _ringInner.enabled = false; }

            if (_tool == Tool.Place && _placePreview != null && _placePreview.activeSelf && _cursorOnGround && !_typing && !_mapOpen)
            {
                float pd = Vector3.Distance(_camPos, _cursorPoint);
                DrawBrushRing(_placePreviewRing, _placePreviewRingMat, _placePreviewRadius,
                    new Color(0.25f, 0.92f, 1f, 0.95f), 0.95f, Mathf.Clamp(pd * 0.004f, 0.18f, 5f), 14f);
            }
            else _placePreviewRing.enabled = false;

            UpdateSelectionRing();

            // road draft line
            if (_tool == Tool.Road && (_draft.Count > 0))
            {
                int n = _draft.Count + (_cursorOnGround ? 1 : 0);
                _roadPreview.enabled = true;
                _roadPreview.positionCount = n;
                for (int i = 0; i < _draft.Count; i++)
                {
                    float y = _tb.FullMapHeightAt(_draft[i].x, _draft[i].y) + 1.5f;
                    _roadPreview.SetPosition(i, new Vector3(_draft[i].x, y, _draft[i].y));
                }
                if (_cursorOnGround)
                {
                    float y = _tb.FullMapHeightAt(_cursorPoint.x, _cursorPoint.z) + 1.5f;
                    _roadPreview.SetPosition(n - 1, new Vector3(_cursorPoint.x, y, _cursorPoint.z));
                }
            }
            else _roadPreview.enabled = false;
        }

        void UpdatePlacePreview()
        {
            if (_tool != Tool.Place || string.IsNullOrEmpty(_selectedModel) || _tb == null)
            {
                if (_placePreview != null) _placePreview.SetActive(false);
                _placePreviewRing.enabled = false;
                return;
            }
            if (_placePreviewModel != _selectedModel)
            {
                if (_placePreview != null) Destroy(_placePreview);
                _placePreviewModel = _selectedModel;
                var previewData = new TrackBuilder.FmEditObject
                {
                    id = -999999, model = _selectedModel, tex = "", sx = 1f, sy = 1f, sz = 1f
                };
                _placePreview = _tb.FmEditorSpawnObject(_worldRoot, previewData);
                if (_placePreview != null)
                {
                    // Keep the real model and materials, but remove physics so
                    // the ghost cannot block the ground cursor or object picks.
                    foreach (var col in _placePreview.GetComponentsInChildren<Collider>(true))
                    {
                        col.enabled = false;
                        Destroy(col);
                    }
                    if (_placePreviewMat == null)
                    {
                        // Sprites/Default provides reliable alpha blending in
                        // both player builds and URP; an opaque URP Unlit
                        // fallback would hide the ground under large previews.
                        var sh = Shader.Find("Sprites/Default");
                        if (sh == null) sh = Shader.Find("Universal Render Pipeline/Unlit");
                        if (sh != null)
                        {
                            _placePreviewMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3000 };
                            Color ghost = new Color(0.30f, 0.88f, 1f, 0.20f);
                            if (_placePreviewMat.HasProperty("_BaseColor")) _placePreviewMat.SetColor("_BaseColor", ghost);
                            if (_placePreviewMat.HasProperty("_Color")) _placePreviewMat.SetColor("_Color", ghost);
                            if (_placePreviewMat.HasProperty("_Surface")) _placePreviewMat.SetFloat("_Surface", 1f);
                            if (_placePreviewMat.HasProperty("_Blend")) _placePreviewMat.SetFloat("_Blend", 0f);
                            if (_placePreviewMat.HasProperty("_SrcBlend")) _placePreviewMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                            if (_placePreviewMat.HasProperty("_DstBlend")) _placePreviewMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                            if (_placePreviewMat.HasProperty("_ZWrite")) _placePreviewMat.SetFloat("_ZWrite", 0f);
                            if (_placePreviewMat.HasProperty("_Cull")) _placePreviewMat.SetFloat("_Cull", 0f);
                            _placePreviewMat.SetOverrideTag("RenderType", "Transparent");
                            _placePreviewMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                        }
                    }
                    foreach (var renderer in _placePreview.GetComponentsInChildren<Renderer>(true))
                    {
                        renderer.shadowCastingMode = ShadowCastingMode.Off;
                        renderer.receiveShadows = false;
                        if (_placePreviewMat != null)
                        {
                            var mats = renderer.sharedMaterials;
                            for (int mi = 0; mi < mats.Length; mi++) mats[mi] = _placePreviewMat;
                            renderer.sharedMaterials = mats;
                        }
                    }
                    var item = _placePreview.GetComponent<FmEditorItem>();
                    if (item != null) Destroy(item);
                    Bounds b = new Bounds(_placePreview.transform.position, Vector3.one);
                    bool hasBounds = false;
                    foreach (var renderer in _placePreview.GetComponentsInChildren<Renderer>(true))
                    {
                        if (!hasBounds) { b = renderer.bounds; hasBounds = true; }
                        else b.Encapsulate(renderer.bounds);
                    }
                    if (hasBounds) _placePreviewRadius = Mathf.Clamp(Mathf.Max(b.extents.x, b.extents.z), 0.8f, 20f);
                }
            }
            bool show = _placePreview != null && _cursorOnGround && !_typing && !_mapOpen;
            if (_placePreview == null) return;
            _placePreview.SetActive(show);
            if (!show) return;
            float yaw = Mathf.Round(_yaw / 15f) * 15f;
            if (yaw < 0f) yaw += 360f;
            _placePreview.transform.position = new Vector3(_cursorPoint.x, _tb.FullMapHeightAt(_cursorPoint.x, _cursorPoint.z), _cursorPoint.z);
            _placePreview.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        }

        void LateUpdate()
        {
            if (_tb == null || _cam == null) return;
            if (_testMode) return;
            EnsureEditorCursor();
            // Stream the FullMap around the flying editor camera instead of the parked car.
            _tb.FullMapTick(_camPos, _cam.transform.forward);
        }

        void OnApplicationFocus(bool hasFocus)
        {
            if (hasFocus)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
        }

        void OnDisable()
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            if (_tb != null) _tb.FmEditorMode = false;
        }

        // ------------------------------------------------------------------
        // headless self test (-mapEditor -editorTest)
        // ------------------------------------------------------------------
        void RunSelfTest(float dt)
        {
            _testT += dt;
            if (_testT < 1.0f) return;
            switch (_testStep)
            {
                case 0:
                    {
                        // aim the camera a little down/forward and find ground at screen centre
                        _pitch = 20f;
                        ApplyCamera();
                        Vector3 sp = new Vector3(Screen.width * 0.5f, Screen.height * 0.45f, 0f);
                        if (!GroundPoint(sp, out _cursorPoint, out float dist)) { Debug.Log("FULLMAPEDITOR3D TEST: ground ray found nothing"); _testStep = 99; break; }
                        _cursorOnGround = true;
                        Debug.Log($"FULLMAPEDITOR3D TEST ground pt=({_cursorPoint.x:0.0},{_cursorPoint.y:0.0},{_cursorPoint.z:0.0}) dist={dist:0.0}");
                        // place a tree object
                        var o = new TrackBuilder.FmEditObject { id = _nextId++, model = _selectedModel ?? "TreesPack/Tree_average_lush", tex = "", x = _cursorPoint.x + 12f, z = _cursorPoint.z + 12f, y = 0f, yaw = 30f, sx = 1f, sy = 1f, sz = 1f };
                        PushUndo("Place");
                        var l = new List<TrackBuilder.FmEditObject>(_data.objects); l.Add(o); _data.objects = l.ToArray();
                        SpawnObjectLive(o);
                        var go = GoOf(0, o.id);
                        Debug.Log($"FULLMAPEDITOR3D TEST place model={o.model} spawned={(go != null)} pos={(go != null ? go.transform.position.ToString() : "none")}");
                        _testStep = 1;
                        break;
                    }
                case 1:
                    {
                        float before = _tb.FullMapHeightAt(_cursorPoint.x, _cursorPoint.z);
                        _terrainMode = TerrainMode.Raise; _strength = 40f; _brushRadius = 150f; _flattenH = _cursorPoint.y;
                        _testT = 0f;
                        PushUndo("Sculpt");
                        ApplySculptDab(_cursorPoint, 1.0f);
                        int n = FlushPending();
                        float after = _tb.FullMapHeightAt(_cursorPoint.x, _cursorPoint.z);
                        Debug.Log($"FULLMAPEDITOR3D TEST sculpt samples={n} before={before:0.00} after={after:0.00} delta={(after - before):0.00}");
                        // road
                        var r = new TrackBuilder.FmEditRoad
                        {
                            id = _nextId++, width = 8f, kind = 1,
                            pts = new[] { _cursorPoint.x - 25f, _cursorPoint.z, _cursorPoint.x, _cursorPoint.z + 10f, _cursorPoint.x + 25f, _cursorPoint.z }
                        };
                        PushUndo("Road");
                        var rl = new List<TrackBuilder.FmEditRoad>(_data.roads); rl.Add(r); _data.roads = rl.ToArray();
                        RebuildRoadLive(r);
                        Debug.Log($"FULLMAPEDITOR3D TEST road built={(GoOf(1, r.id) != null)}");
                        // texture patch
                        if (!string.IsNullOrEmpty(_selectedTexture))
                        {
                            var t = new TrackBuilder.FmEditTexture { id = _nextId++, tex = _selectedTexture, x = _cursorPoint.x - 15f, z = _cursorPoint.z + 20f, size = 40f, yaw = 0f };
                            PushUndo("Texture");
                            var tl = new List<TrackBuilder.FmEditTexture>(_data.textures); tl.Add(t); _data.textures = tl.ToArray();
                            RebuildTexLive(t);
                            Debug.Log($"FULLMAPEDITOR3D TEST texture={t.tex} built={(GoOf(2, t.id) != null)}");
                        }
                        _testStep = 2; _testT = 0f;
                        break;
                    }
                case 2:
                    {
                        // history test: undo / redo of texture, copy / paste / cut of object, terrain undo
                        int texCount = _data.textures.Length;
                        int lastTexId = texCount > 0 ? _data.textures[texCount - 1].id : -1;
                        Undo();
                        bool undoOk = _data.textures.Length == texCount - 1 && (lastTexId < 0 || GoOf(2, lastTexId) == null);
                        Redo();
                        bool redoOk = _data.textures.Length == texCount && (lastTexId < 0 || GoOf(2, lastTexId) != null);

                        var placed = _data.objects[_data.objects.Length - 1];
                        int objs0 = _data.objects.Length;
                        _selKind = 0; _selId = placed.id;
                        CopySelected();
                        PasteClipboard();
                        int newId = _data.objects[_data.objects.Length - 1].id;
                        bool pasteOk = _data.objects.Length == objs0 + 1 && GoOf(0, newId) != null && newId != placed.id;
                        _selKind = 0; _selId = newId;
                        CutSelected();
                        bool cutOk = _data.objects.Length == objs0 && GoOf(0, newId) == null && GoOf(0, placed.id) != null;
                        Undo();
                        bool cutUndoOk = _data.objects.Length == objs0 + 1 && GoOf(0, newId) != null;
                        Undo();
                        bool pasteUndoOk = _data.objects.Length == objs0 && GoOf(0, newId) == null;
                        Redo();
                        bool pasteRedoOk = _data.objects.Length == objs0 + 1 && GoOf(0, newId) != null;
                        Redo();
                        bool cutRedoOk = _data.objects.Length == objs0 && GoOf(0, newId) == null;

                        float h0 = _tb.FullMapHeightAt(_cursorPoint.x, _cursorPoint.z);
                        PushUndo("Sculpt2");
                        _terrainMode = TerrainMode.Raise; _strength = 40f; _brushRadius = 150f;
                        ApplySculptDab(_cursorPoint, 1.0f);
                        FlushPending();
                        float h1 = _tb.FullMapHeightAt(_cursorPoint.x, _cursorPoint.z);
                        Undo();
                        float h2 = _tb.FullMapHeightAt(_cursorPoint.x, _cursorPoint.z);
                        Redo();
                        float h3 = _tb.FullMapHeightAt(_cursorPoint.x, _cursorPoint.z);
                        bool terrainUndoOk = h1 > h0 + 5f && Mathf.Abs(h2 - h0) < 0.05f && Mathf.Abs(h3 - h1) < 0.05f;

                        // New sculpt modes: Noise adds height, Terrace snaps a
                        // grid node to a step, Sharpen runs, and undo restores.
                        PushUndo("Sculpt brush test");
                        int gnI = Mathf.Clamp(Mathf.RoundToInt((_cursorPoint.x - GX0) / GridStep), 0, _gridNx - 1);
                        int gnJ = Mathf.Clamp(Mathf.RoundToInt((_cursorPoint.z - GZ0) / GridStep), 0, _gridNz - 1);
                        Vector3 gpt = new Vector3(GX0 + gnI * GridStep, 0f, GZ0 + gnJ * GridStep);
                        gpt.y = _tb.FullMapHeightAt(gpt.x, gpt.z);
                        _brushRadius = 150f; _strength = 30f; _noiseSize = 120f; _terraceStep = 20f; _brushFalloff = BrushFalloff.Soft;
                        float bn0 = gpt.y;
                        _terrainMode = TerrainMode.Noise;
                        ApplySculptDab(gpt, 1.0f);
                        FlushPending();
                        float bn1 = _tb.FullMapHeightAt(gpt.x, gpt.z);
                        bool noiseOk = Mathf.Abs(bn1 - bn0) > 0.05f;
                        _terrainMode = TerrainMode.Terrace;
                        ApplySculptDab(gpt, 1.0f);
                        float snapped = bn1 + _pending[gnJ * _gridNx + gnI];
                        bool terraceOk = Mathf.Abs(snapped - Mathf.Round(snapped / _terraceStep) * _terraceStep) < 0.01f;
                        FlushPending();
                        _terrainMode = TerrainMode.Sharpen;
                        ApplySculptDab(gpt, 1.0f);
                        FlushPending();
                        float bs1 = _tb.FullMapHeightAt(gpt.x, gpt.z);
                        bool brushOk = noiseOk && terraceOk && !float.IsNaN(bs1) && !float.IsInfinity(bs1);
                        Undo();
                        _terrainMode = TerrainMode.Raise; _strength = 40f; _brushRadius = 150f;
                        Debug.Log($"FULLMAPEDITOR3D TEST brush noise={noiseOk} terrace={terraceOk} sharpenFinite={(!float.IsNaN(bs1) && !float.IsInfinity(bs1))} noiseDelta={(bn1 - bn0):0.00} snapped={snapped:0.00} ok={brushOk}");

                        // Small 10 m brush at a grid-cell centre (worst falloff):
                        // must still change the ground and be accepted by apply.
                        PushUndo("Sculpt 10m test");
                        _terrainMode = TerrainMode.Raise; _strength = 40f; _brushRadius = 10f; _brushFalloff = BrushFalloff.Soft;
                        Vector3 smPt = new Vector3(GX0 + (gnI + 0.5f) * GridStep, 0f, GZ0 + (gnJ + 0.5f) * GridStep);
                        smPt.y = _tb.FullMapHeightAt(smPt.x, smPt.z);
                        float sm0 = smPt.y;
                        ApplySculptDab(smPt, 1.0f);
                        int smN = FlushPending();
                        float sm1 = _tb.FullMapHeightAt(smPt.x, smPt.z);
                        bool smallOk = smN > 0 && Mathf.Abs(sm1 - sm0) > 0.01f;
                        Undo();
                        _brushRadius = 150f; _strength = 40f;
                        Debug.Log($"FULLMAPEDITOR3D TEST brush10 samples={smN} before={sm0:0.00} after={sm1:0.00} delta={(sm1 - sm0):0.00} ok={smallOk}");

                        // road dot edit test: add point, remove point, drag point, undo drag
                        var road = _data.roads[0];
                        int rn0 = road.pts.Length;
                        _selKind = 1; _selId = road.id;
                        InsertRoadPoint(road.id, 0);
                        road = FindRoad(_selId);
                        bool addPtOk = road != null && road.pts.Length == rn0 + 2 && GoOf(1, road.id) != null;
                        RemoveRoadPoint(road.id, 1);
                        road = FindRoad(_selId);
                        bool remPtOk = road != null && road.pts.Length == rn0;
                        float rx0 = road.pts[0];
                        PushUndo("Move road point");
                        road.pts[0] = rx0 + 6f;
                        RebuildRoadLive(road);
                        Undo();
                        road = FindRoad(_selId);
                        bool dragPtOk = road != null && Mathf.Abs(road.pts[0] - rx0) < 0.001f;
                        SyncHandles();
                        int dotsN = _handles.Count;
                        bool dotsOk = dotsN == road.pts.Length / 2 + (road.pts.Length / 2 - 1);
                        ClearSelection();
                        ClearHandles();

                        // pick test: aim the camera at the placed object and raycast it
                        bool pickOk = false, pickByFallback = false;
                        var pickGo = GoOf(0, placed.id);
                        if (pickGo != null)
                        {
                            Vector3 c = pickGo.transform.position + Vector3.up * 2f;
                            var rs = pickGo.GetComponentsInChildren<Renderer>();
                            if (rs.Length > 0) { Bounds b = rs[0].bounds; for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds); c = b.center; }
                            _camPos = c + new Vector3(18f, 10f, -18f);
                            Vector3 dir = (c - _camPos).normalized;
                            _pitch = -Mathf.Asin(dir.y) * Mathf.Rad2Deg;
                            _yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
                            ApplyCamera();
                            Vector3 sp = _cam.WorldToScreenPoint(c);
                            var hit = ItemUnderCursor(new Vector3(sp.x, sp.y, 0f));
                            pickOk = hit != null && hit.kind == 0 && hit.id == placed.id;
                            pickByFallback = pickOk;
                        }

                            // existing map object pick / delete / undo test
                        bool bakedPick = false, bakedDel = false, bakedUndo = false;
                        if (_tb.FmEditorNearestBaked(_cursorPoint.x, _cursorPoint.z, 600f, out var bk))
                        {
                            Vector3 bc = bk.center;
                            Vector3 from = bc + new Vector3(bk.radius + 12f, bk.baseHalfH + 8f, -(bk.radius + 12f));
                            Ray bray = new Ray(from, (bc - from).normalized);
                            if (_tb.FmEditorPickBaked(bray, 900f, out var bp2) && bp2.kind == bk.kind && bp2.cell == bk.cell && bp2.index == bk.index)
                                bakedPick = true;
                            _selKind = 3 + bk.kind; _selId = bk.cell; _selIndex = bk.index; _mapPick = bk;
                            PushUndo("Delete map object");
                            var mo = EnsureMapOverride(bk.kind, bk.cell, bk.index);
                            mo.del = 1;
                            _tb.FmEditorSetData(_data);
                            _tb.FmEditorRebuildCellId(mo.cell);
                            bool gone = !_tb.FmEditorPickBaked(bray, 900f, out var bp3) || bp3.kind != bk.kind || bp3.cell != bk.cell || bp3.index != bk.index;
                            bakedDel = gone;
                            Undo();
                            bakedUndo = _tb.FmEditorPickBaked(bray, 900f, out var bp4) && bp4.kind == bk.kind && bp4.cell == bk.cell && bp4.index == bk.index;
                            ClearSelection();
                        }

                        // road objects and vegetation pick / delete / undo test
                        int vegFound = 0, vegPick = 0, vegDel = 0, vegUndo = 0;
                        foreach (int fk in new[] { 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 })
                        {
                            if (!_tb.FmEditorNearestBakedOfKind(_cursorPoint.x, _cursorPoint.z, 600f, fk, out var vk)) continue;
                            vegFound++;
                            Vector3 vc = vk.center;
                            Vector3 vfrom = vc + new Vector3(vk.radius + 10f, vk.baseHalfH + 6f, -(vk.radius + 10f));
                            Ray vray = new Ray(vfrom, (vc - vfrom).normalized);
                            if (_tb.FmEditorPickBaked(vray, 900f, out var vp) && vp.kind == vk.kind && vp.cell == vk.cell && vp.index == vk.index) vegPick++;
                            _selKind = 3 + vk.kind; _selId = vk.cell; _selIndex = vk.index; _mapPick = vk;
                            PushUndo("Delete map object");
                            var vmo = EnsureMapOverride(vk.kind, vk.cell, vk.index);
                            vmo.del = 1;
                            _tb.FmEditorSetData(_data);
                            _tb.FmEditorRebuildCellId(vmo.cell);
                            bool vgone = !_tb.FmEditorPickBaked(vray, 900f, out var vp2) || vp2.kind != vk.kind || vp2.cell != vk.cell || vp2.index != vk.index;
                            if (vgone) vegDel++;
                            Undo();
                            if (_tb.FmEditorPickBaked(vray, 900f, out var vp3) && vp3.kind == vk.kind && vp3.cell == vk.cell && vp3.index == vk.index) vegUndo++;
                            ClearSelection();
                        }
                        // baked map road: pick, width / length edit, undo
                        bool roadPickOk = false, roadWidthOk = false, roadLenOk = false, roadUndoOk = false;
                        int rCell = -1, rTri = -1; Vector3 rCent = default;
                        for (int ai = 0; ai < 25 && rCell < 0; ai++)
                        {
                            float ox = ((ai % 5) - 2) * 120f, oz = ((ai / 5) - 2) * 120f;
                            if (!_tb.FmEditorFindRoadTriangleNear(_cursorPoint.x + ox, _cursorPoint.z + oz, 170f, out int fc, out int ft, out Vector3 fcent, out _)) continue;
                            if (!_tb.FmEditorBakedRoadMetrics(fc, ft, out _, out float fl, out _, out _) || fl < 40f) continue;
                            rCell = fc; rTri = ft; rCent = fcent;
                        }
                        float dbgW0 = 0f, dbgL0 = 0f, dbgW1 = 0f, dbgL1 = 0f, dbgW2 = 0f, dbgL2 = 0f;
                        if (rCell >= 0)
                        {
                            ClearSelection();
                            Ray rray = new Ray(rCent + Vector3.up * 80f, Vector3.down);
                            if (_tb.FmEditorPickBakedRoad(rray, 400f, out var rpk0))
                            {
                                roadPickOk = rpk0.cell == rCell && rpk0.tri == rTri;
                                SelectBakedRoad(rpk0);
                                float w0 = _roadOrigW, l0 = _roadOrigL;
                                dbgW0 = w0; dbgL0 = l0;
                                BakedRoadSetWidth(w0 > 0.5f ? 12f / w0 : 1.5f);
                                BakedRoadSetLength(1.2f);
                                var edNow = FindBakedRoadEdit(_roadEditId);
                                _tb.FmEditorBakedRoadMetrics(edNow != null ? edNow.ribbon : null, rCell, rTri, out float wNow, out float lNow, out _, out _);
                                dbgW1 = wNow; dbgL1 = lNow;
                                roadWidthOk = w0 > 0.5f && Mathf.Abs(wNow - 12f) < 0.8f && Mathf.Abs(wNow - w0) > 0.5f;
                                roadLenOk = l0 > 5f && Mathf.Abs(lNow - l0 * 1.2f) < Mathf.Max(2f, l0 * 0.03f);
                                Undo();
                                Undo();
                                var edBack = FindBakedRoadEdit(_roadEditId);
                                _tb.FmEditorBakedRoadMetrics(edBack != null ? edBack.ribbon : null, rCell, rTri, out float wBack, out float lBack, out _, out _);
                                dbgW2 = wBack; dbgL2 = lBack;
                                roadUndoOk = Mathf.Abs(wBack - w0) < 0.4f && Mathf.Abs(lBack - l0) < 1f;
                                ClearSelection();
                            }
                        }
                        // every road pick must resolve to a real ribbon
                        int roadScanTotal = 0, roadScanOk = 0, roadScanResolved = 0;
                        for (int ai = 0; ai < 25; ai++)
                        {
                            float ox = ((ai % 5) - 2) * 120f, oz = ((ai / 5) - 2) * 120f;
                            if (!_tb.FmEditorFindRoadTriangleNear(_cursorPoint.x + ox, _cursorPoint.z + oz, 170f, out int sc2, out int st2, out _, out _)) continue;
                            roadScanTotal++;
                            var rr = _tb.FmEditorCollectBakedRoadRibbon(sc2, st2, out float sw2, out float sl2);
                            if (rr != null && rr.Length > 0 && sw2 > 0f) roadScanOk++;
                            int qc = sc2, qt = st2;
                            if (_tb.FmEditorResolveBakedRoadSeed(ref qc, ref qt) && _tb.FmEditorCollectBakedRoadRibbon(qc, qt, out _, out float rl2) != null && rl2 >= 4f) roadScanResolved++;
                        }
                        Debug.Log($"FULLMAPEDITOR3D TEST roadDbg cell={rCell} tri={rTri} w0={dbgW0:0.00} l0={dbgL0:0.0} w1={dbgW1:0.00} l1={dbgL1:0.0} w2={dbgW2:0.00} l2={dbgL2:0.0} roadScan={roadScanOk}/{roadScanTotal} roadResolved={roadScanResolved}");
                        // M map overlay: overview paint + tile bounds + tile teleport
                        bool mapPainter = true;
                        try
                        {
                            var mpx = new Color32[128 * 128];
                            mapPainter = _tb.PaintFullMapOverview(mpx, 128, out _, out _, out _);
                        }
                        catch { mapPainter = false; }
                        bool mapTiles = true;
                        for (int rr = 0; rr < 6; rr++)
                            for (int cc = 0; cc < 4; cc++)
                            {
                                string tid = ((char)('A' + rr)).ToString() + (cc + 1);
                                if (!_tb.FullMapTileBounds(tid, out float tx0, out float tx1, out float tz0, out float tz1) || tx1 <= tx0 || tz1 <= tz0) mapTiles = false;
                            }
                        bool mapTp = _tb.TryTeleportPointInTile("E2", Vector3.forward, out var mtp, out _);
                        string mapTpTile = mapTp ? _tb.FullMapTileAt(mtp) : "";
                        Debug.Log($"FULLMAPEDITOR3D TEST history undo={undoOk} redo={redoOk} paste={pasteOk} cut={cutOk} cutUndo={cutUndoOk} pasteUndo={pasteUndoOk} pasteRedo={pasteRedoOk} cutRedo={cutRedoOk} terrain={terrainUndoOk} addPt={addPtOk} remPt={remPtOk} dragPt={dragPtOk} dots={dotsOk} dotsN={dotsN} pick={pickOk} pickFallback={pickByFallback} bakedPick={bakedPick} bakedDel={bakedDel} bakedUndo={bakedUndo} vegFound={vegFound} vegPick={vegPick} vegDel={vegDel} vegUndo={vegUndo} roadPick={roadPickOk} roadWidth={roadWidthOk} roadLen={roadLenOk} roadUndo={roadUndoOk} mapPainter={mapPainter} mapTiles={mapTiles} mapTp={mapTp} mapTpTile={mapTpTile} h0={h0:0.00} h1={h1:0.00} h2={h2:0.00} h3={h3:0.00}");
                        _testStep = 3; _testT = 0f;
                        break;
                    }
                case 3:
                    {
                        string path = Path.Combine(Application.streamingAssetsPath, "fullmap_edits_editorTest.json");
                        SaveEdits(path);
                        bool exists = File.Exists(path);
                        string json = exists ? File.ReadAllText(path) : "";
                        Debug.Log($"FULLMAPEDITOR3D TEST save exists={exists} bytes={json.Length} hasObject={json.Contains(_selectedModel ?? "TreesPack/Tree_average_lush")} hasPatch={json.Contains("heightPatches")}");
                        _testStep = 99; _testT = 0f;
                        break;
                    }
                case 99:
                    if (_testT > 0.3f)
                    {
                        Debug.Log("FULLMAPEDITOR3D TEST DONE");
                        _testStep = 100;
                    }
                    break;
                case 100:
                    Application.Quit();
                    _testStep = 101;
                    break;
            }
        }

        // ------------------------------------------------------------------
        // IMGUI (styled)
        // ------------------------------------------------------------------
        static readonly Color ColInk = new Color32(16, 21, 28, 255);
        static readonly Color ColText = new Color32(223, 230, 240, 255);
        static readonly Color ColDim = new Color32(174, 188, 205, 255);
        static readonly Color ColAccent = new Color32(255, 176, 32, 255);

        Texture2D _tPanel, _tCard, _tBtn, _tBtnHover, _tBtnOn, _tBtnAccent, _tBtnAccentHi, _tBtnDanger, _tBtnDangerHi, _tField, _tFieldFocus, _tRow, _tRowHover, _tRowOn, _tTrack, _tThumb;
        GUIStyle _stPanel, _stCard, _stTitle, _stBrand, _stCaption, _stLabel, _stDim, _stSmall, _stTool, _stBtn, _stBtnAccent, _stBtnDanger, _stRow, _stRowOn, _stField, _stScroll, _stSlider, _stThumb, _stRule;
        bool _stylesReady;

        static Texture2D RoundTex(int w, int h, int r, Color fill, Color border, float borderW)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
            };
            var px = new Color[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float dx = Mathf.Min(x + 0.5f, w - x - 0.5f), dy = Mathf.Min(y + 0.5f, h - y - 0.5f);
                    float dist;
                    if (dx < r && dy < r)
                    {
                        float ex = r - dx, ey = r - dy;
                        dist = r - Mathf.Sqrt(ex * ex + ey * ey);
                    }
                    else dist = Mathf.Min(dx, dy);
                    float cov = Mathf.Clamp01(dist + 0.5f);
                    Color c = dist < borderW ? border : fill;
                    c.a = (dist < borderW ? border.a : fill.a) * cov;
                    px[y * w + x] = c;
                }
            t.SetPixels(px); t.Apply();
            return t;
        }

        GUIStyle MakeBox(Texture2D tex, int slice, int padX, int padY)
        {
            var s = new GUIStyle { richText = true, clipping = TextClipping.Clip };
            s.normal.background = tex;
            s.border = new RectOffset(slice, slice, slice, slice);
            s.padding = new RectOffset(padX, padX, padY, padY);
            s.margin = new RectOffset(0, 0, 0, 0);
            return s;
        }

        GUIStyle MakeBtn(Texture2D n, Texture2D h, Texture2D a, Color tc, Color tch, Color tcon, int fs, bool bold)
        {
            var s = new GUIStyle
            {
                richText = true, alignment = TextAnchor.MiddleCenter, fontSize = fs,
                fontStyle = bold ? FontStyle.Bold : FontStyle.Normal, clipping = TextClipping.Clip
            };
            s.normal.background = n; s.hover.background = h; s.active.background = a; s.focused.background = n;
            s.onNormal.background = a; s.onHover.background = a; s.onActive.background = a; s.onFocused.background = a;
            s.border = new RectOffset(7, 7, 7, 7);
            s.margin = new RectOffset(3, 3, 3, 3);
            s.padding = new RectOffset(8, 8, 4, 4);
            s.normal.textColor = tc; s.focused.textColor = tc;
            s.hover.textColor = tch; s.active.textColor = tch;
            s.onNormal.textColor = tcon; s.onHover.textColor = tcon; s.onActive.textColor = tcon; s.onFocused.textColor = tcon;
            return s;
        }

        void EnsureStyles()
        {
            if (_stylesReady) return;
            _stylesReady = true;
            Color panel = new Color(0.055f, 0.070f, 0.098f, 0.95f), panelB = new Color(0.16f, 0.20f, 0.27f, 0.95f);
            Color card = new Color(0.085f, 0.108f, 0.150f, 0.95f), cardB = new Color(0.19f, 0.24f, 0.32f, 0.95f);
            Color btn = new Color(0.145f, 0.180f, 0.245f, 0.98f), btnB = new Color(0.25f, 0.31f, 0.41f, 1f);
            Color btnH = new Color(0.20f, 0.25f, 0.34f, 1f), btnHB = new Color(0.36f, 0.45f, 0.58f, 1f);
            Color acc = new Color(1f, 0.69f, 0.13f, 1f), accB = new Color(1f, 0.85f, 0.45f, 1f), accH = new Color(1f, 0.78f, 0.30f, 1f);
            Color dng = new Color(0.66f, 0.21f, 0.17f, 1f), dngB = new Color(0.90f, 0.36f, 0.30f, 1f), dngH = new Color(0.79f, 0.28f, 0.22f, 1f);
            Color fld = new Color(0.035f, 0.047f, 0.068f, 1f), fldB = new Color(0.16f, 0.20f, 0.27f, 1f);
            Color row = new Color(0.105f, 0.135f, 0.185f, 0.9f), rowH = new Color(0.155f, 0.195f, 0.265f, 0.95f), rowB = new Color(0.19f, 0.24f, 0.32f, 0.95f);
            Color sel = new Color(0.12f, 0.34f, 0.48f, 1f), selB = new Color(0.24f, 0.62f, 0.85f, 1f);

            _tPanel = RoundTex(48, 48, 14, panel, panelB, 1.4f);
            _tCard = RoundTex(48, 48, 14, card, cardB, 1.4f);
            _tBtn = RoundTex(32, 32, 9, btn, btnB, 1.2f);
            _tBtnHover = RoundTex(32, 32, 9, btnH, btnHB, 1.2f);
            _tBtnOn = RoundTex(32, 32, 9, acc, accB, 1.2f);
            _tBtnAccent = RoundTex(32, 32, 9, acc, accB, 1.2f);
            _tBtnAccentHi = RoundTex(32, 32, 9, accH, accB, 1.2f);
            _tBtnDanger = RoundTex(32, 32, 9, dng, dngB, 1.2f);
            _tBtnDangerHi = RoundTex(32, 32, 9, dngH, dngB, 1.2f);
            _tField = RoundTex(24, 24, 7, fld, fldB, 1.2f);
            _tFieldFocus = RoundTex(24, 24, 7, fld, acc, 1.4f);
            _tRow = RoundTex(24, 24, 7, row, rowB, 1.0f);
            _tRowHover = RoundTex(24, 24, 7, rowH, rowB, 1.0f);
            _tRowOn = RoundTex(24, 24, 7, sel, selB, 1.2f);
            _tTrack = RoundTex(12, 12, 6, fld, fldB, 1.0f);
            _tThumb = RoundTex(18, 18, 9, acc, accB, 1.4f);

            _stPanel = MakeBox(_tPanel, 15, 14, 12);
            _stCard = MakeBox(_tCard, 15, 14, 12);

            _stBrand = new GUIStyle { richText = true, fontSize = 11, fontStyle = FontStyle.Bold };
            _stBrand.normal.textColor = ColAccent;
            _stTitle = new GUIStyle { richText = true, fontSize = 19, fontStyle = FontStyle.Bold };
            _stTitle.normal.textColor = ColText;
            _stCaption = new GUIStyle { richText = true, fontSize = 10, fontStyle = FontStyle.Bold, margin = new RectOffset(2, 2, 8, 3) };
            _stCaption.normal.textColor = ColDim;
            _stLabel = new GUIStyle { richText = true, fontSize = 13, wordWrap = true, margin = new RectOffset(2, 2, 2, 2) };
            _stLabel.normal.textColor = ColText;
            _stDim = new GUIStyle { richText = true, fontSize = 12, wordWrap = true, margin = new RectOffset(2, 2, 2, 2) };
            _stDim.normal.textColor = ColDim;
            _stSmall = new GUIStyle { richText = true, fontSize = 11, wordWrap = true, margin = new RectOffset(2, 2, 1, 1) };
            _stSmall.normal.textColor = ColDim;

            _stTool = MakeBtn(_tBtn, _tBtnHover, _tBtnOn, ColText, Color.white, ColInk, 14, true);
            _stBtn = MakeBtn(_tBtn, _tBtnHover, _tBtnHover, ColText, Color.white, Color.white, 12, false);
            _stBtnAccent = MakeBtn(_tBtnAccent, _tBtnAccentHi, _tBtnAccentHi, ColInk, ColInk, ColInk, 13, true);
            _stBtnDanger = MakeBtn(_tBtnDanger, _tBtnDangerHi, _tBtnDangerHi, Color.white, Color.white, Color.white, 12, true);
            _stRow = MakeBtn(_tRow, _tRowHover, _tRowOn, ColText, Color.white, Color.white, 12, false);
            _stRowOn = MakeBtn(_tRowOn, _tRowOn, _tRowOn, Color.white, Color.white, Color.white, 12, true);
            _stRow.border = new RectOffset(6, 6, 6, 6); _stRow.padding = new RectOffset(8, 8, 3, 3); _stRow.alignment = TextAnchor.MiddleLeft;
            _stRowOn.border = new RectOffset(6, 6, 6, 6); _stRowOn.padding = new RectOffset(8, 8, 3, 3); _stRowOn.alignment = TextAnchor.MiddleLeft;

            _stField = new GUIStyle
            {
                richText = false, fontSize = 13, alignment = TextAnchor.MiddleLeft,
                border = new RectOffset(8, 8, 8, 8), padding = new RectOffset(8, 8, 5, 5),
                margin = new RectOffset(0, 0, 2, 2)
            };
            _stField.normal.background = _tField; _stField.normal.textColor = ColText;
            _stField.focused.background = _tFieldFocus; _stField.focused.textColor = ColText;
            _stField.hover.background = _tField; _stField.hover.textColor = ColText;
            _stScroll = MakeBox(_tField, 8, 4, 4);
            _stSlider = new GUIStyle { fixedHeight = 14f };
            _stSlider.normal.background = _tTrack; _stSlider.hover.background = _tTrack; _stSlider.active.background = _tTrack;
            _stSlider.border = new RectOffset(6, 6, 6, 6); _stSlider.margin = new RectOffset(2, 2, 4, 4);
            _stThumb = new GUIStyle { fixedWidth = 16f, fixedHeight = 16f };
            _stThumb.normal.background = _tThumb; _stThumb.hover.background = _tThumb; _stThumb.active.background = _tThumb;
            _stThumb.border = new RectOffset(9, 9, 9, 9);
            _stRule = new GUIStyle { fixedHeight = 1f, stretchWidth = true };
            _stRule.normal.background = RoundTex(8, 8, 2, new Color(0.24f, 0.30f, 0.40f, 1f), new Color(0.24f, 0.30f, 0.40f, 1f), 0f);
        }

        void Rule()
        {
            GUILayout.Space(4f);
            GUILayout.Box(GUIContent.none, _stRule, GUILayout.Height(1f), GUILayout.ExpandWidth(true));
            GUILayout.Space(4f);
        }

        float UiSlider(float v, float min, float max)
        {
            return GUILayout.HorizontalSlider(v, min, max, _stSlider, _stThumb, GUILayout.Height(18f));
        }

        void ToolButton(Tool t, string name, string key)
        {
            bool on = _tool == t;
            string label = name + "  <size=10><color=" + (on ? "#10151c" : "#8b97a8") + ">" + key + "</color></size>";
            bool res = GUILayout.Toggle(on, label, _stTool, GUILayout.Height(36f), GUILayout.ExpandWidth(true));
            if (res && !on)
            {
                _tool = t;
                CancelDraft();
            }
        }

        string SelText()
        {
            if (_selKind < 0) return "<color=#8b97a8>nothing</color>";
            if (_selKind == 0) { var o = FindObj(_selId); return o != null ? $"<color=#ffb020>object #{o.id}</color>  {o.model}" : "nothing"; }
            if (_selKind == 1) { var r = FindRoad(_selId); return r != null ? $"<color=#ffb020>road #{r.id}</color>  {(r.pts != null ? r.pts.Length / 2 : 0)} points" : "nothing"; }
            if (_selKind == 2) { var t = FindTex(_selId); return t != null ? $"<color=#ffb020>ground patch #{t.id}</color>  {t.tex}" : "nothing"; }
            if (_selKind == 3) return $"<color=#ffb020>map building</color>  cell {_selId} #{_selIndex}";
            if (_selKind == SelBakedRoad) return $"<color=#ffb020>map road</color>  cell {_roadPick.cell}";
            return $"<color=#ffb020>map tree</color>  cell {_selId} #{_selIndex}";
        }

        void OnGUI()
        {
            if (_tb == null || _testMode || _cam == null) return;
            EnsureStyles();
            _uiScale = Mathf.Max(1f, Screen.height / 820f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(_uiScale, _uiScale, 1f));
            GUI.color = Color.white;
            float sw = Screen.width / _uiScale, sh = Screen.height / _uiScale;

            // ---------- left panel ----------
            float lw = 340f;
            var leftBox = new Rect(10f, 10f, lw, Mathf.Max(360f, sh - 20f));
            _leftRect = new Rect(0f, 0f, lw + 20f, sh);
            GUI.Box(leftBox, GUIContent.none, _stPanel);
            GUILayout.BeginArea(new Rect(leftBox.x + 12f, leftBox.y + 10f, leftBox.width - 24f, leftBox.height - 20f));
            GUILayout.Label("KARERA SPEC", _stBrand);
            GUILayout.Label("FullMap 3D Editor", _stTitle);
            Rule();

            GUILayout.Label("TOOLS", _stCaption);
            GUILayout.BeginHorizontal();
            ToolButton(Tool.Fly, "Fly", "1");
            ToolButton(Tool.Select, "Select", "2");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            ToolButton(Tool.Place, "Place", "3");
            ToolButton(Tool.Terrain, "Terrain", "4");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            ToolButton(Tool.Road, "Road", "5");
            ToolButton(Tool.Delete, "Delete", "6");
            GUILayout.EndHorizontal();

            GUILayout.Label("EDIT", _stCaption);
            GUILayout.BeginHorizontal();
            bool ge = GUI.enabled;
            GUI.enabled = _undo.Count > 0;
            if (GUILayout.Button("Undo  " + _undo.Count, _stBtn, GUILayout.Height(30f))) Undo();
            GUI.enabled = _redo.Count > 0;
            if (GUILayout.Button("Redo  " + _redo.Count, _stBtn, GUILayout.Height(30f))) Redo();
            GUI.enabled = ge;
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUI.enabled = _selKind >= 0;
            if (GUILayout.Button("Copy", _stBtn, GUILayout.Height(28f))) CopySelected();
            if (GUILayout.Button("Cut", _stBtn, GUILayout.Height(28f))) CutSelected();
            GUI.enabled = ge;
            if (GUILayout.Button("Paste", _stBtn, GUILayout.Height(28f))) PasteClipboard();
            GUILayout.EndHorizontal();
            Rule();

            if (_tool == Tool.Fly)
            {
                GUILayout.Label("FLY THE CAMERA", _stCaption);
                GUILayout.Label("W A S D  move     Q / E  down / up\nHold right mouse button  look around\nArrow keys  look     Shift  fast     Ctrl  slow", _stLabel);
                GUILayout.Space(6f);
                GUILayout.Label($"Fly speed   <b>{_flySpeed:0} m/s</b>", _stLabel);
                _flySpeed = Mathf.Round(UiSlider(_flySpeed, 2f, 900f));
                GUILayout.Label("Mouse wheel also changes fly speed.", _stDim);
            }
            else if (_tool == Tool.Select)
            {
                GUILayout.Label("SELECT & EDIT", _stCaption);
                DrawSelectPanel();
            }
            else if (_tool == Tool.Place)
            {
                GUILayout.Label("PLACE A MODEL", _stCaption);
                GUILayout.Label("Pick a model below. Its live preview follows the cursor. Left-click to place it; it faces the camera direction.", _stLabel);
                GUILayout.Label("<color=#55d8f2>CYAN RING = PREVIEW FOOTPRINT</color>", _stSmall);
                GUILayout.Space(4f);
                GUILayout.BeginHorizontal();
                GUILayout.Label("Search", _stLabel, GUILayout.Width(52f));
                GUI.SetNextControlName("ModelSearch");
                _modelFilter = GUILayout.TextField(_modelFilter, _stField);
                GUILayout.EndHorizontal();
                GUILayout.Space(3f);
                GUILayout.Label("Selected model:  <b><color=#ffb020>" + (_selectedModel ?? "(none)") + "</color></b>", _stLabel);
                GUILayout.Space(3f);
                float listH = Mathf.Max(160f, sh - 560f);
                _modelScroll = GUILayout.BeginScrollView(_modelScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, _stScroll, GUILayout.Height(listH));
                string flt = _modelFilter == null ? "" : _modelFilter.Trim().ToLowerInvariant();
                int shown = 0;
                foreach (var id in _models)
                {
                    if (flt.Length > 0 && id.ToLowerInvariant().IndexOf(flt, StringComparison.Ordinal) < 0) continue;
                    shown++;
                    string shortName = id.Contains("/") ? id.Substring(id.IndexOf('/') + 1) : id;
                    if (GUILayout.Button(shortName, id == _selectedModel ? _stRowOn : _stRow, GUILayout.Height(24f))) _selectedModel = id;
                }
                if (shown == 0) GUILayout.Label("No model matches.", _stDim);
                GUILayout.EndScrollView();
            }
            else if (_tool == Tool.Terrain)
            {
                GUILayout.Label("SCULPT TERRAIN", _stCaption);
                GUILayout.Label("Drag on the ground to sculpt. Hold still to build slowly. Ctrl inverts Raise / Lower.", _stLabel);
                GUILayout.Space(2f);
                GUILayout.Label("BRUSH", _stCaption);
                GUILayout.BeginHorizontal();
                if (GUILayout.Toggle(_terrainMode == TerrainMode.Raise, "Raise", _stTool, GUILayout.Height(28f))) _terrainMode = TerrainMode.Raise;
                if (GUILayout.Toggle(_terrainMode == TerrainMode.Lower, "Lower", _stTool, GUILayout.Height(28f))) _terrainMode = TerrainMode.Lower;
                if (GUILayout.Toggle(_terrainMode == TerrainMode.Smooth, "Smooth", _stTool, GUILayout.Height(28f))) _terrainMode = TerrainMode.Smooth;
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                if (GUILayout.Toggle(_terrainMode == TerrainMode.Flatten, "Flatten", _stTool, GUILayout.Height(28f))) _terrainMode = TerrainMode.Flatten;
                if (GUILayout.Toggle(_terrainMode == TerrainMode.Noise, "Noise", _stTool, GUILayout.Height(28f))) _terrainMode = TerrainMode.Noise;
                if (GUILayout.Toggle(_terrainMode == TerrainMode.Terrace, "Terrace", _stTool, GUILayout.Height(28f))) _terrainMode = TerrainMode.Terrace;
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                if (GUILayout.Toggle(_terrainMode == TerrainMode.Sharpen, "Sharpen", _stTool, GUILayout.Height(28f))) _terrainMode = TerrainMode.Sharpen;
                GUILayout.EndHorizontal();
                GUILayout.Space(2f);
                GUILayout.Label("EDGE FALLOFF", _stCaption);
                GUILayout.BeginHorizontal();
                if (GUILayout.Toggle(_brushFalloff == BrushFalloff.Soft, "Soft", _stTool, GUILayout.Height(26f))) _brushFalloff = BrushFalloff.Soft;
                if (GUILayout.Toggle(_brushFalloff == BrushFalloff.Linear, "Linear", _stTool, GUILayout.Height(26f))) _brushFalloff = BrushFalloff.Linear;
                if (GUILayout.Toggle(_brushFalloff == BrushFalloff.Plateau, "Plateau", _stTool, GUILayout.Height(26f))) _brushFalloff = BrushFalloff.Plateau;
                GUILayout.EndHorizontal();
                GUILayout.Space(4f);
                string brushNote = _brushRadius < GridStep ? "  <color=#8b97a8>(one 25 m ground cell)</color>" : "";
                GUILayout.Label($"Brush size   <b>{_brushRadius:0} m</b>{brushNote}", _stLabel);
                _brushRadius = Mathf.Round(UiSlider(_brushRadius, 10f, 800f));
                GUILayout.Label($"Strength   <b>{_strength:0} m/s</b>", _stLabel);
                _strength = Mathf.Round(UiSlider(_strength, 2f, 100f));
                if (_terrainMode == TerrainMode.Noise)
                {
                    GUILayout.Label($"Noise size   <b>{_noiseSize:0} m</b>", _stLabel);
                    _noiseSize = Mathf.Round(UiSlider(_noiseSize, 40f, 600f));
                }
                else if (_terrainMode == TerrainMode.Terrace)
                {
                    GUILayout.Label($"Terrace step   <b>{_terraceStep:0} m</b>", _stLabel);
                    _terraceStep = Mathf.Round(UiSlider(_terraceStep, 4f, 80f));
                }
                else if (_terrainMode == TerrainMode.Flatten)
                {
                    GUILayout.Label($"Target height   <b>{_flattenH:0.0} m</b> (at mouse down)", _stLabel);
                }
                GUILayout.Space(4f);
                string help;
                switch (_terrainMode)
                {
                    case TerrainMode.Lower: help = "Lower: pull ground down (Ctrl raises)."; break;
                    case TerrainMode.Smooth: help = "Smooth: soften bumps and sharp edges."; break;
                    case TerrainMode.Flatten: help = "Flatten: level ground to the clicked height."; break;
                    case TerrainMode.Noise: help = "Noise: natural bumps. Noise size = bump width."; break;
                    case TerrainMode.Terrace: help = "Terrace: flat steps. Terrace step = step height."; break;
                    case TerrainMode.Sharpen: help = "Sharpen: pull ridges out (opposite of Smooth)."; break;
                    default: help = "Raise: push ground up (Ctrl lowers). Big brush builds hills."; break;
                }
                GUILayout.Label(help, _stDim);
                GUILayout.Label("White ring = pointer. Inner ring = falloff shoulder. Small brushes edit one 25 m ground cell.", _stSmall);
            }
            else if (_tool == Tool.Road)
            {
                GUILayout.Label("DRAW A ROAD", _stCaption);
                GUILayout.Label("Left-click the ground to add road points. Enter or Finish builds the road. Backspace removes the last point. Esc cancels.", _stLabel);
                GUILayout.Space(4f);
                GUILayout.Label($"Road width   <b>{_roadWidth:0.#} m</b>", _stLabel);
                _roadWidth = Mathf.Round(UiSlider(_roadWidth, 3f, 24f));
                GUILayout.Space(2f);
                GUILayout.Label($"Draft points: <b>{_draft.Count}</b>", _stLabel);
                GUILayout.BeginHorizontal();
                GUI.enabled = _draft.Count >= 2;
                if (GUILayout.Button("Finish road  (Enter)", _stBtnAccent, GUILayout.Height(30f))) FinishRoad();
                GUI.enabled = _draft.Count > 0;
                if (GUILayout.Button("Cancel  (Esc)", _stBtn, GUILayout.Height(30f))) CancelDraft();
                GUI.enabled = ge;
                GUILayout.EndHorizontal();
                Rule();
                GUILayout.Label("GROUND PATCH (OPTIONAL)", _stCaption);
                GUILayout.Label($"Patch size   <b>{_texSize:0} m</b>", _stLabel);
                _texSize = Mathf.Round(UiSlider(_texSize, 5f, 200f));
                _texScroll = GUILayout.BeginScrollView(_texScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, _stScroll, GUILayout.Height(140f));
                foreach (var tx in _textures)
                {
                    string tn = tx.Replace("Textures/", "");
                    if (GUILayout.Button(tn, tx == _selectedTexture ? _stRowOn : _stRow, GUILayout.Height(24f))) _selectedTexture = tx;
                }
                GUILayout.EndScrollView();
                GUILayout.Space(4f);
                if (GUILayout.Button("Place ground patch at cursor", _stBtn, GUILayout.Height(28f))) PlaceTexture();
            }
            else if (_tool == Tool.Delete)
            {
                GUILayout.Label("DELETE ITEMS", _stCaption);
                GUILayout.Label("Left-click an editor object, road or ground patch to remove it. Ctrl+Z brings it back.", _stLabel);
            }

            GUILayout.FlexibleSpace();
            Rule();
            GUILayout.Label("<b>M</b> Full map · teleport\n<b>F5</b> Save     <b>Ctrl+Z</b> Undo     <b>Ctrl+Y</b> Redo\n<b>Ctrl+C / X / V</b> Copy / Cut / Paste", _stSmall);
            GUILayout.Label($"Camera  x {_camPos.x:0}   z {_camPos.z:0}   h {_camPos.y:0} m", _stSmall);
            GUILayout.EndArea();

            // ---------- right card: save + info ----------
            float rw = 330f, rh = 214f;
            var rr = new Rect(sw - rw - 10f, 10f, rw, Mathf.Min(rh, sh - 20f));
            _rightRect = rr;
            GUI.Box(rr, GUIContent.none, _stCard);
            GUILayout.BeginArea(new Rect(rr.x + 12f, rr.y + 10f, rr.width - 24f, rr.height - 20f));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Save to game  (F5)", _stBtnAccent, GUILayout.Height(36f))) SaveEdits();
            if (GUILayout.Button("Quit", _stBtnDanger, GUILayout.Height(36f), GUILayout.Width(66f))) Application.Quit();
            GUILayout.EndHorizontal();
            GUILayout.Space(4f);
            if (!string.IsNullOrEmpty(_status))
            {
                bool fresh = Time.unscaledTime < _statusUntil;
                                    GUILayout.Label((fresh ? "<color=#74e0a0>" : "<color=#aebccd>") + _status + "</color>", _stSmall);
            }
            Rule();
            if (_cursorOnGround)
                GUILayout.Label($"Cursor   <b>x {_cursorPoint.x:0}   z {_cursorPoint.z:0}   ground {_cursorPoint.y:0.0} m</b>", _stSmall);
            else
                GUILayout.Label("Cursor   <color=#ff8a65>no ground under pointer</color>", _stSmall);
            GUILayout.Label($"Map   <b>{_data.objects.Length}</b> objects   <b>{_data.roads.Length}</b> roads   <b>{_data.textures.Length}</b> ground patches", _stSmall);
            GUILayout.Label("Selected   " + SelText(), _stSmall);
            GUILayout.EndArea();

            if (_mapOpen) DrawMapOverlay(sw, sh);

            _typing = GUI.GetNameOfFocusedControl() == "ModelSearch";
        }

        // ------------------------------------------------------------------
        // full map overlay (M): 24 tiles A1..F4, click a tile to teleport
        // ------------------------------------------------------------------
        void EnsureMapTexture()
        {
            if (_mapTex != null) return;
            const int s = 1024;
            var px = new Color32[s * s];
            if (!_tb.PaintFullMapOverview(px, s, out _mapMinX, out _mapMinZ, out _mapSpanM))
            {
                SetStatus("Map is not ready yet.", 2f);
                return;
            }
            _mapTex = new Texture2D(s, s, TextureFormat.RGBA32, false)
            {
                name = "EditorFullMapOverview",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            _mapTex.SetPixels32(px);
            _mapTex.Apply(false);
        }

        void ToggleMap()
        {
            if (_mapOpen) { _mapOpen = false; return; }
            EnsureMapTexture();
            if (_mapTex == null) return;
            _mapOpen = true;
            _dragItem = null;
            _dragBaked = false;
            _sculpting = false;
        }

        void TeleportToTile(string tid)
        {
            if (!_tb.TryTeleportPointInTile(tid, Vector3.forward, out Vector3 pos, out Vector3 fwd))
            {
                SetStatus($"No road found in tile {tid}.", 2.5f);
                return;
            }
            Vector3 f = new Vector3(fwd.x, 0f, fwd.z);
            if (f.sqrMagnitude < 0.01f) f = Vector3.forward;
            f.Normalize();
            _yaw = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
            _pitch = 14f;
            _camPos = new Vector3(pos.x, pos.y, pos.z) - f * 80f + Vector3.up * 42f;
            ApplyCamera();
            _tb.FullMapSnap(pos);
            _mapOpen = false;
            SetStatus($"Teleported to tile {tid}.", 3f);
        }

        static void DrawRectOutline(Rect r, Color c, float t)
        {
            Color old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, t), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x, r.yMax - t, r.width, t), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x, r.y, t, r.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.xMax - t, r.y, t, r.height), Texture2D.whiteTexture);
            GUI.color = old;
        }

        void DrawMapOverlay(float sw, float sh)
        {
            if (_mapTex == null) { _mapOpen = false; return; }
            // Modal dark backdrop.
            GUI.color = new Color(0.01f, 0.014f, 0.02f, 0.86f);
            GUI.DrawTexture(new Rect(0f, 0f, sw, sh), Texture2D.whiteTexture);
            GUI.color = Color.white;

            float panelW = Mathf.Min(sw - 30f, 1180f);
            float panelH = Mathf.Min(sh - 30f, 820f);
            float px = (sw - panelW) * 0.5f, py = (sh - panelH) * 0.5f;
            var panel = new Rect(px, py, panelW, panelH);
            GUI.Box(panel, GUIContent.none, _stCard);

            GUI.color = Color.white;
            GUI.Label(new Rect(panel.x + 20f, panel.y + 12f, 700f, 30f),
                "FULL MAP  <size=14><color=#8b97a8>— click a tile to teleport there</color></size>", _stTitle);
            GUI.Label(new Rect(panel.x + 20f, panel.y + 42f, 760f, 20f),
                "24 tiles (A1–F4) · north is up · the yellow tile is where the camera is now · M or Esc closes the map", _stDim);
            string cur = _tb.FullMapTileAt(_camPos);
            if (string.IsNullOrEmpty(cur)) cur = "—";
            GUI.Label(new Rect(panel.x + 20f, panel.y + 62f, 500f, 20f),
                "Camera tile:  <b><color=#ffb020>" + cur + "</color></b>", _stSmall);
            if (GUI.Button(new Rect(panel.x + panelW - 104f, panel.y + 14f, 84f, 30f), "Close", _stBtnDanger)) _mapOpen = false;

            float top = panel.y + 92f;
            float availH = panelH - 108f;
            float side = Mathf.Min(availH, panelW - 320f);
            var mapRect = new Rect(panel.x + 20f, top + (availH - side) * 0.5f, side, side);
            GUI.color = Color.white;
            GUI.DrawTexture(mapRect, _mapTex, ScaleMode.StretchToFill, false);

            // Tile cells (click to teleport) drawn over the map.
            for (int r = 0; r < 6; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    string tid = ((char)('A' + r)).ToString() + (c + 1);
                    if (!_tb.FullMapTileBounds(tid, out float x0, out float x1, out float z0, out float z1)) continue;
                    float u0 = (x0 - _mapMinX) / _mapSpanM, u1 = (x1 - _mapMinX) / _mapSpanM;
                    float v0 = (z0 - _mapMinZ) / _mapSpanM, v1 = (z1 - _mapMinZ) / _mapSpanM;
                    float rx = mapRect.x + u0 * mapRect.width, rw = (u1 - u0) * mapRect.width;
                    float ry = mapRect.y + (1f - v1) * mapRect.height, rh = (v1 - v0) * mapRect.height;
                    var tr = new Rect(rx + 1.5f, ry + 1.5f, rw - 3f, rh - 3f);
                    bool isCur = tid == cur;
                    GUI.color = isCur ? new Color(1f, 0.69f, 0.13f, 0.22f) : new Color(0.02f, 0.03f, 0.05f, 0.12f);
                    GUI.DrawTexture(tr, Texture2D.whiteTexture);
                    GUI.color = Color.white;
                    DrawRectOutline(tr, isCur ? new Color(1f, 0.78f, 0.3f, 0.95f) : new Color(0.72f, 0.82f, 0.92f, 0.38f), isCur ? 2f : 1f);
                    var ls = new GUIStyle { alignment = TextAnchor.UpperLeft, fontSize = 14, fontStyle = FontStyle.Bold };
                    ls.normal.textColor = isCur ? new Color(1f, 0.86f, 0.42f, 1f) : new Color(0.9f, 0.95f, 1f, 0.78f);
                    GUI.Label(new Rect(tr.x + 6f, tr.y + 4f, tr.width, 20f), tid, ls);
                    if (GUI.Button(tr, GUIContent.none, GUIStyle.none))
                    {
                        TeleportToTile(tid);
                        return;
                    }
                }
            }

            // Camera marker on the map.
            float cu = (_camPos.x - _mapMinX) / _mapSpanM, cv = (_camPos.z - _mapMinZ) / _mapSpanM;
            if (cu >= 0f && cu <= 1f && cv >= 0f && cv <= 1f)
            {
                var mr = new Rect(mapRect.x + cu * mapRect.width - 5f, mapRect.y + (1f - cv) * mapRect.height - 5f, 10f, 10f);
                GUI.color = new Color(0.25f, 0.92f, 1f, 1f);
                GUI.DrawTexture(mr, Texture2D.whiteTexture);
                GUI.color = Color.white;
            }

            // Tile buttons next to the map (4 x 6, same as the in-game M map).
            float gx = mapRect.x + mapRect.width + 24f;
            float gw = panel.x + panelW - 20f - gx;
            if (gw > 120f)
            {
                GUI.Label(new Rect(gx, top, gw, 20f), "TELEPORT TO TILE", _stCaption);
                float bw = Mathf.Min(62f, (gw - 12f) / 4f), bh = 36f, bgap = 4f;
                for (int r = 0; r < 6; r++)
                {
                    for (int c = 0; c < 4; c++)
                    {
                        string tid = ((char)('A' + r)).ToString() + (c + 1);
                        var br = new Rect(gx + c * (bw + bgap), top + 26f + r * (bh + bgap), bw, bh);
                        if (GUI.Button(br, tid, tid == cur ? _stRowOn : _stRow))
                        {
                            TeleportToTile(tid);
                            return;
                        }
                    }
                }
                GUI.Label(new Rect(gx, top + 26f + 6f * (bh + bgap) + 8f, gw, 70f),
                    "Click a tile on the map or on a button.\nThe camera moves to the nearest road in that tile.", _stSmall);
            }
        }

        void PlaceTexture()
        {
            if (!_cursorOnGround) { SetStatus("Point the cursor at the ground first.", 2f); return; }
            if (string.IsNullOrEmpty(_selectedTexture)) { SetStatus("Pick a texture first.", 2f); return; }
            PushUndo("Texture");
            var t = new TrackBuilder.FmEditTexture { id = _nextId++, tex = _selectedTexture, x = _cursorPoint.x, z = _cursorPoint.z, size = _texSize, yaw = Mathf.Round(_yaw / 15f) * 15f };
            var l = new List<TrackBuilder.FmEditTexture>(_data.textures); l.Add(t); _data.textures = l.ToArray();
            RebuildTexLive(t);
            SetStatus($"Texture patch #{t.id} placed ({t.tex}).", 2f);
        }

        void DrawSelectPanel()
        {
            if (_selKind < 0)
            {
                GUILayout.Label("Click an item to select it. Drag it on the ground to move it. A cyan ring marks the selected item.", _stLabel);
                GUILayout.Space(4f);
                GUILayout.Label("Works on:", _stLabel);
                GUILayout.Label("- Trees, bushes, flowers, grass and rocks in the map\n- Buildings in the map\n- Road objects: cars, streetlights, poles, signs, railings, avenue trees\n- Roads in the map: click a road to change its width (Narrow / Medium / Large / Wide) and its length\n- Trees, buildings and props you placed with this editor\n- Roads: drag the road surface, or edit its dots\n- Ground patches", _stDim);
                return;
            }
            if (_selKind == SelBakedRoad)
            {
                var e = _roadEditId >= 0 ? FindBakedRoadEdit(_roadEditId) : null;
                float wMul = e != null && e.widthMul > 0.001f ? e.widthMul : 1f;
                float lMul = e != null && e.lengthMul > 0.001f ? e.lengthMul : 1f;
                float ow = _roadOrigW > 0.5f ? _roadOrigW : 7f, ol = _roadOrigL > 0.5f ? _roadOrigL : 100f;
                float curW = ow * wMul, curL = ol * lMul;
                GUILayout.Label($"<size=15><b><color=#ffb020>Map road</color></b></size>   cell {_roadPick.cell}", _stLabel);
                GUILayout.Label($"Width   <b>{curW:0.#} m</b>      Length   <b>{curL:0} m</b>", _stLabel);
                GUILayout.Label("WIDTH", _stCaption);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Narrow", Mathf.Abs(curW - 4.5f) < 0.5f ? _stRowOn : _stRow, GUILayout.Height(28f))) BakedRoadSetWidth(4.5f / ow);
                if (GUILayout.Button("Medium", Mathf.Abs(curW - 8f) < 0.5f ? _stRowOn : _stRow, GUILayout.Height(28f))) BakedRoadSetWidth(8f / ow);
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Large", Mathf.Abs(curW - 12f) < 0.5f ? _stRowOn : _stRow, GUILayout.Height(28f))) BakedRoadSetWidth(12f / ow);
                if (GUILayout.Button("Wide", Mathf.Abs(curW - 16f) < 0.5f ? _stRowOn : _stRow, GUILayout.Height(28f))) BakedRoadSetWidth(16f / ow);
                GUILayout.EndHorizontal();
                GUILayout.Label("LENGTH", _stCaption);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Shorter  -10%", _stBtn, GUILayout.Height(28f))) BakedRoadSetLength(lMul / 1.1f);
                if (GUILayout.Button("Longer  +10%", _stBtn, GUILayout.Height(28f))) BakedRoadSetLength(lMul * 1.1f);
                GUILayout.EndHorizontal();
                GUILayout.Label("Width presets: Narrow 4.5 m, Medium 8 m, Large 12 m, Wide 16 m. One road = the road between two junctions. Ctrl+Z = undo.", _stDim);
                GUILayout.Space(4f);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Reset road size", _stBtn, GUILayout.Height(28f))) BakedRoadReset();
                if (GUILayout.Button("Deselect", _stBtn, GUILayout.Height(28f))) ClearSelection();
                GUILayout.EndHorizontal();
                return;
            }
            if (_selKind >= 3)
            {
                if (_selIndex < 0) { ClearSelection(); return; }
                RecalcMapPick();
                string what = MapKindName(_selKind - 3) + " in the map";
                GUILayout.Label($"<size=15><b><color=#ffb020>{what}</color></b></size>", _stLabel);
                GUILayout.Label($"Position   <b>x {_mapPick.center.x:0.0}   z {_mapPick.center.z:0.0}</b>", _stLabel);
                GUILayout.Label($"Rotation   <b>{(_mapPick.yaw - _mapPick.baseYaw):0} deg</b>      Scale   <b>{(_mapPick.baseRadius > 0.001f ? _mapPick.radius / _mapPick.baseRadius : 1f):0.00}x</b>", _stLabel);
                GUILayout.Space(4f);
                bool propSel = _selKind == 5;
                GUILayout.Label(propSel
                    ? "Drag on the ground to move it.\nR / T  rotate     Delete removes it"
                    : "Drag on the ground to move it.\nR / T  rotate     F / G  smaller / bigger     Delete removes it", _stDim);
                GUILayout.Space(4f);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Rotate -15", _stBtn, GUILayout.Height(28f))) MapEditRotate(-15f);
                if (GUILayout.Button("Rotate +15", _stBtn, GUILayout.Height(28f))) MapEditRotate(15f);
                GUILayout.EndHorizontal();
                if (!propSel)
                {
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("Smaller", _stBtn, GUILayout.Height(28f))) MapEditScale(0.9f);
                    if (GUILayout.Button("Bigger", _stBtn, GUILayout.Height(28f))) MapEditScale(1.1f);
                    GUILayout.EndHorizontal();
                }
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Reset", _stBtn, GUILayout.Height(28f))) MapEditReset();
                if (GUILayout.Button("Delete", _stBtnDanger, GUILayout.Height(28f))) RemoveItem(_selKind, _selId);
                GUILayout.EndHorizontal();
                return;
            }
            if (_selKind == 0)
            {
                var o = FindObj(_selId);
                if (o == null) { ClearSelection(); return; }
                GUILayout.Label($"<size=15><b><color=#ffb020>Object #{o.id}</color></b></size>", _stLabel);
                GUILayout.Label(o.model, _stLabel);
                GUILayout.Space(2f);
                GUILayout.Label($"Position   <b>x {o.x:0.0}   z {o.z:0.0}</b>", _stLabel);
                GUILayout.Label($"Rotation   <b>{o.yaw:0} deg</b>      Scale   <b>{o.sx:0.00} x {o.sy:0.00} x {o.sz:0.00}</b>", _stLabel);
                GUILayout.Space(4f);
                GUILayout.Label("Drag on the ground to move.\nR / T  rotate     F / G  smaller / bigger     X  drop to ground", _stDim);
                GUILayout.Space(4f);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Rotate -15", _stBtn, GUILayout.Height(28f))) { PushUndo("Rotate"); o.yaw -= 15f; if (o.yaw < 0f) o.yaw += 360f; UpdateObjectGo(o); }
                if (GUILayout.Button("Rotate +15", _stBtn, GUILayout.Height(28f))) { PushUndo("Rotate"); o.yaw += 15f; if (o.yaw >= 360f) o.yaw -= 360f; UpdateObjectGo(o); }
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Smaller", _stBtn, GUILayout.Height(28f))) { PushUndo("Scale"); ScaleSelected(o, 0.9f); }
                if (GUILayout.Button("Bigger", _stBtn, GUILayout.Height(28f))) { PushUndo("Scale"); ScaleSelected(o, 1.1f); }
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Drop to ground", _stBtn, GUILayout.Height(28f))) { PushUndo("Drop"); o.y = 0f; UpdateObjectGo(o); }
                if (GUILayout.Button("Delete", _stBtnDanger, GUILayout.Height(28f))) RemoveItem(0, o.id);
                GUILayout.EndHorizontal();
            }
            else if (_selKind == 1)
            {
                var r = FindRoad(_selId);
                if (r == null) { ClearSelection(); return; }
                GUILayout.Label($"<size=15><b><color=#ffb020>Road #{r.id}</color></b></size>   {r.pts.Length / 2} points", _stLabel);
                GUILayout.Space(4f);
                GUILayout.Label("<b>Dots on the road:</b>", _stLabel);
                GUILayout.Label("- Drag an <color=#ffb020>amber dot</color> to move that point\n- Click a <color=#4dd9ff>blue dot</color> between points to add a point\n- Hold Alt and click an amber dot to remove it\n- Drag the road surface to move the whole road\n- Backspace removes the last point", _stDim);
                GUILayout.Space(6f);
                GUILayout.Label($"Road width   <b>{r.width:0.#} m</b>", _stLabel);
                float w = UiSlider(r.width, 3f, 24f);
                if (Mathf.Abs(w - r.width) > 0.01f)
                {
                    if (Time.unscaledTime - _lastSliderUndo > 0.6f) { PushUndo("Road width"); _lastSliderUndo = Time.unscaledTime; }
                    r.width = Mathf.Round(w * 2f) / 2f;
                    if (Time.unscaledTime - _lastRebuild > 0.12f) { _lastRebuild = Time.unscaledTime; RebuildRoadLive(r); }
                }
                GUILayout.Space(4f);
                if (GUILayout.Button("Delete road", _stBtnDanger, GUILayout.Height(28f))) RemoveItem(1, r.id);
            }
            else
            {
                var t = FindTex(_selId);
                if (t == null) { ClearSelection(); return; }
                GUILayout.Label($"<size=15><b><color=#ffb020>Ground patch #{t.id}</color></b></size>", _stLabel);
                GUILayout.Label(t.tex, _stLabel);
                GUILayout.Label($"Position   <b>x {t.x:0.0}   z {t.z:0.0}</b>   Size   <b>{t.size:0} m</b>   Rotation   <b>{t.yaw:0} deg</b>", _stLabel);
                GUILayout.Label("Drag on the ground to move.", _stDim);
                GUILayout.Space(4f);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Rotate -15", _stBtn, GUILayout.Height(28f))) { PushUndo("Edit"); t.yaw -= 15f; RebuildTexLive(t); }
                if (GUILayout.Button("Rotate +15", _stBtn, GUILayout.Height(28f))) { PushUndo("Edit"); t.yaw += 15f; RebuildTexLive(t); }
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Smaller", _stBtn, GUILayout.Height(28f))) { PushUndo("Edit"); t.size = Mathf.Max(4f, t.size * 0.85f); RebuildTexLive(t); }
                if (GUILayout.Button("Bigger", _stBtn, GUILayout.Height(28f))) { PushUndo("Edit"); t.size = Mathf.Min(400f, t.size * 1.15f); RebuildTexLive(t); }
                GUILayout.EndHorizontal();
                if (GUILayout.Button("Delete patch", _stBtnDanger, GUILayout.Height(28f))) RemoveItem(2, t.id);
            }
        }
    }
}
