using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace KareraSpec
{
    /// <summary>
    /// Full-screen loading overlay shown while the FullMap world loads.
    /// Left side: a lore slide (tag, title, body text). Right side: a live 3D
    /// model preview rendered to a RenderTexture by a private camera on its
    /// own layer. Every 30 s the lore text and the 3D model swipe to the next
    /// slide. Built in code like KareraUI (Inter fonts, uGUI). Never touches
    /// the game camera or the world.
    /// </summary>
    public class LoadingScreen : MonoBehaviour
    {
        const float SlideSeconds = 30f;
        const float SwipeSeconds = 0.55f;
        const int PreviewLayer = 31;
        static readonly Vector3 StagePos = new Vector3(0f, -2000f, 0f);

        struct SlideDef
        {
            public string tag, title, body;
            public int kind;    // 0 city low-rise, 1 car, 2 oak tree, 3 house
            public int variant;
        }

        static readonly SlideDef[] Slides =
        {
            new SlideDef
            {
                tag = "ENTERING QUIRINO PROVINCE", title = "THE BIG MAP", kind = 0, variant = 4,
                body = "A 20.8 by 28.2 kilometre slice of the Sierra Madre foothills, rebuilt from 24 survey tiles. Real roads, real slopes, real rivers."
            },
            new SlideDef
            {
                tag = "47.2 KM ROAD TRIP", title = "THE LONG ROAD", kind = 1, variant = 0,
                body = "One road links the towns, farms and mountain passes. The line comes from open street data, so every corner matches the real road."
            },
            new SlideDef
            {
                tag = "REAL LAND COVER", title = "FORESTS AND FIELDS", kind = 2, variant = 0,
                body = "Forests follow real land cover. Oaks, pines and broadleaf trees fill the highlands, while open farmland stays open."
            },
            new SlideDef
            {
                tag = "REAL FOOTPRINTS", title = "TOWNS AND HOMES", kind = 3, variant = 0,
                body = "Towns are built from real building footprints. Shops, houses and street signs line the road, with rain and grip to match."
            },
        };

        static readonly Color Accent = new Color(1f, 0.55f, 0.12f);
        static readonly Color Txt = Color.white;
        static readonly Color TxtDim = new Color(0.72f, 0.78f, 0.86f);

        static Font _fontRegular, _fontBold;
        static bool _fontTried;
        static Font UiFont(bool bold)
        {
            if (!_fontTried)
            {
                _fontTried = true;
                _fontRegular = Resources.Load<Font>("Fonts/Inter-Regular");
                _fontBold = Resources.Load<Font>("Fonts/Inter-SemiBold");
                if (_fontRegular == null) _fontRegular = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (_fontBold == null) _fontBold = _fontRegular;
            }
            return bold && _fontBold != null ? _fontBold : _fontRegular;
        }

        static readonly Vector2 TL = new Vector2(0f, 1f);
        static readonly Vector2 TR = new Vector2(1f, 1f);
        static readonly Vector2 BL = new Vector2(0f, 0f);

        bool _built, _visible, _swiping, _textSwapped;
        GameObject _panel;
        RectTransform _cardRt, _barFillRt;
        Vector2 _cardBase, _barBase;
        Text _tagText, _titleText, _bodyText;
        RawImage _previewRaw;
        readonly Image[] _dots = new Image[4];
        RenderTexture _rt;
        Camera _previewCam;
        Transform _stageRoot;

        readonly Dictionary<int, GameObject> _movers = new Dictionary<int, GameObject>();
        GameObject _curMover, _nextMover;
        int _slide, _incoming;
        float _slideTimer, _swipeT, _spin;

        BuiltCar _carBuilt;
        string _carId, _carPaint;

        void Awake()
        {
            EnsureBuilt();
        }

        void EnsureBuilt()
        {
            if (_built) return;
            _built = true;

            // ---- preview render texture + private stage ----
            _rt = new RenderTexture(512, 512, 16, RenderTextureFormat.ARGB32)
            {
                name = "LoadingPreviewRT",
                antiAliasing = 2,
                wrapMode = TextureWrapMode.Clamp,
            };
            _rt.Create();

            var stageGo = new GameObject("LoadingStage");
            stageGo.transform.SetParent(transform, false);
            stageGo.transform.position = StagePos;
            _stageRoot = stageGo.transform;

            var keyGo = new GameObject("LoadingKeyLight");
            keyGo.transform.SetParent(stageGo.transform, false);
            keyGo.transform.position = StagePos + new Vector3(-2.2f, 3.0f, -3.0f);
            var key = keyGo.AddComponent<Light>();
            key.type = LightType.Point; key.color = new Color(1f, 0.96f, 0.88f);
            key.intensity = 4.0f; key.range = 30f; key.shadows = LightShadows.None;

            var fillGo = new GameObject("LoadingFillLight");
            fillGo.transform.SetParent(stageGo.transform, false);
            fillGo.transform.position = StagePos + new Vector3(2.6f, 1.4f, -2.4f);
            var fill = fillGo.AddComponent<Light>();
            fill.type = LightType.Point; fill.color = new Color(0.72f, 0.82f, 1f);
            fill.intensity = 2.0f; fill.range = 22f; fill.shadows = LightShadows.None;

            var rimGo = new GameObject("LoadingRimLight");
            rimGo.transform.SetParent(stageGo.transform, false);
            rimGo.transform.position = StagePos + new Vector3(0f, 2.4f, 2.6f);
            var rim = rimGo.AddComponent<Light>();
            rim.type = LightType.Point; rim.color = new Color(1f, 0.8f, 0.55f);
            rim.intensity = 2.2f; rim.range = 20f; rim.shadows = LightShadows.None;

            var camGo = new GameObject("LoadingPreviewCamera");
            camGo.transform.SetParent(transform, false);
            camGo.transform.position = StagePos + new Vector3(0f, 1.15f, -4f);
            camGo.transform.LookAt(StagePos + new Vector3(0f, 1.02f, 0f));
            _previewCam = camGo.AddComponent<Camera>();
            _previewCam.orthographic = true;
            _previewCam.orthographicSize = 1.32f;
            _previewCam.cullingMask = 1 << PreviewLayer;
            _previewCam.clearFlags = CameraClearFlags.SolidColor;
            _previewCam.backgroundColor = new Color(0.035f, 0.05f, 0.08f, 1f);
            _previewCam.nearClipPlane = 0.1f;
            _previewCam.farClipPlane = 40f;
            _previewCam.depth = -20f;
            _previewCam.targetTexture = _rt;
            _previewCam.enabled = false;
            var camData = _previewCam.GetUniversalAdditionalCameraData();
            if (camData != null)
            {
                camData.renderPostProcessing = false;
                camData.renderShadows = false;
            }

            // ---- UI canvas (own overlay, above KareraCanvas) ----
            var canvasGo = new GameObject("LoadingCanvas");
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            canvasGo.AddComponent<GraphicRaycaster>();

            var root = Fill(canvasGo.transform, "LoadingPanel", Color.black);
            root.gameObject.AddComponent<Image>().color = new Color(0.018f, 0.025f, 0.04f, 1f);
            root.GetComponent<Image>().raycastTarget = true;
            _panel = root.gameObject;

            // Left edge accent bar.
            var edge = At(_panel.transform, "Edge", TL, TL, new Vector2(0f, 0f), new Vector2(14f, 1080f), Accent);
            edge.gameObject.GetComponent<Image>().raycastTarget = false;

            // Sliding lore card.
            _cardRt = At(_panel.transform, "SlideCard", TL, TL, new Vector2(120f, -210f), new Vector2(820f, 470f));
            _cardBase = _cardRt.anchoredPosition;
            _tagText = TxtAt(_cardRt, "", 20, TextAnchor.UpperLeft, Accent, TL, new Vector2(0f, 0f), new Vector2(820f, 30f), true);
            _titleText = TxtAt(_cardRt, "", 64, TextAnchor.UpperLeft, Txt, TL, new Vector2(0f, -44f), new Vector2(820f, 100f), true);
            _bodyText = TxtAt(_cardRt, "", 27, TextAnchor.UpperLeft, TxtDim, TL, new Vector2(0f, -164f), new Vector2(780f, 280f));
            _bodyText.lineSpacing = 1.15f;

            // Bottom-left loading hint + moving progress segment.
            TxtAt(_panel.transform, "LOADING THE BIG MAP  ·  QUIRINO, PHILIPPINES", 20, TextAnchor.MiddleLeft,
                TxtDim, BL, new Vector2(120f, 112f), new Vector2(800f, 28f), true);
            At(_panel.transform, "BarBg", BL, BL, new Vector2(120f, 78f), new Vector2(620f, 6f), new Color(0.10f, 0.14f, 0.20f, 1f));
            _barFillRt = At(_panel.transform, "BarFill", BL, BL, new Vector2(120f, 78f), new Vector2(160f, 6f), Accent);
            _barBase = _barFillRt.anchoredPosition;
            _barFillRt.gameObject.GetComponent<Image>().raycastTarget = false;

            // Right side: 3D model preview card.
            var card = At(_panel.transform, "PreviewCard", TR, TR, new Vector2(-110f, -190f), new Vector2(620f, 620f), new Color(0.04f, 0.055f, 0.085f, 1f));
            At(card, "PreviewTopStripe", TL, TL, new Vector2(0f, 0f), new Vector2(620f, 4f), Accent);
            var rawGo = new GameObject("PreviewImage", typeof(RectTransform));
            rawGo.transform.SetParent(card, false);
            var rawRt = rawGo.GetComponent<RectTransform>();
            rawRt.anchorMin = Vector2.zero; rawRt.anchorMax = Vector2.one;
            rawRt.offsetMin = new Vector2(16f, 16f); rawRt.offsetMax = new Vector2(-16f, -16f);
            _previewRaw = rawGo.AddComponent<RawImage>();
            _previewRaw.texture = _rt;
            _previewRaw.color = Color.white;
            _previewRaw.raycastTarget = false;

            // Slide dots under the preview card.
            for (int i = 0; i < _dots.Length; i++)
            {
                var d = At(_panel.transform, "Dot" + i, TR, TR, new Vector2(-462f + i * 28f, -838f), new Vector2(12f, 12f), new Color(0.18f, 0.22f, 0.30f, 1f));
                d.gameObject.GetComponent<Image>().raycastTarget = false;
                _dots[i] = d.gameObject.GetComponent<Image>();
            }

            _panel.SetActive(false);
        }

        static RectTransform Fill(Transform parent, string name, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            return rt;
        }

        static RectTransform At(Transform parent, string name, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size, Color? color = null)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = anchor; rt.anchorMax = anchor;
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            if (color.HasValue)
            {
                var img = go.AddComponent<Image>();
                img.color = color.Value;
                img.raycastTarget = false;
            }
            return rt;
        }

        static Text TxtAt(Transform parent, string text, int size, TextAnchor align, Color color, Vector2 anchor, Vector2 pos, Vector2 rectSize, bool bold = false)
        {
            var rt = At(parent, "Text", anchor, anchor, pos, rectSize);
            var t = rt.gameObject.AddComponent<Text>();
            var font = UiFont(bold);
            if (font != null) t.font = font;
            t.text = text;
            t.fontSize = size;
            t.alignment = align;
            t.color = color;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            return t;
        }

        // ---------- public API ----------

        public bool Visible => _visible;

        public void Show(bool on, CarDef carDef = null, string paintHex = null)
        {
            EnsureBuilt();
            if (on)
            {
                EnsureCarModel(carDef, paintHex);
                _visible = true;
                _slide = 0;
                _incoming = -1;
                _swiping = false;
                _textSwapped = false;
                _slideTimer = 0f;
                _spin = 0f;
                _nextMover = null;
                _panel.SetActive(true);
                _previewCam.enabled = true;
                ShowImmediate(0);
            }
            else
            {
                _visible = false;
                _swiping = false;
                _nextMover = null;
                if (_panel != null) _panel.SetActive(false);
                if (_previewCam != null) _previewCam.enabled = false;
                foreach (var kv in _movers)
                    if (kv.Value != null) { kv.Value.transform.localPosition = Vector3.zero; kv.Value.SetActive(false); }
            }
        }

        void ShowImmediate(int idx)
        {
            foreach (var kv in _movers)
                if (kv.Value != null) { kv.Value.SetActive(false); kv.Value.transform.localPosition = Vector3.zero; }
            var m = GetModel(idx);
            if (m != null)
            {
                m.SetActive(true);
                m.transform.localPosition = Vector3.zero;
                m.transform.localRotation = Quaternion.identity;
            }
            _curMover = m;
            ApplyText(idx);
            if (_cardRt != null) _cardRt.anchoredPosition = _cardBase;
            UpdateDots(idx);
        }

        void ApplyText(int idx)
        {
            var d = Slides[Mathf.Clamp(idx, 0, Slides.Length - 1)];
            if (_tagText != null) _tagText.text = d.tag;
            if (_titleText != null) _titleText.text = d.title;
            if (_bodyText != null) _bodyText.text = d.body;
        }

        void UpdateDots(int idx)
        {
            for (int i = 0; i < _dots.Length; i++)
                if (_dots[i] != null) _dots[i].color = i == idx ? Accent : new Color(0.18f, 0.22f, 0.30f, 1f);
        }

        void Update()
        {
            if (!_built || !_visible) return;
            float dt = Time.unscaledDeltaTime;
            _spin = Mathf.Repeat(_spin + 24f * dt, 360f);

            // Moving progress segment (indeterminate loading bar).
            if (_barFillRt != null)
                _barFillRt.anchoredPosition = _barBase + new Vector2(Mathf.PingPong(Time.unscaledTime * 360f, 460f), 0f);

            if (_swiping)
            {
                _swipeT += dt / SwipeSeconds;
                float t = Mathf.Clamp01(_swipeT);
                float e = Mathf.SmoothStep(0f, 1f, t);
                if (_curMover != null) _curMover.transform.localPosition = new Vector3(-5.2f * e, 0f, 0f);
                if (_nextMover != null) _nextMover.transform.localPosition = new Vector3(5.2f * (1f - e), 0f, 0f);
                if (_cardRt != null)
                {
                    if (t < 0.5f)
                    {
                        float k = Mathf.SmoothStep(0f, 1f, t * 2f);
                        _cardRt.anchoredPosition = _cardBase + new Vector2(-980f * k, 0f);
                    }
                    else
                    {
                        if (!_textSwapped)
                        {
                            _textSwapped = true;
                            ApplyText(_incoming);
                            UpdateDots(_incoming);
                        }
                        float k = Mathf.SmoothStep(0f, 1f, (t - 0.5f) * 2f);
                        _cardRt.anchoredPosition = _cardBase + new Vector2(980f * (1f - k), 0f);
                    }
                }
                if (t >= 1f)
                {
                    if (_curMover != null)
                    {
                        _curMover.SetActive(false);
                        _curMover.transform.localPosition = Vector3.zero;
                    }
                    _curMover = _nextMover;
                    _nextMover = null;
                    if (_curMover != null) _curMover.transform.localPosition = Vector3.zero;
                    _slide = _incoming;
                    _slideTimer = 0f;
                    _swiping = false;
                    if (_cardRt != null) _cardRt.anchoredPosition = _cardBase;
                }
            }
            else
            {
                _slideTimer += dt;
                if (_slideTimer >= SlideSeconds)
                    StartSwipe((_slide + 1) % Slides.Length);
            }

            if (_curMover != null) _curMover.transform.localRotation = Quaternion.Euler(0f, _spin, 0f);
            if (_nextMover != null) _nextMover.transform.localRotation = Quaternion.Euler(0f, _spin, 0f);
        }

        void StartSwipe(int next)
        {
            if (next == _slide) return;
            var nm = GetModel(next);
            if (nm == null) { _slideTimer = 0f; return; }
            nm.SetActive(true);
            nm.transform.localPosition = new Vector3(5.2f, 0f, 0f);
            nm.transform.localRotation = Quaternion.Euler(0f, _spin, 0f);
            _nextMover = nm;
            _incoming = next;
            _swiping = true;
            _swipeT = 0f;
            _textSwapped = false;
            if (_cardRt != null) _cardRt.anchoredPosition = _cardBase;
        }

        // ---------- 3D stage models ----------

        void EnsureCarModel(CarDef carDef, string paintHex)
        {
            if (carDef == null) return;
            string paint = paintHex ?? "";
            if (_carBuilt != null && _carId == carDef.id && _carPaint == paint) return;
            if (_movers.TryGetValue(1, out var old) && old != null)
            {
                if (_curMover == old) _curMover = null;
                if (_nextMover == old) _nextMover = null;
                Destroy(old);
            }
            _movers.Remove(1);
            if (_carBuilt != null) { _carBuilt.Dispose(); _carBuilt = null; }
            _carBuilt = CarVisualFactory.Build(carDef, paint, false, null);
            _carId = carDef.id;
            _carPaint = paint;
        }

        GameObject GetModel(int idx)
        {
            if (_movers.TryGetValue(idx, out var cached) && cached != null) return cached;
            var def = Slides[Mathf.Clamp(idx, 0, Slides.Length - 1)];
            var mover = new GameObject($"LoadingModel_{idx}");
            mover.transform.SetParent(_stageRoot, false);
            var model = new GameObject("Model");
            model.transform.SetParent(mover.transform, false);
            bool ok = false;
            switch (def.kind)
            {
                case 0:
                {
                    var arr = CityBuildingFactory.LowRiseVariants();
                    if (arr != null && arr.Length > 0) ok = AddVariant(model.transform, arr[Mathf.Abs(def.variant) % arr.Length]);
                    break;
                }
                case 2:
                {
                    var arr = OakFactory.Trees();
                    if (arr != null && arr.Length > 0) ok = AddVariant(model.transform, arr[Mathf.Abs(def.variant) % arr.Length]);
                    break;
                }
                case 3:
                {
                    var arr = HousePackFactory.GetVariants();
                    if (arr != null && arr.Length > 0) ok = AddVariant(model.transform, arr[Mathf.Abs(def.variant) % arr.Length]);
                    break;
                }
                case 1:
                    if (_carBuilt != null && _carBuilt.Root != null)
                    {
                        _carBuilt.Root.transform.SetParent(model.transform, false);
                        _carBuilt.Root.transform.localPosition = Vector3.zero;
                        _carBuilt.Root.transform.localRotation = Quaternion.identity;
                        ok = true;
                    }
                    break;
            }
            if (ok) NormalizeModel(model.transform, mover.transform);
            SetLayer(mover, PreviewLayer);
            foreach (var r in mover.GetComponentsInChildren<Renderer>(true))
            {
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            }
            mover.SetActive(false);
            _movers[idx] = mover;
            return mover;
        }

        static bool AddVariant(Transform parent, PineVariant v)
        {
            if (v == null || v.Parts == null) return false;
            bool any = false;
            foreach (var part in v.Parts)
            {
                if (part.Mesh == null) continue;
                var pgo = new GameObject("Part");
                pgo.transform.SetParent(parent, false);
                pgo.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
                var mr = pgo.AddComponent<MeshRenderer>();
                mr.sharedMaterials = part.Materials != null && part.Materials.Length > 0
                    ? part.Materials
                    : new[] { NaturePackFactory.Mat() };
                any = true;
            }
            return any;
        }

        static void NormalizeModel(Transform model, Transform mover)
        {
            var rends = mover.GetComponentsInChildren<Renderer>(true);
            if (rends == null || rends.Length == 0) return;
            Bounds B()
            {
                var b = rends[0].bounds;
                for (int i = 1; i < rends.Length; i++) b.Encapsulate(rends[i].bounds);
                return b;
            }
            var b = B();
            float maxDim = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
            float s = 2.05f / Mathf.Max(maxDim, 0.01f);
            model.localScale = Vector3.one * s;
            var b2 = B();
            Vector3 mp = mover.position;
            model.position += new Vector3(mp.x - b2.center.x, mp.y - b2.min.y, mp.z - b2.center.z);
        }

        static void SetLayer(GameObject go, int layer)
        {
            go.layer = layer;
            foreach (Transform c in go.transform) SetLayer(c.gameObject, layer);
        }

        void OnDestroy()
        {
            if (_carBuilt != null) { _carBuilt.Dispose(); _carBuilt = null; }
            if (_rt != null)
            {
                if (_previewCam != null) _previewCam.targetTexture = null;
                _rt.Release();
                Destroy(_rt);
                _rt = null;
            }
        }
    }
}
