using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace KareraSpec
{
    /// <summary>
    /// All menus/HUD built in code. Layout uses explicit anchor/pivot/position
    /// placement (TopLeft = anchor(0,1) pivot(0,1) pos(x,-yFromTop), etc.) so
    /// elements land where intended at any resolution. Font is an embedded
    /// Inter TTF in Resources/Fonts (the built-in LegacyRuntime font does not
    /// exist in standalone players).
    /// </summary>
    public class KareraUI : MonoBehaviour
    {
        public GameManager Manager;

        static readonly Color PanelDark = new Color(0.08f, 0.05f, 0.03f, 0.95f);
        static readonly Color PanelMid = new Color(0.12f, 0.08f, 0.04f, 0.95f);
        static readonly Color Accent = new Color(1f, 0.55f, 0.12f);
        static readonly Color Txt = Color.white;
        static readonly Color TxtDim = new Color(0.65f, 0.7f, 0.8f);

        // Lobby palette: dark glass cards over a bright 3D scene, with a
        // saturated accent per panel (reference: stacked game-lobby cards).
        static readonly Color LobbyGlass = new Color(0.025f, 0.035f, 0.055f, 0.86f);
        static readonly Color LobbySolid = new Color(0.045f, 0.055f, 0.08f, 1f);
        static readonly Color LobbyBlue = new Color(0.055f, 0.27f, 0.54f, 0.92f);
        static readonly Color LobbyViolet = new Color(0.29f, 0.13f, 0.58f, 0.92f);
        static readonly Color LobbyCoral = new Color(0.52f, 0.16f, 0.075f, 0.92f);
        static readonly Color LobbyTeal = new Color(0.045f, 0.34f, 0.39f, 0.92f);
        static readonly Color LobbyGold = new Color(0.55f, 0.34f, 0.035f, 0.92f);
        static readonly Color LobbyCyan = new Color(0.10f, 0.56f, 0.95f, 1f);
        static readonly Color LobbyGoldTxt = new Color(1f, 0.82f, 0.28f, 1f);
        static readonly Color LobbyMint = new Color(0.22f, 0.82f, 0.58f, 1f);

        static readonly (string hex, string label)[] Paints =
        {
            ("", "Factory"), ("#f2f2f2", "White"), ("#c8102e", "Red"), ("#2456a8", "Blue"),
            ("#e3b505", "Yellow"), ("#7b4bb5", "Purple"), ("#1c1c1e", "Black"), ("#3fa8a0", "Teal"), ("#e67e22", "Orange"),
        };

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
                if (_fontRegular == null) Debug.LogError("KareraUI: no font found in Resources/Fonts/Inter-*.ttf");
            }
            return bold && _fontBold != null ? _fontBold : _fontRegular;
        }

        GameObject _menuPanel, _garagePanel, _hudPanel, _pausePanel, _resultsPanel, _helpPanel, _settingsPanel;
        Text _menuProfile, _menuCar, _garageTitle, _garageStats, _garageMsg, _notifyText, _countdownText;
        Text _menuAvatar, _menuName, _menuRank, _menuLevel, _menuCredits, _menuFleet, _menuGarageSub, _menuFreeSub;
        Text _menuCarSpec, _menuRoute, _menuRouteSpec, _menuEventSpec, _menuWeekly, _menuStartSub, _menuOwnedBadge;
        Text _fullMapTileInfo;
        readonly Button[] _fullMapTileButtons = new Button[24];
        static readonly Color FullMapTileIdle = new Color(0.09f, 0.13f, 0.20f, 0.96f);
        readonly Text[] _menuFeed = new Text[3];
        static Sprite _menuCardSprite, _menuCircleSprite, _menuFadeTopSprite, _menuFadeBottomSprite;
        Text _hudInfo, _hudTime, _hudSpeed, _hudGear, _hudAssists, _hudNitroText;
        Text _resultsText, _resetButtonLabel;
        Button _garagePrimaryButton, _resetButton;
        readonly Button[] _upgradeButtons = new Button[3];
        readonly Text[] _upgradeLabels = new Text[3];
        Text _fdValue;
        readonly Text[] _gearValues = new Text[6];
        readonly GameObject[] _gearRows = new GameObject[6];
        readonly Button[] _trackButtons = new Button[6];
        readonly Text[] _trackLabels = new Text[6];
        Button _modeRaceButton, _modeFreeButton;
        RectTransform _rpmFill, _minimapRect;
        RectTransform _ae86Cluster, _ae86SpeedNeedle, _ae86TachNeedle;
        Text _ae86GearText, _ae86DigSpeed;
        // HUD string caches: RefreshHud runs every frame, so a label is rebuilt
        // only when its value actually changes (per-frame $"..." allocates
        // garbage that later returns as GC hitches). Small integers come from a
        // pre-built table (HudInt) so speed/gear changes allocate nothing.
        static readonly string[] HudIntStr = BuildHudIntStr();
        static string[] BuildHudIntStr()
        {
            var a = new string[400];
            for (int i = 0; i < a.Length; i++) a[i] = i.ToString();
            return a;
        }
        static string HudInt(int v) => v >= 0 && v < 400 ? HudIntStr[v] : v.ToString();
        int _hudInfoPlace = -1, _hudInfoTotal = -1, _hudInfoRace = -1;
        int _hudSpeedShown = -1, _ae86SpeedShown = -1;
        int _hudGearShown = -2, _ae86GearShown = -2, _hudAssistsShown = -1;
        readonly Image[] _nitroFills = new Image[5];
        readonly GameObject[] _nitroSegs = new GameObject[5];
        static Sprite _segEmptySprite, _segFullSprite;
        float _ae86SpeedAngle = 135f, _ae86TachAngle = 135f;
        static Sprite _needleSprite;
        RawImage _minimapRaw;
        RectTransform _minimapViewport, _minimapSlant, _minimapRotator, _minimapMapRect, _minimapNorth;
        // Slant-view tunables (live): the car rides below the circle centre so
        // more of the view shows road ahead, and the map layer is squashed
        // along the heading axis (foreshortened like a tilted map) so even
        // more upcoming road fits in front of the car.
        public float MinimapForwardBiasPx = 42f;
        public float MinimapSlantSquash = 0.82f;
        static Sprite _mapMaskSprite, _mapBorderSprite, _mapArrowSprite;
        readonly List<RectTransform> _mapDots = new List<RectTransform>();
        // Full-map overlay (M): the whole 20.8 x 28.2 km road network,
        // north-up. Painted once on first open and cached; only the player /
        // bot markers update per frame.
        GameObject _fullMapOverlay;
        Transform _canvasRoot;
        RectTransform _fullMapViewport, _fullMapMapRect, _fullMapDots, _fullMapTileLabels;
        RawImage _fullMapRaw;
        Texture2D _fullMapTex;
        Color32[] _fullMapPx;
        readonly List<RectTransform> _fullMapDotList = new List<RectTransform>();
        readonly RectTransform[] _fullMapTileLabelRects = new RectTransform[24];
        Text _fullMapZoomLabel;
        float _fullMapMinX, _fullMapMinZ, _fullMapSpanM;
        bool _fullMapOpen;
        const int FullMapOverlayTexSize = 1536; // whole map: 1 px ≈ 19 m at world scale
        // Interactive landscape map viewport: the overview is cropped to the
        // exact 20.8 x 28.2 km world rectangle. Zoom 1 = whole map fits the
        // viewport height; default ~2.3× fills the width so the player can pan
        // through the map (drag / wheel / FIT / CAR buttons).
        const float FullMapViewportW = 1220f;
        const float FullMapViewportH = 760f;
        const float FullMapBaseH = FullMapViewportH;
        const float FullMapBaseW = FullMapViewportH * (20800f / 28234.96f);
        const float FullMapDefaultZoom = FullMapViewportW / FullMapBaseW * 1.06f;
        const float FullMapMinZoom = 1f;
        const float FullMapMaxZoom = 4.5f;
        float _fmZoom = FullMapDefaultZoom;
        float _fmPanX, _fmPanY;
        float _notifyUntil;
        float _resetConfirmUntil;
        float _mapMinX, _mapMaxX, _mapMinZ, _mapMaxZ;
        float _mapMidX, _mapMidZ, _mapScale;
        float _mapVisibleSpan = 600f;
        float _mapDisplayScale = 1f;
        float _mapHeadingDeg;
        bool _mapHeadingInit;
        bool _built;
        // Full map: live local minimap showing the real road network around the player.
        bool _fullMapLocalMinimap;
        Texture2D _fmMiniTex;
        Color32[] _fmMiniPx;
        Vector2 _fmMiniCenter = new Vector2(float.MaxValue, float.MaxValue);
        float _fmMiniNextUpdate;
        int _mapTexSize = MapTexSize;
        const float FullMapMiniSpanM = 1000f;
        const int FullMapMiniTexSize = 512; // cheaper repaint/upload on integrated GPUs

        const int MapTexSize = 1024;
        const float MapViewportPx = 200f;
        const float MapDefaultSpanM = 600f;

        void Awake()
        {
            Manager = GetComponent<GameManager>();
            EnsureBuilt();
        }

        public void EnsureBuilt()
        {
            if (_built) return;
            _built = true;
            if (Manager == null) Manager = GetComponent<GameManager>();
            EnsureEventSystem();
            var canvasGo = new GameObject("KareraCanvas");
            canvasGo.transform.SetParent(transform, false);
            _canvasRoot = canvasGo.transform;
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 10;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            canvasGo.AddComponent<GraphicRaycaster>();

            _menuPanel = BuildMenu(canvasGo.transform);
            _hudPanel = BuildHud(canvasGo.transform);
            _garagePanel = BuildGarage(canvasGo.transform);
            _pausePanel = BuildPause(canvasGo.transform);
            _resultsPanel = BuildResults(canvasGo.transform);
            _hudPanel.SetActive(false);
            _pausePanel.SetActive(false);
            _resultsPanel.SetActive(false);
            _garagePanel.SetActive(false);
            // UGUI hit-testing: the EventSystem raycasts every graphic whose
            // raycastTarget is on, every frame. Only interactive controls
            // (buttons) need that; panels, labels, HUD bars and overlays are
            // decorative. This trims the per-frame UI CPU to just the buttons.
            foreach (var g in canvasGo.GetComponentsInChildren<Graphic>(true))
                g.raycastTarget = g.GetComponent<Selectable>() != null;
        }

        static void EnsureEventSystem()
        {
            if (FindAnyObjectByType<EventSystem>() != null) return;
            var go = new GameObject("EventSystem");
            go.AddComponent<EventSystem>();
            go.AddComponent<StandaloneInputModule>();
        }

        // ---------- placement helpers ----------
        // anchor/pivot pairs: TL=(0,1)/(0,1) pos=(x,-down), TR=(1,1)/(1,1) pos=(-right,-down),
        // BL=(0,0)/(0,0) pos=(x,up), BR=(1,0)/(1,0) pos=(-right,up), C=(.5,.5)/(.5,.5) pos=(dx,dy).

        static readonly Vector2 TL = new Vector2(0f, 1f);
        static readonly Vector2 TR = new Vector2(1f, 1f);
        static readonly Vector2 BL = new Vector2(0f, 0f);
        static readonly Vector2 BR = new Vector2(1f, 0f);
        static readonly Vector2 BC = new Vector2(0.5f, 0f);
        static readonly Vector2 C = new Vector2(0.5f, 0.5f);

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
            }
            return rt;
        }

        // Full-stretch rect (overlay roots / edge panels only).
        static RectTransform Fill(Transform parent, string name, Vector2 offMin, Vector2 offMax, Color? color = null)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = offMin; rt.offsetMax = offMax;
            if (color.HasValue)
            {
                var img = go.AddComponent<Image>();
                img.color = color.Value;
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

        Button BtnAt(Transform parent, string label, Action onClick, Vector2 anchor, Vector2 pos, Vector2 size, Color? bg = null, int fontSize = 22)
        {
            var rt = At(parent, "Button", anchor, anchor, pos, size, bg ?? PanelMid);
            var btn = rt.gameObject.AddComponent<Button>();
            var txt = TxtAt(rt, label, fontSize, TextAnchor.MiddleCenter, Txt, C, Vector2.zero, size, true);
            txt.raycastTarget = false;
            if (onClick != null) btn.onClick.AddListener(() => onClick());
            return btn;
        }

        static void SetButtonColor(Button b, Color c)
        {
            if (b == null) return;
            var img = b.GetComponent<Image>();
            if (img != null) img.color = c;
        }

        // 32x32 rounded-rect sprite with a 10 px 9-slice border (crisp cards at
        // any size). White with alpha so Image.color tints it per panel.
        static Sprite MenuCardSprite()
        {
            if (_menuCardSprite != null) return _menuCardSprite;
            const int s = 32;
            const float r = 8f;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false)
            { name = "MenuCard", wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[s * s];
            float half = (s - 1) * 0.5f, inner = half - r;
            var clear = new Color32(255, 255, 255, 0);
            for (int y = 0; y < s; y++)
            {
                for (int x = 0; x < s; x++)
                {
                    float qx = Mathf.Abs(x - half) - inner;
                    float qy = Mathf.Abs(y - half) - inner;
                    float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
                    float dist = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
                    float a = Mathf.Clamp01(0.5f - dist);
                    px[y * s + x] = a > 0f ? new Color32(255, 255, 255, (byte)(a * 255f)) : clear;
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false);
            _menuCardSprite = Sprite.Create(tex, new Rect(0, 0, s, s), new Vector2(0.5f, 0.5f),
                100f, 0, SpriteMeshType.FullRect, new Vector4(10, 10, 10, 10));
            return _menuCardSprite;
        }

        static Sprite MenuCircleSprite()
        {
            if (_menuCircleSprite == null)
                _menuCircleSprite = MakeRoundedRectSprite(64, 31.5f, false, 0f, "MenuCircle");
            return _menuCircleSprite;
        }

        static Sprite MenuFadeSprite(bool top)
        {
            if (top && _menuFadeTopSprite != null) return _menuFadeTopSprite;
            if (!top && _menuFadeBottomSprite != null) return _menuFadeBottomSprite;
            const int w = 2, h = 64;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            { name = top ? "MenuFadeTop" : "MenuFadeBottom", wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                float t = y / (float)(h - 1);
                float a = top ? Mathf.SmoothStep(0f, 1f, t) : 1f - Mathf.SmoothStep(0f, 1f, t);
                for (int x = 0; x < w; x++)
                    px[y * w + x] = new Color32(4, 8, 14, (byte)(Mathf.Clamp01(a * 0.62f) * 255f));
            }
            tex.SetPixels32(px);
            tex.Apply(false);
            var sp = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f));
            if (top) _menuFadeTopSprite = sp; else _menuFadeBottomSprite = sp;
            return sp;
        }

        // Rounded glass card.
        RectTransform Card(Transform parent, string name, Vector2 anchor, Vector2 pivot, Vector2 pos,
            Vector2 size, Color color, bool raycast = false)
        {
            var rt = At(parent, name, anchor, pivot, pos, size);
            var img = rt.gameObject.AddComponent<Image>();
            img.sprite = MenuCardSprite();
            img.type = Image.Type.Sliced;
            img.color = color;
            img.raycastTarget = raycast;
            return rt;
        }

        RectTransform Circle(Transform parent, string name, Vector2 anchor, Vector2 pivot, Vector2 pos,
            Vector2 size, Color color, bool raycast = false)
        {
            var rt = At(parent, name, anchor, pivot, pos, size);
            var img = rt.gameObject.AddComponent<Image>();
            img.sprite = MenuCircleSprite();
            img.color = color;
            img.raycastTarget = raycast;
            return rt;
        }

        Button AddButton(RectTransform rt, Action onClick)
        {
            if (rt == null) return null;
            var img = rt.GetComponent<Image>();
            if (img != null) img.raycastTarget = true;
            var b = rt.gameObject.AddComponent<Button>();
            b.targetGraphic = img;
            if (onClick != null) b.onClick.AddListener(() => onClick());
            return b;
        }

        Button CardButton(Transform parent, string label, Action onClick, Vector2 anchor, Vector2 pivot,
            Vector2 pos, Vector2 size, Color bg, int fontSize = 20, TextAnchor align = TextAnchor.MiddleCenter)
        {
            var rt = Card(parent, "Btn_" + label, anchor, pivot, pos, size, bg, true);
            var b = AddButton(rt, onClick);
            TxtAt(rt, label, fontSize, align, Txt, C, Vector2.zero, size, true);
            return b;
        }

        void FadeBand(Transform parent, bool top, float height)
        {
            var go = new GameObject(top ? "TopFade" : "BottomFade", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, top ? 1f : 0f);
            rt.anchorMax = new Vector2(1f, top ? 1f : 0f);
            rt.pivot = new Vector2(0.5f, top ? 1f : 0f);
            rt.sizeDelta = new Vector2(0f, height);
            rt.anchoredPosition = Vector2.zero;
            var img = go.AddComponent<Image>();
            img.sprite = MenuFadeSprite(top);
            img.color = Color.white;
            img.raycastTarget = false;
        }

        // ---------- panels ----------

        GameObject BuildMenu(Transform canvas)
        {
            var root = Fill(canvas, "MenuPanel", Vector2.zero, Vector2.zero).gameObject;
            if (Manager != null) GameData.Load();

            // Soft top/bottom vignette so edge cards read over the bright 3D
            // plaza without washing out the car or the sky.
            FadeBand(root.transform, true, 154f);
            FadeBand(root.transform, false, 190f);

            // ---------------- top-left: driver profile ----------------
            var pcard = Card(root.transform, "ProfileCard", TL, TL, new Vector2(20, -16), new Vector2(312, 104), LobbyGlass);
            var avatar = Card(pcard, "AvatarRing", TL, TL, new Vector2(14, -12), new Vector2(82, 82), Accent);
            var avBg = Card(avatar, "AvatarBg", C, C, Vector2.zero, new Vector2(76, 76), new Color(0.055f, 0.20f, 0.38f, 1f));
            _menuAvatar = TxtAt(avatar, "DR", 29, TextAnchor.MiddleCenter, Txt, C, Vector2.zero, new Vector2(76, 76), true);
            var lvChip = Card(pcard, "LevelChip", BL, BL, new Vector2(10, 8), new Vector2(90, 24), new Color(0.02f, 0.03f, 0.05f, 0.96f));
            _menuLevel = TxtAt(lvChip, "LV 1", 14, TextAnchor.MiddleCenter, Txt, C, Vector2.zero, new Vector2(90, 24), true);
            _menuName = TxtAt(pcard, "", 24, TextAnchor.MiddleLeft, Txt, TL, new Vector2(106, -10), new Vector2(196, 30), true);
            _menuRank = TxtAt(pcard, "ROOKIE DRIVER", 12, TextAnchor.MiddleLeft, LobbyGoldTxt, TL, new Vector2(106, -40), new Vector2(196, 20), true);
            _menuProfile = TxtAt(pcard, "", 14, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(106, -64), new Vector2(196, 22));

            // ---------------- top strip: feature banners ----------------
            void Banner(int idx, string tag, string title, string sub, Color bg, Color accent, Action onClick)
            {
                float x = 348f + idx * 206f;
                var c = Card(root.transform, "Banner" + idx, TL, TL, new Vector2(x, -14), new Vector2(198, 78), bg, true);
                AddButton(c, onClick);
                At(c, "Stripe", TL, TL, new Vector2(10, -10), new Vector2(4, 58), accent);
                TxtAt(c, tag, 11, TextAnchor.MiddleLeft, accent, TL, new Vector2(22, -9), new Vector2(166, 18), true);
                TxtAt(c, title, 18, TextAnchor.MiddleLeft, Txt, TL, new Vector2(22, -27), new Vector2(170, 28), true);
                TxtAt(c, sub, 12, TextAnchor.MiddleLeft, new Color(0.86f, 0.9f, 0.95f, 0.9f), TL, new Vector2(22, -54), new Vector2(170, 18));
            }
            Banner(0, "ROAD TRIP", "QUIRINO TOUR", "47.2 km · 24 tiles", LobbyBlue, new Color(0.32f, 0.8f, 1f), () => Manager?.SelectMode(true));
            Banner(1, "EVENT", "SPRINT SERIES", "Race · 5 rivals", LobbyCoral, new Color(1f, 0.62f, 0.36f), () => Manager?.SelectMode(true));
            Banner(2, "EXPLORE", "FREE ROAM", "Open world · no timer", LobbyViolet, new Color(0.82f, 0.68f, 1f), () => Manager?.SelectMode(false));
            Banner(3, "GARAGE", "OFFSEASON", "Tune · paint · buy", LobbyGold, LobbyGoldTxt, () => Manager?.GoGarage());

            // ---------------- top-right: fleet, credits, help, settings ----------------
            var fleet = Card(root.transform, "FleetChip", TR, TR, new Vector2(-338, -32), new Vector2(150, 50), LobbyBlue);
            TxtAt(fleet, "FLEET", 10, TextAnchor.MiddleLeft, new Color(0.72f, 0.88f, 1f), TL, new Vector2(12, -6), new Vector2(126, 14), true);
            _menuFleet = TxtAt(fleet, "1/7 CARS", 18, TextAnchor.MiddleLeft, Txt, TL, new Vector2(12, -20), new Vector2(126, 26), true);

            var credits = Card(root.transform, "CreditChip", TR, TR, new Vector2(-20, -32), new Vector2(304, 50), LobbyGlass);
            var coin = Circle(credits, "Coin", TL, TL, new Vector2(10, -9), new Vector2(32, 32), LobbyGoldTxt);
            var coinIn = Circle(coin, "CoinIn", C, C, Vector2.zero, new Vector2(23, 23), new Color(0.72f, 0.42f, 0.05f));
            TxtAt(coin, "C", 16, TextAnchor.MiddleCenter, new Color(0.22f, 0.11f, 0.01f), C, Vector2.zero, new Vector2(32, 32), true);
            _menuCredits = TxtAt(credits, "0", 25, TextAnchor.MiddleLeft, Txt, TL, new Vector2(50, -8), new Vector2(240, 32), true);

            CardButton(root.transform, "?", ToggleHelp, TR, TR, new Vector2(-74, -90), new Vector2(46, 42), LobbyGlass, 21);
            var setBtn = Card(root.transform, "SettingsBtn", TR, TR, new Vector2(-20, -90), new Vector2(46, 42), LobbyGlass, true);
            AddButton(setBtn, ToggleSettings);
            for (int i = 0; i < 3; i++)
                At(setBtn, "Bar" + i, C, C, new Vector2(0f, 9f - i * 9f), new Vector2(21f, 2.5f), Txt);

            _settingsPanel = Card(root.transform, "SettingsPanel", TR, TR, new Vector2(-20, -140),
                new Vector2(300, 232), LobbySolid).gameObject;
            TxtAt(_settingsPanel.transform, "SETTINGS", 17, TextAnchor.MiddleLeft, Txt, TL,
                new Vector2(16, -10), new Vector2(268, 26), true);
            CardButton(_settingsPanel.transform, "HOW TO PLAY", ToggleHelp, TL, TL,
                new Vector2(16, -46), new Vector2(268, 38), PanelMid, 15);
            var resetRt = Card(_settingsPanel.transform, "ResetBtn", TL, TL, new Vector2(16, -90),
                new Vector2(268, 38), LobbyBlue, true);
            _resetButton = AddButton(resetRt, ResetSaveClicked);
            _resetButtonLabel = TxtAt(resetRt, "RESET SAVE", 15, TextAnchor.MiddleCenter, Txt, C,
                Vector2.zero, new Vector2(268, 38), true);
            CardButton(_settingsPanel.transform, "DEV: +500,000 cr & ALL CARS", () => Manager?.DebugGrant(),
                TL, TL, new Vector2(16, -134), new Vector2(268, 38), LobbyGold, 12);
            CardButton(_settingsPanel.transform, "QUIT TO DESKTOP", () => Application.Quit(),
                TL, TL, new Vector2(16, -178), new Vector2(268, 38), LobbyCoral, 15);
            _settingsPanel.SetActive(false);

            // ---------------- left column: navigation ----------------
            var gar = Card(root.transform, "NavGarage", TL, TL, new Vector2(20, -142), new Vector2(270, 80), LobbyBlue, true);
            AddButton(gar, () => Manager?.GoGarage());
            At(gar, "Stripe", TL, TL, new Vector2(0, -10), new Vector2(5, 60), Accent);
            TxtAt(gar, "GARAGE", 23, TextAnchor.MiddleLeft, Txt, TL, new Vector2(18, -8), new Vector2(190, 30), true);
            _menuGarageSub = TxtAt(gar, "", 13, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(18, -42), new Vector2(196, 22));
            var gIcon = Card(gar, "Icon", TR, TR, new Vector2(-12, -18), new Vector2(44, 44), new Color(1f, 1f, 1f, 0.13f));
            TxtAt(gIcon, "G", 24, TextAnchor.MiddleCenter, Txt, C, Vector2.zero, new Vector2(44, 44), true);

            var free = Card(root.transform, "NavFree", TL, TL, new Vector2(20, -232), new Vector2(270, 92), LobbyViolet, true);
            AddButton(free, () => Manager?.SelectMode(false));
            At(free, "Stripe", TL, TL, new Vector2(0, -10), new Vector2(5, 72), LobbyGoldTxt);
            TxtAt(free, "ROAD TRIP", 11, TextAnchor.MiddleLeft, LobbyGoldTxt, TL, new Vector2(18, -8), new Vector2(190, 18), true);
            TxtAt(free, "FREE DRIVE", 22, TextAnchor.MiddleLeft, Txt, TL, new Vector2(18, -25), new Vector2(190, 30), true);
            _menuFreeSub = TxtAt(free, "", 13, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(18, -57), new Vector2(196, 22));
            var fIcon = Card(free, "Icon", TR, TR, new Vector2(-12, -24), new Vector2(44, 44), new Color(1f, 1f, 1f, 0.13f));
            TxtAt(fIcon, "▶", 20, TextAnchor.MiddleCenter, Txt, C, Vector2.zero, new Vector2(44, 44), true);

            var helpCard = Card(root.transform, "NavHelp", TL, TL, new Vector2(20, -334), new Vector2(270, 64), LobbyGlass, true);
            AddButton(helpCard, ToggleHelp);
            TxtAt(helpCard, "HOW TO PLAY", 18, TextAnchor.MiddleLeft, Txt, TL, new Vector2(18, -8), new Vector2(200, 26), true);
            TxtAt(helpCard, "Controls · tips · goals", 12, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(18, -34), new Vector2(200, 20));
            var hIcon = Card(helpCard, "Icon", TR, TR, new Vector2(-12, -14), new Vector2(36, 36), new Color(1f, 1f, 1f, 0.10f));
            TxtAt(hIcon, "?", 20, TextAnchor.MiddleCenter, Txt, C, Vector2.zero, new Vector2(36, 36), true);

            var setCard = Card(root.transform, "NavSettings", TL, TL, new Vector2(20, -408), new Vector2(270, 64), LobbyGlass, true);
            AddButton(setCard, ToggleSettings);
            TxtAt(setCard, "SETTINGS", 18, TextAnchor.MiddleLeft, Txt, TL, new Vector2(18, -8), new Vector2(200, 26), true);
            TxtAt(setCard, "Reset save · dev · quit", 12, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(18, -34), new Vector2(206, 20));
            var sIcon = Card(setCard, "Icon", TR, TR, new Vector2(-12, -14), new Vector2(36, 36), new Color(1f, 1f, 1f, 0.10f));
            TxtAt(sIcon, "≡", 20, TextAnchor.MiddleCenter, Txt, C, Vector2.zero, new Vector2(36, 36), true);

            // ---------------- right column: live showcase cards ----------------
            var ride = Card(root.transform, "NavRide", TR, TR, new Vector2(-20, -122), new Vector2(300, 120), LobbyCoral, true);
            AddButton(ride, () => Manager?.GoGarage());
            At(ride, "Stripe", TL, TL, new Vector2(0, -10), new Vector2(5, 100), Accent);
            TxtAt(ride, "CURRENT RIDE", 11, TextAnchor.MiddleLeft, LobbyGoldTxt, TL, new Vector2(16, -8), new Vector2(268, 18), true);
            _menuCar = TxtAt(ride, "", 21, TextAnchor.MiddleLeft, Txt, TL, new Vector2(16, -26), new Vector2(270, 30), true);
            _menuCarSpec = TxtAt(ride, "", 13, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(16, -58), new Vector2(272, 22));
            TxtAt(ride, "OPEN GARAGE  ▶", 12, TextAnchor.MiddleLeft, Accent, TL, new Vector2(16, -88), new Vector2(268, 20), true);

            var route = Card(root.transform, "NavRoute", TR, TR, new Vector2(-20, -250), new Vector2(300, 98), LobbyTeal, true);
            AddButton(route, () => Manager?.SelectMode(true));
            At(route, "Stripe", TL, TL, new Vector2(0, -10), new Vector2(5, 78), new Color(0.32f, 0.8f, 1f));
            TxtAt(route, "ROAD TRIP", 11, TextAnchor.MiddleLeft, new Color(0.55f, 0.9f, 1f), TL, new Vector2(16, -8), new Vector2(268, 18), true);
            _menuRoute = TxtAt(route, "", 17, TextAnchor.MiddleLeft, Txt, TL, new Vector2(16, -27), new Vector2(270, 28), true);
            _menuRouteSpec = TxtAt(route, "", 13, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(16, -56), new Vector2(272, 22));

            var evt = Card(root.transform, "NavEvent", TR, TR, new Vector2(-20, -356), new Vector2(300, 78), LobbyGold, true);
            AddButton(evt, () => Manager?.SelectMode(true));
            At(evt, "Stripe", TL, TL, new Vector2(0, -10), new Vector2(5, 58), LobbyGoldTxt);
            TxtAt(evt, "SPRINT SERIES", 18, TextAnchor.MiddleLeft, Txt, TL, new Vector2(16, -9), new Vector2(268, 26), true);
            _menuEventSpec = TxtAt(evt, "", 13, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(16, -38), new Vector2(272, 22));

            var holiday = Card(root.transform, "HolidayBadge", BR, BR, new Vector2(-20, 196), new Vector2(300, 66), LobbySolid);
            At(holiday, "Stripe", TL, TL, new Vector2(0, -10), new Vector2(5, 46), LobbyGoldTxt);
            TxtAt(holiday, "ISLAND HOLIDAY", 18, TextAnchor.MiddleLeft, LobbyGoldTxt, TL, new Vector2(16, -8), new Vector2(268, 26), true);
            TxtAt(holiday, "Quirino coast · 47.2 km · 24 tiles", 13, TextAnchor.MiddleLeft, TxtDim, TL,
                new Vector2(16, -36), new Vector2(272, 22));

            // ---------------- bottom-left: round quick buttons ----------------
            void Round(string name, string glyph, string label, float x, Action act, bool badge)
            {
                var ring = Circle(root.transform, name + "Btn", BL, BL, new Vector2(x, 38),
                    new Vector2(76, 76), new Color(0.035f, 0.05f, 0.075f, 0.88f), true);
                AddButton(ring, act);
                var inner = Circle(ring, "Inner", C, C, Vector2.zero, new Vector2(68, 68),
                    new Color(0.10f, 0.15f, 0.22f, 0.96f));
                TxtAt(inner, glyph, glyph.Length > 2 ? 14 : 29, TextAnchor.MiddleCenter, Txt, C,
                    Vector2.zero, new Vector2(68, 68), true);
                TxtAt(root.transform, label, 12, TextAnchor.MiddleCenter, Txt, BL,
                    new Vector2(x - 10, 14), new Vector2(96, 18), true);
                if (badge)
                {
                    var b = Circle(ring, "Badge", TR, TR, new Vector2(3, -3), new Vector2(24, 24), LobbyMint);
                    _menuOwnedBadge = TxtAt(b, "1", 12, TextAnchor.MiddleCenter, new Color(0.02f, 0.09f, 0.05f),
                        C, Vector2.zero, new Vector2(24, 24), true);
                }
            }
            Round("Garage", "G", "GARAGE", 24f, () => Manager?.GoGarage(), true);
            Round("Help", "?", "HELP", 116f, ToggleHelp, false);
            Round("Menu", "MENU", "MENU", 208f, ToggleSettings, false);

            // ---------------- bottom-center: live road feed ----------------
            var feedRoot = At(root.transform, "LobbyFeed", BC, BC, new Vector2(0, 22), new Vector2(660, 84));
            string[] feedTags = { "ROUTE", "MODE", "TIP" };
            Color[] feedCols = { LobbyBlue, LobbyCoral, LobbyViolet };
            for (int i = 0; i < 3; i++)
            {
                var row = Card(feedRoot, "FeedRow" + i, BL, BL, new Vector2(0, 58 - i * 28),
                    new Vector2(660, 24), new Color(0.02f, 0.03f, 0.05f, 0.64f));
                var tag = Card(row, "Tag", BL, BL, Vector2.zero, new Vector2(72, 24), feedCols[i]);
                TxtAt(tag, feedTags[i], 11, TextAnchor.MiddleCenter, Txt, C, Vector2.zero, new Vector2(72, 24), true);
                _menuFeed[i] = TxtAt(row, "", 13, TextAnchor.MiddleLeft, new Color(0.88f, 0.92f, 0.97f, 0.96f),
                    BL, new Vector2(82, 0), new Vector2(570, 24));
            }

            // ---------------- bottom-right: mode cards + START ----------------
            var br = At(root.transform, "LobbyStart", BR, BR, new Vector2(-20, 20), new Vector2(500, 156));
            var raceRt = Card(br, "ModeRace", BL, BL, new Vector2(0, 82), new Vector2(170, 74), LobbyCyan, true);
            _modeRaceButton = AddButton(raceRt, () => Manager?.SelectMode(true));
            TxtAt(raceRt, "RACE · SPRINT", 18, TextAnchor.MiddleCenter, Txt, C, Vector2.zero, new Vector2(170, 74), true);
            var freeRt = Card(br, "ModeFree", BL, BL, new Vector2(0, 0), new Vector2(170, 74), LobbyGlass, true);
            _modeFreeButton = AddButton(freeRt, () => Manager?.SelectMode(false));
            TxtAt(freeRt, "FREE DRIVE", 18, TextAnchor.MiddleCenter, Txt, C, Vector2.zero, new Vector2(170, 74), true);

            var weekly = Card(br, "Weekly", BL, BL, new Vector2(180, 126), new Vector2(320, 30), LobbyGoldTxt);
            _menuWeekly = TxtAt(weekly, "WEEKLY ROAD TRIP · 47.2 KM", 14, TextAnchor.MiddleCenter,
                new Color(0.13f, 0.09f, 0.02f), C, Vector2.zero, new Vector2(320, 30), true);
            var startRt = Card(br, "StartBtn", BL, BL, new Vector2(180, 0), new Vector2(320, 118), LobbyCyan, true);
            AddButton(startRt, () => Manager?.StartRaceFromUI());
            TxtAt(startRt, "START", 42, TextAnchor.MiddleCenter, Txt, C, new Vector2(0, 12), new Vector2(320, 58), true);
            _menuStartSub = TxtAt(startRt, "SPRINT · 5 RIVALS", 14, TextAnchor.MiddleCenter,
                new Color(0.86f, 0.95f, 1f), C, new Vector2(0, -34), new Vector2(300, 24), true);

            // ---------------- help panel (centered modal) ----------------
            _helpPanel = At(root.transform, "HelpPanel", C, C, Vector2.zero, new Vector2(700, 470), PanelDark).gameObject;
            TxtAt(_helpPanel.transform,
                "CONTROLS\n\nW — throttle\nS — front brake (hold at a standstill = reverse)\nSpace — handbrake (rear tyres slide)\nA / D — steer\nShift — nitro\nH — handbrake (also)\nE / Q — manual gears (T toggles auto/manual)\nB — ABS    C — traction control    V — stability\nR — restart race    F — reset to track centre\nEsc / P — pause    M — full map    N — mute\n\nRace: 47.2 km road-trip sprint, 5 rivals.\nGarage: buy cars and upgrades with race credits.",
                19, TextAnchor.UpperLeft, Txt, TL, new Vector2(28, -18), new Vector2(644, 350));
            BtnAt(_helpPanel.transform, "CLOSE", ToggleHelp, BL, new Vector2(230, 18), new Vector2(240, 44), Accent, 20);
            _helpPanel.SetActive(false);
            // Modals must sit above every lobby card regardless of build order.
            _settingsPanel.transform.SetAsLastSibling();
            _helpPanel.transform.SetAsLastSibling();
            return root;
        }

        void ToggleHelp()
        {
            if (_helpPanel != null) _helpPanel.SetActive(!_helpPanel.activeSelf);
            if (_settingsPanel != null) _settingsPanel.SetActive(false);
        }

        void ToggleSettings()
        {
            if (_settingsPanel != null) _settingsPanel.SetActive(!_settingsPanel.activeSelf);
            if (_helpPanel != null) _helpPanel.SetActive(false);
        }

        void ResetSaveClicked()
        {
            if (Time.unscaledTime < _resetConfirmUntil)
            {
                _resetConfirmUntil = 0f;
                if (_resetButtonLabel != null) _resetButtonLabel.text = "RESET SAVE";
                Manager?.ResetSave();
            }
            else
            {
                _resetConfirmUntil = Time.unscaledTime + 4f;
                if (_resetButtonLabel != null) _resetButtonLabel.text = "CLICK AGAIN TO CONFIRM";
            }
        }

        GameObject BuildGarage(Transform canvas)
        {
            var root = Fill(canvas, "GaragePanel", Vector2.zero, Vector2.zero, new Color(0.04f, 0.05f, 0.07f, 0.30f)).gameObject;
            var side = Fill(root.transform, "Side", Vector2.zero, new Vector2(-1220, 0), PanelDark);
            side.anchorMin = Vector2.zero; side.anchorMax = new Vector2(0, 1);
            side.offsetMin = Vector2.zero; side.offsetMax = new Vector2(700, 0);

            TxtAt(side, "GARAGE & SHOP", 34, TextAnchor.MiddleLeft, Txt, TL, new Vector2(30, -24), new Vector2(640, 52), true);
            BtnAt(side, "◀ PREV", () => Manager?.BrowseGarage(-1), TL, new Vector2(30, -90), new Vector2(150, 44), PanelMid, 20);
            BtnAt(side, "NEXT ▶", () => Manager?.BrowseGarage(1), TL, new Vector2(192, -90), new Vector2(150, 44), PanelMid, 20);
            _garageTitle = TxtAt(side, "", 26, TextAnchor.MiddleLeft, Accent, TL, new Vector2(30, -146), new Vector2(640, 40), true);
            _garageStats = TxtAt(side, "", 18, TextAnchor.UpperLeft, Txt, TL, new Vector2(30, -194), new Vector2(640, 122));
            _garagePrimaryButton = BtnAt(side, "", () => Manager?.GaragePrimaryAction(), TL, new Vector2(30, -326), new Vector2(420, 48), Accent, 21);
            _garageMsg = TxtAt(side, "", 17, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(30, -382), new Vector2(640, 32));

            TxtAt(side, "UPGRADES (per car)", 16, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(30, -428), new Vector2(400, 24), true);
            string[] kinds = { "engine", "tires", "weight" };
            string[] names = { "ENGINE", "TIRES", "WEIGHT" };
            for (int i = 0; i < 3; i++)
            {
                string kind = kinds[i];
                _upgradeButtons[i] = BtnAt(side, names[i], () => Manager?.BuyUpgrade(kind), TL, new Vector2(30, -(452 + i * 44)), new Vector2(640, 40), PanelMid, 18);
                _upgradeLabels[i] = _upgradeButtons[i].GetComponentInChildren<Text>();
            }

            // Gearing (Forza-style): final drive plus each gear ratio on its
            // own. Persisted with the rest of the tuning.
            TxtAt(side, "GEARING · FINAL DRIVE & GEARS", 16, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(30, -588), new Vector2(400, 24), true);
            BtnAt(side, "RESET", () => Manager?.ResetGearing(), TL, new Vector2(570, -582), new Vector2(100, 32), PanelMid, 14);
            TxtAt(side, "FINAL DRIVE", 16, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(30, -622), new Vector2(170, 24), true);
            BtnAt(side, "◀", () => Manager?.AdjustFinalDrive(-1), TL, new Vector2(212, -612), new Vector2(44, 40), PanelMid, 20);
            _fdValue = TxtAt(side, "", 18, TextAnchor.MiddleCenter, Txt, TL, new Vector2(262, -622), new Vector2(180, 24), true);
            BtnAt(side, "▶", () => Manager?.AdjustFinalDrive(1), TL, new Vector2(448, -612), new Vector2(44, 40), PanelMid, 20);
            for (int i = 0; i < 6; i++)
            {
                int gear = i;
                float gx = 30f + (i % 2) * 310f;
                float gy = -666f - (i / 2) * 34f;
                var row = At(side, $"GearRow{i}", TL, TL, new Vector2(gx, gy), new Vector2(300, 30));
                _gearRows[i] = row.gameObject;
                TxtAt(row, $"G{gear + 1}", 15, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(0, 0), new Vector2(34, 30), true);
                BtnAt(row, "◀", () => Manager?.AdjustGear(gear, -1), TL, new Vector2(36, 0), new Vector2(36, 30), PanelMid, 16);
                _gearValues[i] = TxtAt(row, "", 16, TextAnchor.MiddleCenter, Txt, TL, new Vector2(76, 0), new Vector2(120, 30), true);
                BtnAt(row, "▶", () => Manager?.AdjustGear(gear, 1), TL, new Vector2(200, 0), new Vector2(36, 30), PanelMid, 16);
            }

            TxtAt(side, "PAINT", 16, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(30, -776), new Vector2(200, 24), true);
            for (int i = 0; i < Paints.Length; i++)
            {
                string hex = Paints[i].hex;
                int col = i % 5, row = i / 5;
                float x0 = 30f + col * 132f, y0 = 804f + row * 54f;
                var colr = hex == "" ? PanelMid : GameData.Hex(hex, Color.white);
                BtnAt(side, Paints[i].label, () => Manager?.SetGaragePaint(hex), TL, new Vector2(x0, -y0), new Vector2(124, 46), colr, 16);
            }
            BtnAt(side, "◀ BACK TO MENU", () => Manager?.GoMenu(), TL, new Vector2(30, -918), new Vector2(320, 46), PanelMid, 20);
            return root;
        }

        GameObject BuildHud(Transform canvas)
        {
            var root = Fill(canvas, "HudPanel", Vector2.zero, Vector2.zero).gameObject;

            var tl = At(root.transform, "TopLeft", TL, TL, new Vector2(24, -24), new Vector2(430, 126), new Color(0.05f, 0.06f, 0.09f, 0.62f));
            _hudInfo = TxtAt(tl, "", 26, TextAnchor.MiddleLeft, Txt, TL, new Vector2(16, -10), new Vector2(398, 40), true);
            _hudTime = TxtAt(tl, "", 19, TextAnchor.UpperLeft, TxtDim, TL, new Vector2(16, -56), new Vector2(398, 62));

            // FH5-style minimap: bottom-left corner, circular, heading-up.
            // (Offset up so it clears the controls hint line along the bottom.)
            var tr = At(root.transform, "MinimapPanel", BL, BL, new Vector2(24, 58), new Vector2(240, 248), new Color(0.05f, 0.06f, 0.09f, 0.62f));
            _minimapRect = tr;
            BuildMinimapView(tr);

            var br = At(root.transform, "BottomRight", BR, BR, new Vector2(-24, 24), new Vector2(406, 30), new Color(0.05f, 0.06f, 0.09f, 0.62f));
            _hudGear = TxtAt(br, "", 20, TextAnchor.MiddleRight, Accent, TR, new Vector2(-6, -3), new Vector2(36, 24), true);
            _hudSpeed = TxtAt(br, "", 26, TextAnchor.MiddleRight, Txt, TR, new Vector2(-44, -3), new Vector2(84, 24), true);
            var rpmBg = At(br, "RpmBg", BL, BL, new Vector2(12, 26), new Vector2(382, 3), new Color(0.2f, 0.2f, 0.22f, 0.9f));
            _rpmFill = At(rpmBg, "Fill", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(382, 3), Accent);
            _rpmFill.pivot = new Vector2(0f, 0.5f);
            // Nitro: label + bordered slanted charge segments (fill drains while burning).
            TxtAt(br, "NITRO", 13, TextAnchor.MiddleLeft, new Color(0.9f, 0.9f, 0.92f), BL, new Vector2(12, 6), new Vector2(44, 18), true);
            var segEmpty = MakeSegmentSprite(false);
            var segFull = MakeSegmentSprite(true);
            for (int i = 0; i < _nitroSegs.Length; i++)
            {
                var seg = At(br, $"NitroSeg{i}", BL, BL, new Vector2(60 + i * 23, 7), new Vector2(20, 16));
                var bgImg = seg.gameObject.AddComponent<Image>();
                bgImg.sprite = segEmpty; bgImg.raycastTarget = false;
                var fgRt = Fill(seg, "Fill", Vector2.zero, Vector2.zero);
                var fgImg = fgRt.gameObject.AddComponent<Image>();
                fgImg.sprite = segFull; fgImg.type = Image.Type.Filled; fgImg.fillMethod = Image.FillMethod.Horizontal; fgImg.fillOrigin = (int)Image.OriginHorizontal.Left;
                fgImg.raycastTarget = false;
                _nitroSegs[i] = seg.gameObject;
                _nitroFills[i] = fgImg;
            }
            _hudAssists = TxtAt(br, "", 10, TextAnchor.MiddleCenter, TxtDim, BR, new Vector2(-96, 6), new Vector2(200, 18));

            // AE86 (Trueno) analog cluster over the supplied dashboard artwork —
            // shown only while driving the Trueno (replaces digital speed + RPM bar).
            _ae86Cluster = BuildAe86Cluster(root.transform);
            _ae86Cluster.gameObject.SetActive(false);

            TxtAt(root.transform, "W throttle · S front brake · Space/H handbrake · Shift nitro · R return to road · F reset · Esc pause",
                15, TextAnchor.MiddleLeft, new Color(1, 1, 1, 0.6f), BL, new Vector2(24, 18), new Vector2(920, 26));

            _countdownText = TxtAt(root.transform, "", 110, TextAnchor.MiddleCenter, Accent, new Vector2(0.5f, 0.62f), Vector2.zero, new Vector2(600, 180), true);
            _countdownText.gameObject.SetActive(false);
            _notifyText = TxtAt(root.transform, "", 26, TextAnchor.MiddleCenter, Txt, new Vector2(0.5f, 0.74f), Vector2.zero, new Vector2(1000, 60), true);
            _notifyText.gameObject.SetActive(false);
            return root;
        }

        // Procedural needle sprite: orange blade above pivot, dark tail below.
        // Texture 32x192, pivot at (0.5, 24/192) so RectTransform rotation about
        // its pivot swings the needle around the gauge centre.
        static Sprite MakeNeedleSprite()
        {
            if (_needleSprite != null) return _needleSprite;
            const int w = 32, h = 192, pivotY = 24;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var orange = new Color(1f, 0.52f, 0.08f, 1f);
            var dark = new Color(0.10f, 0.10f, 0.11f, 1f);
            var clear = new Color(0f, 0f, 0f, 0f);
            for (int y = 0; y < h; y++)
            {
                float halfW;
                Color col;
                if (y < pivotY) { halfW = 5f - 2f * (pivotY - y) / pivotY; col = dark; }
                else
                {
                    float t = (y - pivotY) / Mathf.Max(h - 1 - pivotY, 1);
                    halfW = Mathf.Lerp(4.5f, 0.8f, t);
                    col = orange;
                }
                for (int x = 0; x < w; x++)
                {
                    float d = Mathf.Abs(x - (w - 1) * 0.5f);
                    tex.SetPixel(x, y, d <= halfW ? col : clear);
                }
            }
            tex.Apply();
            _needleSprite = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, pivotY / (float)h));
            return _needleSprite;
        }

        // Bordered parallelogram sprite for nitro charge segments (slanted, like
        // racing UI pips). Empty variant: dark interior; full: orange fill.
        static Sprite MakeSegmentSprite(bool filled)
        {
            if (filled && _segFullSprite != null) return _segFullSprite;
            if (!filled && _segEmptySprite != null) return _segEmptySprite;
            const int w = 48, h = 32;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var border = new Color(0.82f, 0.85f, 0.88f, 1f);
            var fillC = new Color(1f, 0.55f, 0.14f, 1f);
            var emptyC = new Color(0.08f, 0.09f, 0.11f, 0.55f);
            var clear = new Color(0f, 0f, 0f, 0f);
            for (int y = 0; y < h; y++)
            {
                float t = y / (float)(h - 1);
                float shift = t * 10f; // top shifted right = slanted bar
                float left = 5f + shift, right = w - 6f + shift;
                for (int x = 0; x < w; x++)
                {
                    if (x < left || x > right) { tex.SetPixel(x, y, clear); continue; }
                    float edgeD = Mathf.Min(Mathf.Min(x - left, right - x), Mathf.Min(y, h - 1 - y));
                    tex.SetPixel(x, y, edgeD < 2.5f ? border : (filled ? fillC : emptyC));
                }
            }
            tex.Apply();
            var sp = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f));
            if (filled) _segFullSprite = sp; else _segEmptySprite = sp;
            return sp;
        }

        RectTransform BuildAe86Cluster(Transform parent)
        {
            const float pw = 620f;
            float ph = pw * 440f / 1000f; // HUD SVG viewBox aspect
            // Bottom-right, stacked just above the (30px) gear/nitro/assists panel.
            var panel = At(parent, "Ae86Cluster", BR, BR, new Vector2(-24f, 66f), new Vector2(pw, ph));
            var tex = Resources.Load<Texture2D>("Textures/ae86_cluster");
            if (tex != null)
            {
                var img = panel.gameObject.AddComponent<Image>();
                img.sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
                img.raycastTarget = false;
            }
            var needleSprite = MakeNeedleSprite();
            // Gauge centres as fractions of the artwork (x, y-from-bottom), needle
            // above-pivot length as a fraction of panel width.
            RectTransform AddNeedle(string name, float fx, float fyBottom, float aboveLenFrac, float widthFrac)
            {
                float rectH = aboveLenFrac * pw / 0.875f; // pivot at 12.5% of sprite height
                var rt = At(panel, name, C, new Vector2(0.5f, 0.125f),
                    new Vector2((fx - 0.5f) * pw, (fyBottom - 0.5f) * ph), new Vector2(widthFrac * pw, rectH));
                var im = rt.gameObject.AddComponent<Image>();
                im.sprite = needleSprite;
                im.raycastTarget = false;
                rt.localRotation = Quaternion.Euler(0f, 0f, 135f); // zero mark (down-left)
                return rt;
            }
            // Geometry from the HUD SVG (1000x440): speed centre (300,270) needle
            // tip y=128 (length 142), tach centre (650,235) needle tip y=58
            // (length 177). SVG rotate() is clockwise-from-up, so Unity
            // rotation.z = -svgAngle (same formula as before: 135 - v*270/max).
            // Fuel/oil/temp are bar gauges in this artwork (static at defaults).
            _ae86SpeedNeedle = AddNeedle("Ae86SpeedNeedle", 300f / 1000f, 1f - 270f / 440f, 142f / 1000f, 0.0075f);
            _ae86TachNeedle = AddNeedle("Ae86TachNeedle", 650f / 1000f, 1f - 235f / 440f, 177f / 1000f, 0.0075f);
            // Live gear readout over the artwork's digGear slot (right-aligned at
            // SVG x=650, just left of the baked "MT" label).
            _ae86GearText = TxtAt(panel, "1", 30, TextAnchor.MiddleRight, new Color(1f, 0.62f, 0.25f), C,
                new Vector2((650f / 1000f - 0.5f) * pw - 32f, (1f - 398f / 440f - 0.5f) * ph + 8f), new Vector2(64f, 40f), true);
            // Digital km/h in the speedo's display box (digSpeed slot at SVG
            // (285,410), right-aligned beside the baked "km/h" unit label) so
            // speed is readable at a glance without squinting at the needle.
            _ae86DigSpeed = TxtAt(panel, "0", 30, TextAnchor.MiddleRight, Txt, C,
                new Vector2((285f / 1000f - 0.5f) * pw - 55f, (1f - 410f / 440f - 0.5f) * ph + 18f), new Vector2(110f, 40f), true);
            return panel;
        }

        GameObject BuildPause(Transform canvas)
        {
            var root = Fill(canvas, "PausePanel", Vector2.zero, Vector2.zero, new Color(0.03f, 0.04f, 0.06f, 0.62f)).gameObject;
            var c = At(root.transform, "Card", C, C, Vector2.zero, new Vector2(460, 340), PanelDark);
            TxtAt(c, "PAUSED", 36, TextAnchor.MiddleCenter, Txt, TL, new Vector2(0, -16), new Vector2(460, 54), true);
            BtnAt(c, "RESUME", () => Manager?.ResumePause(), TL, new Vector2(40, -86), new Vector2(380, 54), Accent, 24);
            BtnAt(c, "RESTART RACE", () => Manager?.RestartRace(), TL, new Vector2(40, -154), new Vector2(380, 54), PanelMid, 22);
            BtnAt(c, "QUIT TO MENU", () => Manager?.QuitToMenu(), TL, new Vector2(40, -222), new Vector2(380, 54), PanelMid, 22);
            return root;
        }

        GameObject BuildResults(Transform canvas)
        {
            var root = Fill(canvas, "ResultsPanel", Vector2.zero, Vector2.zero, new Color(0.03f, 0.04f, 0.06f, 0.55f)).gameObject;
            var c = At(root.transform, "Card", C, C, Vector2.zero, new Vector2(560, 420), PanelDark);
            TxtAt(c, "RESULTS", 36, TextAnchor.MiddleCenter, Txt, TL, new Vector2(0, -16), new Vector2(560, 54), true);
            _resultsText = TxtAt(c, "", 23, TextAnchor.UpperLeft, Txt, TL, new Vector2(36, -84), new Vector2(488, 180));
            BtnAt(c, "RACE AGAIN", () => Manager?.RestartRace(), TL, new Vector2(36, -276), new Vector2(238, 56), Accent, 22);
            BtnAt(c, "MENU", () => Manager?.GoMenu(), TL, new Vector2(288, -276), new Vector2(238, 56), PanelMid, 22);
            return root;
        }

        // ---------- show/refresh API ----------

        void Update()
        {
            if (_notifyText != null && Time.unscaledTime > _notifyUntil && _notifyText.gameObject.activeSelf)
                _notifyText.gameObject.SetActive(false);
            if (_resetButtonLabel != null && _resetConfirmUntil > 0f && Time.unscaledTime > _resetConfirmUntil)
            {
                _resetConfirmUntil = 0f;
                _resetButtonLabel.text = "RESET SAVE";
            }
            if (_hudPanel != null && _hudPanel.activeSelf && Manager != null) RefreshHud(Manager);
            if (_fullMapOpen) UpdateFullMapDots();
        }

        public void Notify(string msg)
        {
            if (_notifyText == null) return;
            _notifyText.text = msg;
            _notifyText.gameObject.SetActive(true);
            _notifyUntil = Time.unscaledTime + 2.6f;
        }

        public void SetCountdown(string text)
        {
            if (_countdownText == null) return;
            _countdownText.text = text;
            _countdownText.gameObject.SetActive(!string.IsNullOrEmpty(text));
        }

        public void ShowMenu(GameManager m)
        {
            EnsureBuilt();
            SetFullMapOpen(false);
            if (_settingsPanel != null) _settingsPanel.SetActive(false);
            if (_helpPanel != null) _helpPanel.SetActive(false);
            _menuPanel.SetActive(true);
            _garagePanel.SetActive(false);
            _hudPanel.SetActive(false);
            _pausePanel.SetActive(false);
            _resultsPanel.SetActive(false);
            RefreshMenu(m);
        }

        public void ShowGarage(GameManager m)
        {
            EnsureBuilt();
            SetFullMapOpen(false);
            if (_settingsPanel != null) _settingsPanel.SetActive(false);
            if (_helpPanel != null) _helpPanel.SetActive(false);
            _menuPanel.SetActive(false);
            _garagePanel.SetActive(true);
            _hudPanel.SetActive(false);
            _pausePanel.SetActive(false);
            _resultsPanel.SetActive(false);
            RefreshGarage(m);
        }

        public void ShowMenuPanelOff() { if (_menuPanel != null) _menuPanel.SetActive(false); }
        public void ShowGaragePanelOff() { if (_garagePanel != null) _garagePanel.SetActive(false); }

        public void ShowHud(bool show)
        {
            EnsureBuilt();
            if (show) _hudPanel.SetActive(true);
            else if (_hudPanel != null) _hudPanel.SetActive(false);
        }

        public void ShowPause(bool show)
        {
            EnsureBuilt();
            if (show) SetFullMapOpen(false);
            _pausePanel.SetActive(show);
        }

        public void ShowResultsPanel(string text)
        {
            EnsureBuilt();
            SetFullMapOpen(false);
            if (_resultsText != null) _resultsText.text = text;
            _resultsPanel.SetActive(true);
        }

        public void HideResults()
        {
            if (_resultsPanel != null) _resultsPanel.SetActive(false);
        }

        public void RefreshMenu(GameManager m)
        {
            if (m == null || m.Profile == null) return;
            var p = m.Profile;
            string name = string.IsNullOrEmpty(p.Name) ? "Driver" : p.Name.Trim();
            string initials = name.Length >= 2 ? name.Substring(0, 2).ToUpperInvariant() : name.ToUpperInvariant();
            if (_menuAvatar != null) _menuAvatar.text = initials;
            if (_menuName != null) _menuName.text = name.ToUpperInvariant();
            if (_menuLevel != null) _menuLevel.text = $"LV {1 + p.Races / 3}";
            if (_menuRank != null)
                _menuRank.text = p.Wins >= 10 ? "RALLY ACE" : p.Wins >= 3 ? "ROAD RACER" : p.Races > 0 ? "RISING DRIVER" : "ROOKIE DRIVER";
            if (_menuProfile != null) _menuProfile.text = $"{p.Races} races · {p.Wins} wins";
            if (_menuCredits != null) _menuCredits.text = Economy.FormatCredits(p.Money);

            GameData.Load();
            int owned = p.Owned != null ? p.Owned.Count : 1;
            int totalCars = GameData.Cars.Length;
            if (_menuFleet != null) _menuFleet.text = $"{owned}/{totalCars} CARS";
            if (_menuOwnedBadge != null) _menuOwnedBadge.text = owned.ToString();
            if (_menuGarageSub != null) _menuGarageSub.text = $"{owned}/{totalCars} cars · Tune, paint, buy";
            if (_menuFreeSub != null) _menuFreeSub.text = "Open world · no timer";

            var cur = p.CurrentDef();
            var tuning = p.TuningFor(cur.id);
            if (_menuCar != null) _menuCar.text = cur.name;
            if (_menuCarSpec != null)
                _menuCarSpec.text = $"{cur.rarity} · {DriveLabel(cur.drive)} · {Mathf.RoundToInt(cur.topSpeed * tuning.TopSpeedMult * 3.6f)} km/h";

            var sel = GameData.Tracks != null && GameData.Tracks.Length > 0
                ? GameData.Tracks[Mathf.Clamp(m.SelectedTrackIndex, 0, GameData.Tracks.Length - 1)]
                : null;
            float routeM = sel != null ? m.TrackLengthOf(sel.id) : m.RouteLengthM;
            float routeKm = routeM / 1000f;
            if (_menuRoute != null) _menuRoute.text = sel != null ? sel.name : "Full Map - Quirino";
            if (_menuRouteSpec != null)
                _menuRouteSpec.text = $"{routeKm:0.0} km · 24 tiles · diff {(sel != null ? sel.difficulty : 3)}";
            if (_menuEventSpec != null)
                _menuEventSpec.text = (sel != null && sel.sprint) ? "Race · 5 rivals · 1 lap sprint" : "Race · 5 rivals";

            bool sprint = sel != null && sel.sprint;
            if (_modeRaceButton != null)
            {
                var lbl = _modeRaceButton.GetComponentInChildren<Text>();
                if (lbl != null) lbl.text = sprint ? "RACE · SPRINT" : "RACE · 3 LAPS";
                SetButtonColor(_modeRaceButton, m.IsRaceMode ? LobbyCyan : LobbyGlass);
            }
            if (_modeFreeButton != null)
            {
                var lbl = _modeFreeButton.GetComponentInChildren<Text>();
                if (lbl != null) lbl.text = "FREE DRIVE";
                SetButtonColor(_modeFreeButton, !m.IsRaceMode ? Accent : LobbyGlass);
            }
            if (_menuStartSub != null)
                _menuStartSub.text = m.IsRaceMode
                    ? (sprint ? "SPRINT · 5 RIVALS" : $"{TotalLapsOrDefault(sel)} LAPS · 5 RIVALS")
                    : "OPEN WORLD · NO TIMER";
            if (_menuWeekly != null)
                _menuWeekly.text = p.BestLapSec > 0.01f
                    ? $"BEST LAP  {FormatTime(p.BestLapSec)}"
                    : $"WEEKLY ROAD TRIP · {routeKm:0.0} KM";
            if (_menuFeed[0] != null)
                _menuFeed[0].text = sel != null ? $"{sel.name} · {routeKm:0.0} km · 24 tiles" : $"Full Map · {routeKm:0.0} km";
            if (_menuFeed[1] != null)
                _menuFeed[1].text = m.IsRaceMode ? "Race · 5 rivals · road-trip sprint" : "Free Drive · open world · no timer";
            if (_menuFeed[2] != null)
                _menuFeed[2].text = "Press M for the full map · N mutes audio · R returns to the road";
        }

        static int TotalLapsOrDefault(TrackDef t) => t != null && t.laps > 0 ? t.laps : 3;

        public void RefreshGarage(GameManager m)
        {
            if (m == null || m.Profile == null) return;
            var def = m.GarageDef();
            var tuning = m.Profile.TuningFor(def.id);
            bool owned = m.Profile.Owns(def.id);
            bool isCurrent = m.Profile.CarId == def.id;
            if (_garageTitle != null) _garageTitle.text = $"{def.name} — {def.brand} · {def.rarity}";
            if (_garageStats != null)
                _garageStats.text =
                    $"{def.tagline}\n\nTop speed {Mathf.RoundToInt(def.topSpeed * 3.6f * tuning.TopSpeedMult)} km/h · Launch {def.accel * tuning.AccelMult:0.0} m/s²\n" +
                    $"Grip {def.grip * tuning.GripMult:0.00} · Mass {Mathf.RoundToInt(def.mass * tuning.MassMult)} kg · Drive {DriveLabel(def.drive)}\n" +
                    $"Torque {def.engineTorque:0} Nm @ {def.peakTorqueRpm:0} rpm · Redline {def.redlineRpm} rpm\n" +
                    $"Gearbox {(def.gearRatios != null && def.gearRatios.Length > 0 ? def.gearRatios.Length : 6)}-speed · Final {VehiclePowertrain.StockFinalDrive(def):0.00} · Nitro x{def.nitroCharges}";
            if (_garagePrimaryButton != null)
            {
                var lbl = _garagePrimaryButton.GetComponentInChildren<Text>();
                if (lbl != null)
                    lbl.text = isCurrent ? "CURRENT CAR" : owned ? "MAKE CURRENT CAR" : $"BUY — {Economy.FormatCredits(def.price)} cr";
                bool canAct = !isCurrent && (owned || m.Profile.Money >= def.price);
                _garagePrimaryButton.interactable = canAct;
                SetButtonColor(_garagePrimaryButton, canAct ? Accent : PanelMid);
            }
            if (_garageMsg != null)
                _garageMsg.text = owned
                    ? (isCurrent ? "This is the car on the main menu." : "Owned — make it current to race it.")
                    : $"{Economy.FormatCredits(m.Profile.Money)} cr available" + (m.Profile.Money < def.price ? $" · need {Economy.FormatCredits(def.price - m.Profile.Money)} more" : "");
            string[] kinds = { "engine", "tires", "weight" };
            string[] names = { "ENGINE", "TIRES", "WEIGHT" };
            for (int i = 0; i < 3; i++)
            {
                int lvl = tuning.Level(kinds[i]);
                int cost = Economy.UpgradeCost(kinds[i], lvl);
                if (_upgradeLabels[i] != null)
                    _upgradeLabels[i].text = lvl >= Economy.UpgradeMax
                        ? $"{names[i]}  Lv {lvl}/{Economy.UpgradeMax} — MAX"
                        : $"{names[i]}  Lv {lvl}/{Economy.UpgradeMax} — {Economy.FormatCredits(cost)} cr";
                if (_upgradeButtons[i] != null)
                    _upgradeButtons[i].interactable = owned && lvl < Economy.UpgradeMax && m.Profile.Money >= cost;
            }
            if (_fdValue != null)
            {
                float stockFd = VehiclePowertrain.StockFinalDrive(def);
                _fdValue.text = $"{stockFd * tuning.FinalDriveMult:0.00}";
                _fdValue.color = Mathf.Abs(tuning.FinalDriveMult - 1f) > 0.001f ? Accent : Txt;
            }
            int gearCount = def.gearRatios != null ? def.gearRatios.Length : 0;
            for (int i = 0; i < 6; i++)
            {
                bool show = i < gearCount;
                if (_gearRows[i] != null && _gearRows[i].activeSelf != show) _gearRows[i].SetActive(show);
                if (show && _gearValues[i] != null)
                {
                    float mult = tuning.GearMult(i);
                    _gearValues[i].text = $"{def.gearRatios[i] * mult:0.00}";
                    _gearValues[i].color = Mathf.Abs(mult - 1f) > 0.001f ? Accent : Txt;
                }
            }
        }

        static string DriveLabel(string d) => d == "f" ? "FWD" : d == "a" ? "AWD" : "RWD";

        public static string FormatTime(float sec)
        {
            if (sec <= 0f) return "-:--.-";
            int m = Mathf.FloorToInt(sec / 60f);
            float s = sec - m * 60f;
            return $"{m}:{s:00.0}";
        }

        // ---------- minimap ----------

        /// <summary>World metres across the 200 px minimap diameter (horizontal;
        /// the slanted vertical axis covers more, see MinimapLookaheadMeters).</summary>
        public float MinimapVisibleSpanMeters => _mapVisibleSpan;

        /// <summary>Viewport UI pixels per world metre (pre-slant local units).</summary>
        public float MinimapPxPerMetre => MapViewportPx / Mathf.Max(_mapVisibleSpan, 0.01f);

        /// <summary>Metres of road visible ahead of the car along its heading:
        /// circle top from the forward-biased car position, slant included
        /// (~490 m at the defaults, vs ~160 m centred/unslanted before).</summary>
        public float MinimapLookaheadMeters =>
            (MapViewportPx * 0.5f / Mathf.Clamp(MinimapSlantSquash, 0.5f, 1.25f) + MinimapForwardBiasPx) / MinimapPxPerMetre;

        /// <summary>Metres visible behind the car.</summary>
        public float MinimapBehindMeters =>
            (MapViewportPx * 0.5f / Mathf.Clamp(MinimapSlantSquash, 0.5f, 1.25f) - MinimapForwardBiasPx) / MinimapPxPerMetre;

        /// <summary>
        /// Heading-up viewport mapping: rotate the world XZ offset by the car
        /// heading, then scale to UI pixels. (0,0) is the player and +y is up,
        /// so the car's forward direction points up the screen. The live HUD
        /// additionally offsets the player below centre (MinimapForwardBiasPx)
        /// and squashes the map layer along this axis (MinimapSlantSquash) for
        /// the slanted, look-ahead view; both affect map and dots equally.
        /// </summary>
        public static Vector2 MapToViewport(Vector2 worldXZ, Vector2 playerXZ, float headingRad, float pxPerMetre)
        {
            float dx = worldXZ.x - playerXZ.x;
            float dz = worldXZ.y - playerXZ.y;
            float c = Mathf.Cos(headingRad), s = Mathf.Sin(headingRad);
            return new Vector2((dx * c - dz * s) * pxPerMetre, (dx * s + dz * c) * pxPerMetre);
        }

        void BuildMinimapView(Transform parent)
        {
            var vp = At(parent, "MinimapViewport", C, C, Vector2.zero, new Vector2(MapViewportPx, MapViewportPx));
            _minimapViewport = vp;
            var bg = vp.gameObject.AddComponent<Image>();
            bg.sprite = MinimapMaskSprite();
            bg.color = new Color(0.043f, 0.063f, 0.078f, 0.85f); // #0B1014
            bg.raycastTarget = false;
            var mask = vp.gameObject.AddComponent<Mask>();
            mask.showMaskGraphic = true;

            // Slant group: squashes everything under it along screen Y (the
            // heading axis in this heading-up view) for the tilted,
            // foreshortened map look. Mask, border and north marker stay
            // outside it so the circle itself is undistorted.
            _minimapSlant = At(vp, "MapSlant", C, C, Vector2.zero, new Vector2(MapViewportPx, MapViewportPx));
            _minimapSlant.localScale = new Vector3(1f, Mathf.Clamp(MinimapSlantSquash, 0.5f, 1.25f), 1f);

            // Rotating map layer: pivot centre, spun by the (smoothed) heading.
            _minimapRotator = At(_minimapSlant, "MapRotator", C, C, Vector2.zero, new Vector2(MapViewportPx, MapViewportPx));
            _minimapMapRect = At(_minimapRotator, "MapImage", C, C, Vector2.zero, new Vector2(MapViewportPx, MapViewportPx));
            _minimapRaw = _minimapMapRect.gameObject.AddComponent<RawImage>();
            _minimapRaw.raycastTarget = false;

            // North marker rides the rim opposite the map rotation.
            var north = TxtAt(vp, "N", 13, TextAnchor.MiddleCenter, new Color(1f, 1f, 1f, 0.6f), C,
                new Vector2(0f, MapViewportPx * 0.5f - 16f), new Vector2(20f, 20f), true);
            north.gameObject.name = "North";
            _minimapNorth = north.rectTransform;

            var border = At(vp, "Border", C, C, Vector2.zero, new Vector2(MapViewportPx, MapViewportPx));
            var bi = border.gameObject.AddComponent<Image>();
            bi.sprite = MinimapBorderSprite();
            bi.color = new Color(1f, 1f, 1f, 0.35f);
            bi.raycastTarget = false;
        }

        // Radius = half the viewport -> a circle, matching the FH5-style
        // circular minimap (the rounded-rect SDF degenerates to a circle).
        static Sprite MinimapMaskSprite()
        {
            if (_mapMaskSprite == null)
                _mapMaskSprite = MakeRoundedRectSprite((int)MapViewportPx, MapViewportPx * 0.5f, false, 0f, "MinimapMask");
            return _mapMaskSprite;
        }

        static Sprite MinimapBorderSprite()
        {
            if (_mapBorderSprite == null)
                _mapBorderSprite = MakeRoundedRectSprite((int)MapViewportPx, MapViewportPx * 0.5f, true, 2f, "MinimapBorder");
            return _mapBorderSprite;
        }

        static Sprite MinimapArrowSprite()
        {
            if (_mapArrowSprite != null) return _mapArrowSprite;
            const int s = 32;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false) { name = "MinimapArrow" };
            var px = new Color32[s * s];
            var clear = new Color32(255, 255, 255, 0);
            for (int i = 0; i < px.Length; i++) px[i] = clear;
            for (int y = 4; y <= 29; y++)
            {
                float t = (y - 4f) / 25f;
                float halfW = Mathf.Lerp(9.5f, 0.6f, t);
                for (int x = 0; x < s; x++)
                {
                    float d = Mathf.Abs(x - (s - 1) * 0.5f);
                    float a = Mathf.Clamp01(halfW - d + 0.5f);
                    if (a > 0f) px[y * s + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false);
            _mapArrowSprite = Sprite.Create(tex, new Rect(0, 0, s, s), new Vector2(0.5f, 0.5f));
            return _mapArrowSprite;
        }

        // Rounded-rect alpha mask / border ring, generated at viewport size so
        // the corners stay crisp at the fixed 200x200 minimap size.
        static Sprite MakeRoundedRectSprite(int size, float radius, bool ring, float thickness, string name)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = name, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            float inner = half - radius;
            var clear = new Color32(255, 255, 255, 0);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float qx = Mathf.Abs(x - half) - inner;
                    float qy = Mathf.Abs(y - half) - inner;
                    float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
                    float dist = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - radius;
                    float a = ring
                        ? Mathf.Clamp01(Mathf.Min(-dist, dist + thickness) + 0.5f)
                        : Mathf.Clamp01(0.5f - dist);
                    px[y * size + x] = a > 0f ? new Color32(255, 255, 255, (byte)(a * 255f)) : clear;
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false);
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        // Pure minimap painter: dark plate, track ribbon over a wider casing,
        // start/finish checker. Deterministic; no scene or instance state.
        public static Texture2D GenerateMinimapTexture(TrackProfile profile, int size)
        {
            size = Mathf.Max(8, size);
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Minimap",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            var px = new Color32[size * size];
            var bg = (Color32)new Color(0.043f, 0.063f, 0.078f, 0.85f); // #0B1014
            for (int i = 0; i < px.Length; i++) px[i] = bg;

            if (profile == null || profile.Points == null || profile.Points.Length <= 0 || profile.Count <= 0)
            {
                tex.SetPixels32(px);
                tex.Apply(false);
                return tex;
            }

            // Same uniform-scale/centring mapping as the live viewport:
            // [MinX-12..MaxX+12] x [MinZ-12..MaxZ+12], world z -> texture y.
            float midX = (profile.MinX + profile.MaxX) * 0.5f;
            float midZ = (profile.MinZ + profile.MaxZ) * 0.5f;
            float maxRange = Mathf.Max(profile.MaxX - profile.MinX, profile.MaxZ - profile.MinZ) + 24f;
            float scale = (size - 1) / Mathf.Max(maxRange, 0.01f);
            float half = (size - 1) * 0.5f;

            var ribbon = new Color(0.929f, 0.929f, 0.910f, 1f); // #EDEDE8
            var casing = new Color(0.118f, 0.165f, 0.188f, 1f); // #1E2A30
            var accent = new Color(1f, 0.353f, 0.235f, 1f);     // #FF5A3C
            var checkLight = new Color(0.94f, 0.94f, 0.92f, 1f);
            var checkDark = new Color(0.07f, 0.08f, 0.09f, 1f);

            // Ribbon half-width from the track's real half-width when present,
            // clamped so tiny/huge circuits stay readable at any texture size.
            float roadHalfM = 6f;
            if (profile.HalfWidth != null && profile.HalfWidth.Length > 0)
            {
                int cnt = Mathf.Min(profile.Count, profile.HalfWidth.Length);
                float sum = 0f;
                for (int i = 0; i < cnt; i++) sum += profile.HalfWidth[i];
                if (cnt > 0) roadHalfM = sum / cnt;
            }
            // Thickened vs real road width so the ribbon stays readable at
            // the wide (600 m) slant-view zoom.
            float ribbonHalf = Mathf.Clamp(roadHalfM * scale * 1.45f, 2.5f, 16f);
            float casingHalf = ribbonHalf * 1.6f;

            void Paint(int x, int y, Color c, float a)
            {
                if (x < 0 || y < 0 || x >= size || y >= size || a <= 0f) return;
                int idx = y * size + x;
                px[idx] = Color.Lerp(px[idx], c, Mathf.Clamp01(a));
            }

            // Capsule stroke over every consecutive point pair (closing the
            // loop), AA'd by distance to the segment. One distance evaluation
            // per pixel serves both the casing and the ribbon: coverage is
            // accumulated as a maximum per pixel and composited once at the
            // end (painting directly per segment would let a later segment's
            // casing overpaint an earlier segment's ribbon).
            {
                var casingCov = new float[size * size];
                var ribbonCov = new float[size * size];
                int n = Mathf.Min(profile.Count, profile.Points.Length);
                float outerLim2 = (casingHalf + 0.5f) * (casingHalf + 0.5f);
                int segN = profile.IsSprint ? n - 1 : n; // sprint: no closing segment back to start
                for (int i = 0; i < segN; i++)
                {
                    Vector3 a = profile.Points[i];
                    Vector3 b = profile.Points[profile.IsSprint ? i + 1 : (i + 1) % n];
                    float ax = (a.x - midX) * scale + half;
                    float ay = (a.z - midZ) * scale + half;
                    float bx = (b.x - midX) * scale + half;
                    float by = (b.z - midZ) * scale + half;
                    int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(ax, bx) - casingHalf - 1f));
                    int x1 = Mathf.Min(size - 1, Mathf.CeilToInt(Mathf.Max(ax, bx) + casingHalf + 1f));
                    int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(ay, by) - casingHalf - 1f));
                    int y1 = Mathf.Min(size - 1, Mathf.CeilToInt(Mathf.Max(ay, by) + casingHalf + 1f));
                    float vx = bx - ax, vy = by - ay;
                    float len2 = vx * vx + vy * vy;
                    for (int y = y0; y <= y1; y++)
                    {
                        int row = y * size;
                        for (int x = x0; x <= x1; x++)
                        {
                            float wx = x - ax, wy = y - ay;
                            float t = len2 > 1e-6f ? Mathf.Clamp01((wx * vx + wy * vy) / len2) : 0f;
                            float dx = wx - vx * t, dy = wy - vy * t;
                            float d2 = dx * dx + dy * dy;
                            if (d2 > outerLim2) continue;
                            float dist = Mathf.Sqrt(d2);
                            int idx = row + x;
                            float cc = casingHalf + 0.5f - dist;
                            if (cc > casingCov[idx]) casingCov[idx] = cc;
                            float rc = ribbonHalf + 0.5f - dist;
                            if (rc > ribbonCov[idx]) ribbonCov[idx] = rc;
                        }
                    }
                }
                for (int idx = 0; idx < px.Length; idx++)
                {
                    if (casingCov[idx] > 0f) px[idx] = Color.Lerp(px[idx], casing, Mathf.Clamp01(casingCov[idx]));
                    if (ribbonCov[idx] > 0f) px[idx] = Color.Lerp(px[idx], ribbon, Mathf.Clamp01(ribbonCov[idx]));
                }
            }

            // Start/finish: accent disc with a small checkered band across it.
            // (FrameAt(0).Position == Points[0] for a built profile; Points[0]
            // keeps this painter usable on minimal synthetic profiles too.)
            Vector3 s0 = profile.Points[0];
            Vector3 s1 = profile.Points[profile.Points.Length > 1 ? 1 : 0];
            float sx = (s0.x - midX) * scale + half;
            float sy = (s0.z - midZ) * scale + half;
            float fx = s1.x - s0.x, fz = s1.z - s0.z;
            float fl = Mathf.Sqrt(fx * fx + fz * fz);
            if (fl < 1e-4f) { fx = 0f; fz = 1f; fl = 1f; }
            fx /= fl; fz /= fl;
            float rx = fz, rz = -fx;
            float mr = Mathf.Max(ribbonHalf * 1.5f, 5f);
            int mx0 = Mathf.Max(0, Mathf.FloorToInt(sx - mr - 1f));
            int mx1 = Mathf.Min(size - 1, Mathf.CeilToInt(sx + mr + 1f));
            int my0 = Mathf.Max(0, Mathf.FloorToInt(sy - mr - 1f));
            int my1 = Mathf.Min(size - 1, Mathf.CeilToInt(sy + mr + 1f));
            for (int y = my0; y <= my1; y++)
            {
                for (int x = mx0; x <= mx1; x++)
                {
                    float dx = x - sx, dy = y - sy;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(mr - dist + 0.5f);
                    if (a <= 0f) continue;
                    float u = dx * rx + dy * rz;
                    float v = dx * fx + dy * fz;
                    Color c;
                    if (Mathf.Abs(u) < mr * 0.9f && Mathf.Abs(v) < mr * 0.45f)
                    {
                        const float cell = 3f;
                        int cu = Mathf.FloorToInt((u + mr) / cell);
                        int cv = Mathf.FloorToInt((v + mr * 0.45f) / cell);
                        c = ((cu + cv) & 1) == 0 ? checkLight : checkDark;
                    }
                    else c = accent;
                    Paint(x, y, c, a);
                }
            }

            tex.SetPixels32(px);
            tex.Apply(false);
            return tex;
        }

        public void BuildMinimap(TrackProfile profile, bool fullMapLocal = false)
        {
            if (profile == null || profile.Points == null || profile.Points.Length <= 0 || profile.Count <= 0) return;

            if (fullMapLocal)
            {
                _fullMapLocalMinimap = true;
                _mapTexSize = FullMapMiniTexSize;
                _mapVisibleSpan = MapDefaultSpanM;
                _mapScale = (_mapTexSize - 1) / FullMapMiniSpanM;
                _mapDisplayScale = MinimapPxPerMetre / _mapScale;
                _mapMidX = profile.Points[0].x; _mapMidZ = profile.Points[0].z;
                _mapMinX = _mapMidX - FullMapMiniSpanM * 0.5f; _mapMaxX = _mapMidX + FullMapMiniSpanM * 0.5f;
                _mapMinZ = _mapMidZ - FullMapMiniSpanM * 0.5f; _mapMaxZ = _mapMidZ + FullMapMiniSpanM * 0.5f;
                _mapHeadingDeg = 0f; _mapHeadingInit = false;
                _fmMiniCenter = new Vector2(float.MaxValue, float.MaxValue);
                _fmMiniNextUpdate = 0f;
                if (_minimapRaw != null)
                {
                    if (_fmMiniTex == null || _fmMiniTex.width != _mapTexSize)
                    {
                        if (_fmMiniTex != null) Destroy(_fmMiniTex);
                        _fmMiniTex = new Texture2D(_mapTexSize, _mapTexSize, TextureFormat.RGBA32, false)
                        {
                            name = "FullMapMinimap",
                            filterMode = FilterMode.Bilinear,
                            wrapMode = TextureWrapMode.Clamp,
                        };
                        _fmMiniPx = new Color32[_mapTexSize * _mapTexSize];
                    }
                    _minimapRaw.texture = _fmMiniTex;
                    if (_minimapMapRect != null)
                    {
                        float mapPx = _mapTexSize * _mapDisplayScale;
                        _minimapMapRect.sizeDelta = new Vector2(mapPx, mapPx);
                    }
                }
                if (_minimapRotator != null) _minimapRotator.localRotation = Quaternion.identity;
                EnsureMapDots();
                return;
            }
            _fullMapLocalMinimap = false;
            _mapTexSize = MapTexSize;

            // Mapping state first so the public values stay valid even when
            // no HUD view has been built yet.
            _mapMinX = profile.MinX - 12f; _mapMaxX = profile.MaxX + 12f;
            _mapMinZ = profile.MinZ - 12f; _mapMaxZ = profile.MaxZ + 12f;
            _mapMidX = (profile.MinX + profile.MaxX) * 0.5f;
            _mapMidZ = (profile.MinZ + profile.MaxZ) * 0.5f;
            float maxRange = Mathf.Max(_mapMaxX - _mapMinX, _mapMaxZ - _mapMinZ);
            _mapScale = (MapTexSize - 1) / Mathf.Max(maxRange, 0.01f);
            _mapVisibleSpan = Mathf.Clamp(maxRange, 1f, MapDefaultSpanM);
            _mapDisplayScale = MinimapPxPerMetre / _mapScale;
            _mapHeadingDeg = 0f;
            _mapHeadingInit = false;

            if (_minimapRaw == null) return;
            _minimapRaw.texture = GenerateMinimapTexture(profile, MapTexSize);
            if (_minimapMapRect != null)
            {
                float mapPx = MapTexSize * _mapDisplayScale;
                _minimapMapRect.sizeDelta = new Vector2(mapPx, mapPx);
            }
            if (_minimapRotator != null) _minimapRotator.localRotation = Quaternion.identity;
            EnsureMapDots();
        }

        void EnsureMapDots()
        {
            if (_mapDots.Count > 0 || _minimapViewport == null) return;
            // Dots live under the slant group so the squash/bias applied here
            // in local heading-frame coords matches the map texture exactly.
            Transform dotParent = _minimapSlant != null ? _minimapSlant : _minimapViewport;
            var arrow = At(dotParent, "PlayerArrow", C, C, Vector2.zero, new Vector2(18f, 18f));
            var aimg = arrow.gameObject.AddComponent<Image>();
            aimg.sprite = MinimapArrowSprite();
            aimg.raycastTarget = false;
            _mapDots.Add(arrow);
            for (int i = 1; i < 6; i++)
            {
                // FH5 draws other cars as small neutral dots (player = white arrow).
                var dot = At(dotParent, $"Dot{i}", C, C, Vector2.zero, new Vector2(10f, 10f), new Color(0.80f, 0.84f, 0.88f, 0.95f));
                var dimg = dot.gameObject.GetComponent<Image>();
                if (dimg != null) dimg.raycastTarget = false;
                _mapDots.Add(dot);
            }
        }

        // ---------- full-map overlay (M) ----------

        public bool FullMapOpen => _fullMapOpen;

        public void ToggleFullMap() => SetFullMapOpen(!_fullMapOpen);

        public void SetFullMapOpen(bool open)
        {
            EnsureBuilt();
            if (open == _fullMapOpen) return;
            if (open)
            {
                if (Manager == null || Manager.PlayerRoot == null) return;
                BuildFullMapOverlay();
                if (_fullMapTex == null)
                {
                    int s = FullMapOverlayTexSize;
                    _fullMapPx = new Color32[s * s];
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    bool ok = Manager.PaintFullMapOverview(_fullMapPx, s,
                        out _fullMapMinX, out _fullMapMinZ, out _fullMapSpanM);
                    if (!ok || _fullMapSpanM <= 1f)
                    {
                        _fullMapPx = null;
                        return;
                    }
                    _fullMapTex = new Texture2D(s, s, TextureFormat.RGBA32, false)
                    {
                        name = "FullMapOverview",
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp,
                    };
                    _fullMapTex.SetPixels32(_fullMapPx);
                    _fullMapTex.Apply(false);
                    _fullMapPx = null; // texture owns the pixels now
                    Debug.Log($"KareraUI: full map overview built in {sw.ElapsedMilliseconds} ms size={s} span={_fullMapSpanM:0} m");
                }
                if (_fullMapRaw != null) _fullMapRaw.texture = _fullMapTex;
                if (_fullMapOverlay == null)
                {
                    Debug.LogWarning($"KareraUI: full map overlay missing (canvas={_canvasRoot != null}, menu={_menuPanel != null})");
                    return;
                }
                _fullMapOverlay.SetActive(true);
                _fullMapOpen = true;
                ResetFullMapView();
                UpdateFullMapDots();
            }
            else if (_fullMapOverlay != null) _fullMapOverlay.SetActive(false);
            _fullMapOpen = open;
        }

        static readonly Vector2 TC = new Vector2(0.5f, 1f);

        void BuildFullMapOverlay()
        {
            Transform parent = _canvasRoot != null ? _canvasRoot : (_menuPanel != null ? _menuPanel.transform.parent : null);
            if (_fullMapOverlay != null || parent == null)
            {
                Debug.LogWarning($"KareraUI: full map overlay build skipped overlay={_fullMapOverlay != null} parent={parent != null} canvas={_canvasRoot != null} menu={_menuPanel != null} built={_built}");
                return;
            }
            var root = Fill(parent, "FullMapOverlay", Vector2.zero, Vector2.zero,
                new Color(0.012f, 0.016f, 0.022f, 0.90f)).gameObject;
            _fullMapOverlay = root;
            var bgi = root.GetComponent<Image>();
            if (bgi != null) bgi.raycastTarget = true;

            const float panelW = 1260f, panelH = 990f;
            var panel = At(root.transform, "FullMapPanel", C, C, new Vector2(-165f, 0f), new Vector2(panelW, panelH),
                new Color(0.045f, 0.052f, 0.065f, 0.98f));
            var pimg = panel.GetComponent<Image>();
            if (pimg != null) pimg.raycastTarget = true;

            TxtAt(panel, "QUIRINO · FULL MAP", 28, TextAnchor.MiddleLeft, Accent, TL,
                new Vector2(24, -12), new Vector2(620, 36), true);
            TxtAt(panel, "20.8 × 28.2 km · 24 tiles · north up · drag to pan · scroll to zoom",
                14, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(26, -46), new Vector2(860, 22));
            TxtAt(panel, "M · CLOSE MAP", 16, TextAnchor.MiddleRight, Txt, TR,
                new Vector2(-22, -26), new Vector2(220, 26), true);

            // Landscape map viewport with clip mask + pan/zoom interaction.
            var frame = At(panel, "MapFrame", TC, TC, new Vector2(0f, -78f),
                new Vector2(FullMapViewportW + 6f, FullMapViewportH + 6f),
                new Color(1f, 0.55f, 0.12f, 0.35f));
            var fimg = frame.GetComponent<Image>();
            if (fimg != null) fimg.raycastTarget = false;

            _fullMapViewport = At(panel, "MapViewport", TC, TC, new Vector2(0f, -78f),
                new Vector2(FullMapViewportW, FullMapViewportH));
            var vimg = _fullMapViewport.gameObject.AddComponent<Image>();
            vimg.color = new Color(0.028f, 0.036f, 0.045f, 1f);
            vimg.raycastTarget = true;
            _fullMapViewport.gameObject.AddComponent<RectMask2D>();
            var pz = _fullMapViewport.gameObject.AddComponent<FullMapPanZoom>();
            pz.ui = this; pz.viewport = _fullMapViewport;

            _fullMapMapRect = At(_fullMapViewport, "Map", C, C, Vector2.zero,
                new Vector2(FullMapBaseW, FullMapBaseH));
            _fullMapRaw = _fullMapMapRect.gameObject.AddComponent<RawImage>();
            _fullMapRaw.raycastTarget = false;
            _fullMapRaw.color = Color.white;

            // Subtle A1..F4 tile labels (move/pan with the map).
            _fullMapTileLabels = At(_fullMapMapRect, "TileLabels", C, C, Vector2.zero,
                new Vector2(FullMapBaseW, FullMapBaseH));
            for (int r = 0; r < 6; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    string tid = ((char)('A' + r)).ToString() + (c + 1);
                    var lt = TxtAt(_fullMapTileLabels, tid, 12, TextAnchor.MiddleCenter,
                        new Color(0.82f, 0.90f, 0.96f, 0.44f), C, Vector2.zero, new Vector2(40f, 18f), true);
                    _fullMapTileLabelRects[r * 4 + c] = lt.rectTransform;
                }
            }

            _fullMapDots = At(_fullMapMapRect, "Dots", C, C, Vector2.zero,
                new Vector2(FullMapBaseW, FullMapBaseH));
            // Dark under-arrow so the white marker stays readable on the
            // dense street grids in town.
            var you = At(_fullMapDots, "You", C, C, Vector2.zero, new Vector2(22f, 22f));
            var shadow = At(you, "Shadow", C, C, Vector2.zero, new Vector2(22f, 22f),
                new Color(0.02f, 0.025f, 0.03f, 0.94f));
            var simg = shadow.gameObject.GetComponent<Image>();
            if (simg != null) { simg.sprite = MinimapArrowSprite(); simg.raycastTarget = false; }
            var arrow = At(you, "Arrow", C, C, Vector2.zero, new Vector2(15f, 15f));
            var aimg = arrow.gameObject.AddComponent<Image>();
            aimg.sprite = MinimapArrowSprite();
            aimg.color = Color.white;
            aimg.raycastTarget = false;
            _fullMapDotList.Add(you);
            for (int i = 1; i < 6; i++)
            {
                var dot = At(_fullMapDots, $"Dot{i}", C, C, Vector2.zero, new Vector2(8f, 8f),
                    new Color(0.80f, 0.84f, 0.88f, 0.95f));
                var dimg = dot.gameObject.GetComponent<Image>();
                if (dimg != null) dimg.raycastTarget = false;
                _fullMapDotList.Add(dot);
            }

            // Zoom / pan controls over the viewport (outside the clip mask).
            var controls = At(panel, "MapControls", TC, TC, new Vector2(0f, -78f),
                new Vector2(FullMapViewportW, FullMapViewportH));
            var ctrlCol = new Color(0.05f, 0.065f, 0.085f, 0.94f);
            CardButton(controls, "−", () => ZoomFullMapBy(1f / 1.22f), TR, TR,
                new Vector2(-12f, -12f), new Vector2(42f, 36f), ctrlCol, 20);
            CardButton(controls, "+", () => ZoomFullMapBy(1.22f), TR, TR,
                new Vector2(-60f, -12f), new Vector2(42f, 36f), ctrlCol, 20);
            CardButton(controls, "FIT", FitFullMapWhole, TR, TR,
                new Vector2(-108f, -12f), new Vector2(64f, 36f), ctrlCol, 13);
            CardButton(controls, "CAR", FocusFullMapOnPlayer, TR, TR,
                new Vector2(-178f, -12f), new Vector2(64f, 36f), ctrlCol, 13);
            var zpill = At(controls, "ZoomPill", TR, TR, new Vector2(-248f, -12f), new Vector2(86f, 36f), ctrlCol);
            var zimg = zpill.GetComponent<Image>();
            if (zimg != null) zimg.raycastTarget = false;
            _fullMapZoomLabel = TxtAt(zpill, "1.00×", 13, TextAnchor.MiddleCenter, Txt, C,
                Vector2.zero, new Vector2(86f, 36f), true);
            var hintBg = At(controls, "HintBg", BL, BL, new Vector2(8f, 6f), new Vector2(474f, 30f),
                new Color(0.03f, 0.04f, 0.055f, 0.82f));
            var himg = hintBg.GetComponent<Image>();
            if (himg != null) himg.raycastTarget = false;
            var hint = TxtAt(hintBg, "DRAG TO PAN  ·  SCROLL TO ZOOM  ·  CLICK TILE TO TELEPORT",
                11, TextAnchor.MiddleLeft, new Color(1f, 1f, 1f, 0.78f), TL,
                new Vector2(12f, 5f), new Vector2(450f, 20f), true);
            hint.raycastTarget = false;

            // Legend below the map.
            void Legend(int idx, Color32 sw, string title, string sub)
            {
                float x = 28f + idx * 238f;
                var swatch = At(panel, "LegendSw" + idx, TL, TL, new Vector2(x, -856f), new Vector2(26f, 12f), sw);
                var si = swatch.GetComponent<Image>();
                if (si != null) si.raycastTarget = false;
                TxtAt(panel, title, 13, TextAnchor.MiddleLeft, Txt, TL, new Vector2(x + 34f, -848f), new Vector2(198f, 20f), true);
                TxtAt(panel, sub, 11, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(x + 34f, -868f), new Vector2(198f, 18f));
            }
            Legend(0, FullMapMapStyle.RoadFourLane, "4-LANE MAIN ROAD", "trunk · main highway");
            Legend(1, FullMapMapStyle.RoadTwoLaneBike, "2-LANE + BIKE LANE", "secondary · tertiary");
            Legend(2, FullMapMapStyle.RoadTwoLane, "2-LANE ROAD", "residential · local");
            Legend(3, FullMapMapStyle.RoadLane1, "1-LANE ROAD", "service · access");
            Legend(4, FullMapMapStyle.Route, "ROUTE", "pink line · 47.2 km road trip");
            TxtAt(panel, "F is the short southern row · race/lap progress is preserved when teleporting",
                12, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(28f, -902f), new Vector2(900f, 20f));

            // Tile teleport panel (right of the map): 4 x 6 grid A1..F4,
            // north-up so the buttons match the overview orientation.
            var tp = Card(root.transform, "TileTeleportPanel", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-20f, 0f), new Vector2(310f, 560f),
                new Color(0.045f, 0.055f, 0.08f, 0.97f), true);
            TxtAt(tp, "TELEPORT TO TILE", 20, TextAnchor.MiddleLeft, Accent, TL,
                new Vector2(16, -12), new Vector2(278, 28), true);
            TxtAt(tp, "Click a tile · car lands on nearest road", 11, TextAnchor.MiddleLeft, TxtDim, TL,
                new Vector2(16, -42), new Vector2(280, 18));
            _fullMapTileInfo = TxtAt(tp, "Current tile: —", 15, TextAnchor.MiddleLeft, LobbyGoldTxt, TL,
                new Vector2(16, -66), new Vector2(278, 24), true);
            for (int r = 0; r < 6; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    string tid = ((char)('A' + r)).ToString() + (c + 1);
                    var tb = CardButton(tp, tid, () =>
                    {
                        if (Manager != null && Manager.TeleportToTile(tid))
                            FocusFullMapOnPlayer();
                        UpdateFullMapDots();
                    }, TL, TL, new Vector2(16 + c * 71f, -(100 + r * 54f)),
                        new Vector2(63f, 46f), FullMapTileIdle, 16);
                    _fullMapTileButtons[r * 4 + c] = tb;
                }
            }
            TxtAt(tp, "F is the short southern row.\nTeleport keeps race/lap progress.\nM closes the map.",
                11, TextAnchor.UpperLeft, TxtDim, TL, new Vector2(16, -436), new Vector2(278, 64));

            _fullMapOverlay.SetActive(false);
        }

        // ---------- full-map pan / zoom ----------

        public void FullMapPan(Vector2 delta)
        {
            if (!_fullMapOpen || _fullMapMapRect == null) return;
            _fmPanX += delta.x;
            _fmPanY += delta.y;
            ApplyFullMapView();
        }

        public void FullMapZoomAt(float scroll, Vector2 relToCenter)
        {
            if (!_fullMapOpen || _fullMapMapRect == null) return;
            float old = _fmZoom;
            float neu = Mathf.Clamp(old * Mathf.Pow(1.18f, scroll), FullMapMinZoom, FullMapMaxZoom);
            if (Mathf.Abs(neu - old) < 0.0001f) return;
            float k = neu / old;
            _fmPanX = relToCenter.x - (relToCenter.x - _fmPanX) * k;
            _fmPanY = relToCenter.y - (relToCenter.y - _fmPanY) * k;
            _fmZoom = neu;
            ApplyFullMapView();
        }

        void ZoomFullMapBy(float factor)
        {
            if (_fullMapMapRect == null) return;
            float neu = Mathf.Clamp(_fmZoom * factor, FullMapMinZoom, FullMapMaxZoom);
            if (Mathf.Abs(neu - _fmZoom) < 0.0001f) return;
            float k = neu / _fmZoom;
            _fmPanX *= k;
            _fmPanY *= k;
            _fmZoom = neu;
            ApplyFullMapView();
        }

        void FitFullMapWhole()
        {
            _fmZoom = FullMapMinZoom;
            _fmPanX = 0f; _fmPanY = 0f;
            ApplyFullMapView();
        }

        void ResetFullMapView()
        {
            _fmZoom = FullMapDefaultZoom;
            CenterFullMapOnPlayerInternal();
        }

        void FocusFullMapOnPlayer()
        {
            _fmZoom = Mathf.Max(_fmZoom, 2.0f);
            CenterFullMapOnPlayerInternal();
        }

        void CenterFullMapOnPlayerInternal()
        {
            if (Manager == null || Manager.PlayerRoot == null)
            {
                _fmPanX = 0f; _fmPanY = 0f;
                ApplyFullMapView();
                return;
            }
            var p = Manager.PlayerRoot.position;
            float cw = FullMapBaseW * _fmZoom, ch = FullMapBaseH * _fmZoom;
            float cx = (FullMapMapStyle.WorldMinX + FullMapMapStyle.WorldMaxX) * 0.5f;
            float cz = (FullMapMapStyle.WorldMinZ + FullMapMapStyle.WorldMaxZ) * 0.5f;
            _fmPanX = -((p.x - cx) / FullMapMapStyle.WorldW) * cw;
            _fmPanY = -((p.z - cz) / FullMapMapStyle.WorldH) * ch;
            ApplyFullMapView();
        }

        void ApplyFullMapView()
        {
            if (_fullMapMapRect == null) return;
            float cw = FullMapBaseW * _fmZoom, ch = FullMapBaseH * _fmZoom;
            float maxX = Mathf.Max(0f, (cw - FullMapViewportW) * 0.5f);
            float maxY = Mathf.Max(0f, (ch - FullMapViewportH) * 0.5f);
            _fmPanX = Mathf.Clamp(_fmPanX, -maxX, maxX);
            _fmPanY = Mathf.Clamp(_fmPanY, -maxY, maxY);
            _fullMapMapRect.sizeDelta = new Vector2(cw, ch);
            _fullMapMapRect.anchoredPosition = new Vector2(_fmPanX, _fmPanY);
            if (_fullMapDots != null) _fullMapDots.sizeDelta = new Vector2(cw, ch);
            if (_fullMapTileLabels != null) _fullMapTileLabels.sizeDelta = new Vector2(cw, ch);
            // Crop the square overview texture to the exact world rectangle
            // (3.5% padding is only needed for the texel border, not the view).
            if (_fullMapRaw != null && _fullMapSpanM > 1f)
            {
                float u0 = (FullMapMapStyle.WorldMinX - _fullMapMinX) / _fullMapSpanM;
                float u1 = (FullMapMapStyle.WorldMaxX - _fullMapMinX) / _fullMapSpanM;
                float v0 = (FullMapMapStyle.WorldMinZ - _fullMapMinZ) / _fullMapSpanM;
                float v1 = (FullMapMapStyle.WorldMaxZ - _fullMapMinZ) / _fullMapSpanM;
                _fullMapRaw.uvRect = new Rect(u0, v0, u1 - u0, v1 - v0);
            }
            UpdateFullMapTileLabels(cw, ch);
            if (_fullMapZoomLabel != null) _fullMapZoomLabel.text = $"{_fmZoom:0.00}×";
            UpdateFullMapDots();
        }

        void UpdateFullMapTileLabels(float cw, float ch)
        {
            float[] colX = { -7800f, -2600f, 2600f, 7800f };
            float[] rowZ = { 10400f, 5200f, 0f, -5200f, -10400f, -14117.48f };
            float cx = (FullMapMapStyle.WorldMinX + FullMapMapStyle.WorldMaxX) * 0.5f;
            float cz = (FullMapMapStyle.WorldMinZ + FullMapMapStyle.WorldMaxZ) * 0.5f;
            for (int r = 0; r < 6; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    var rt = _fullMapTileLabelRects[r * 4 + c];
                    if (rt == null) continue;
                    rt.anchoredPosition = new Vector2(
                        (colX[c] - cx) / FullMapMapStyle.WorldW * cw,
                        (rowZ[r] - cz) / FullMapMapStyle.WorldH * ch);
                }
            }
        }

        void UpdateFullMapTileHighlight()
        {
            if (Manager == null) return;
            string cur = Manager.CurrentTileId;
            if (_fullMapTileInfo != null)
                _fullMapTileInfo.text = string.IsNullOrEmpty(cur) ? "Current tile: —" : $"Current tile: {cur}";
            for (int r = 0; r < 6; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    var b = _fullMapTileButtons[r * 4 + c];
                    if (b == null) continue;
                    string id = ((char)('A' + r)).ToString() + (c + 1);
                    SetButtonColor(b, id == cur ? Accent : FullMapTileIdle);
                }
            }
        }

        void UpdateFullMapDots()
        {
            UpdateFullMapTileHighlight();
            if (!_fullMapOpen || Manager == null || _fullMapDotList.Count == 0 || _fullMapSpanM <= 1f) return;
            var player = Manager.PlayerRoot;
            if (player == null) return;
            float cw = _fullMapMapRect != null ? _fullMapMapRect.sizeDelta.x : FullMapBaseW;
            float ch = _fullMapMapRect != null ? _fullMapMapRect.sizeDelta.y : FullMapBaseH;
            Vector2 MapPos(float wx, float wz) => new Vector2(
                (wx - FullMapMapStyle.WorldMinX) / FullMapMapStyle.WorldW * cw - cw * 0.5f,
                (wz - FullMapMapStyle.WorldMinZ) / FullMapMapStyle.WorldH * ch - ch * 0.5f);

            Vector3 fwd = player.forward;
            float yawDeg = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
            var pdot = _fullMapDotList[0];
            pdot.anchoredPosition = MapPos(player.position.x, player.position.z);
            pdot.localRotation = Quaternion.Euler(0f, 0f, -yawDeg);
            pdot.gameObject.SetActive(true);

            int di = 1;
            for (int i = 0; i < Manager.Bots.Count && di < _fullMapDotList.Count; i++)
            {
                var b = Manager.Bots[i];
                var dot = _fullMapDotList[di];
                if (b != null && b.Built != null && b.Built.Root != null)
                {
                    Vector3 bp = b.Built.Root.transform.position;
                    dot.anchoredPosition = MapPos(bp.x, bp.z);
                    dot.localRotation = Quaternion.identity;
                    dot.gameObject.SetActive(true);
                }
                else dot.gameObject.SetActive(false);
                di++;
            }
            for (; di < _fullMapDotList.Count; di++) _fullMapDotList[di].gameObject.SetActive(false);
        }

        void PlaceDot(int i, Vector2 worldXZ, Vector2 playerXZ, float headingRad, float pxPerMetre)
        {
            if (i < 0 || i >= _mapDots.Count || _mapDots[i] == null) return;
            var p = MapToViewport(worldXZ, playerXZ, headingRad, pxPerMetre);
            p.y -= MinimapForwardBiasPx; // car rides below centre: more road ahead in view
            _mapDots[i].anchoredPosition = p;
            if (!_mapDots[i].gameObject.activeSelf) _mapDots[i].gameObject.SetActive(true);
        }

        public void RefreshHud(GameManager m)
        {
            if (m == null || m.PlayerCtrl == null) return;
            var c = m.PlayerCtrl;
            if (_hudInfo != null)
            {
                int ip = m.IsRaceMode ? m.PlayerPlace : -1, it = m.IsRaceMode ? m.TotalRacers : -1;
                int ir = m.IsRaceMode ? 1 : 0;
                if (ip != _hudInfoPlace || it != _hudInfoTotal || ir != _hudInfoRace)
                {
                    _hudInfoPlace = ip; _hudInfoTotal = it; _hudInfoRace = ir;
                    _hudInfo.text = m.IsRaceMode ? $"P{ip}/{it}" : "FREE DRIVE";
                }
            }
            if (_hudTime != null)
            {
                if (m.IsFullMapWorld)
                {
                    float routeKm = Mathf.Max(0.01f, m.RouteLengthM / 1000f);
                    if (m.IsRaceMode)
                    {
                        float doneKm = Mathf.Clamp(m.PlayerRouteDistance / 1000f, 0f, routeKm);
                        _hudTime.text = $"Road trip  {doneKm:0.0} / {routeKm:0.0} km  ·  {FormatTime(m.RaceTimeSec)}\nLast {FormatTime(m.LastLapSec)}   Best {FormatTime(m.BestLapSecSession)}";
                    }
                    else
                    {
                        _hudTime.text = $"Road trip  ·  {routeKm:0.0} km real OSM route\nTime {FormatTime(m.RaceTimeSec)}";
                    }
                }
                else
                {
                    _hudTime.text = m.IsRaceMode
                        ? $"Lap {m.CurrentLap}/{m.TotalLaps}   ·   {FormatTime(m.RaceTimeSec)}\nLast {FormatTime(m.LastLapSec)}   Best {FormatTime(m.BestLapSecSession)}"
                        : $"Time {FormatTime(m.RaceTimeSec)}";
                }
            }
            // DisplaySpeedKmh is the car's own-scale speed: the miniature drives at
            // scaled world speeds but the speedo reads like the full-size car, so
            // the numbers are meaningful and precise to the car's speed.
            int kmh = Mathf.RoundToInt(c.DisplaySpeedKmh);
            if (_hudSpeed != null && kmh != _hudSpeedShown) { _hudSpeedShown = kmh; _hudSpeed.text = HudInt(kmh); }
            int gearVal = c.IsReversing ? -1 : c.GearIndex;
            if (_hudGear != null && gearVal != _hudGearShown) { _hudGearShown = gearVal; _hudGear.text = gearVal < 0 ? "R" : HudInt(gearVal); }
            if (_rpmFill != null) _rpmFill.localScale = new Vector3(Mathf.Clamp01(c.Rpm01), 1f, 1f);
            // AE86 cluster (Trueno only): swap digital speed/RPM bar for analog needles.
            bool isTrueno = m.Profile != null && m.Profile.CurrentDef() != null && m.Profile.CurrentDef().id == "trueno";
            if (_ae86Cluster != null && _ae86Cluster.gameObject.activeSelf != isTrueno)
            {
                _ae86Cluster.gameObject.SetActive(isTrueno);
                if (_hudSpeed != null) _hudSpeed.gameObject.SetActive(!isTrueno);
                if (_rpmFill != null) _rpmFill.parent.gameObject.SetActive(!isTrueno);
                if (_hudGear != null) _hudGear.gameObject.SetActive(!isTrueno); // gear lives in the cluster for Trueno
            }
            if (_ae86GearText != null && gearVal != _ae86GearShown) { _ae86GearShown = gearVal; _ae86GearText.text = gearVal < 0 ? "R" : HudInt(gearVal); }
            if (_ae86DigSpeed != null && kmh != _ae86SpeedShown) { _ae86SpeedShown = kmh; _ae86DigSpeed.text = HudInt(kmh); }
            if (isTrueno && _ae86SpeedNeedle != null)
            {
                // 270 deg sweep: 0 at down-left (rotation +135) clockwise to max.
                // Dial range follows the car's real top speed (incl. nitro) so
                // the needle uses the whole sweep instead of pegging at 180.
                float dialMax = Mathf.Max(60f, c.DisplayMaxSpeedKmh);
                float spTarget = 135f - Mathf.Clamp(c.DisplaySpeedKmh, 0f, dialMax) / dialMax * 270f;
                float taTarget = 135f - Mathf.Clamp01(c.Rpm01) * 270f;
                float k = 1f - Mathf.Exp(-10f * Time.deltaTime);
                _ae86SpeedAngle += (spTarget - _ae86SpeedAngle) * k;
                _ae86TachAngle += (taTarget - _ae86TachAngle) * k;
                _ae86SpeedNeedle.localRotation = Quaternion.Euler(0f, 0f, _ae86SpeedAngle);
                _ae86TachNeedle.localRotation = Quaternion.Euler(0f, 0f, _ae86TachAngle);
            }
            if (_hudAssists != null)
            {
                int ak = (c.AbsOn ? 1 : 0) | (c.TcsOn ? 2 : 0) | (c.StabilityOn ? 4 : 0) | (c.ManualGears ? 8 : 0);
                if (ak != _hudAssistsShown)
                {
                    _hudAssistsShown = ak;
                    _hudAssists.text = $"ABS {(c.AbsOn ? "ON" : "OFF")}·TCS {(c.TcsOn ? "ON" : "OFF")}·ESC {(c.StabilityOn ? "ON" : "OFF")}·{(c.ManualGears ? "MANUAL" : "AUTO")}";
                }
            }
            // Nitro slanted segments: full = charge available, draining segment
            // (index == charges left) empties while burning, empty = spent.
            int maxCh = Mathf.Max(1, c.NitroMaxCharges);
            int leftCh = c.NitroChargesLeft;
            for (int i = 0; i < _nitroSegs.Length; i++)
            {
                if (_nitroSegs[i] == null) continue;
                _nitroSegs[i].SetActive(i < maxCh);
                if (i >= maxCh) continue;
                float frac = i < leftCh ? 1f : (i == leftCh && c.NitroActive) ? c.NitroCharge01 : 0f;
                if (_nitroFills[i] != null) _nitroFills[i].fillAmount = frac;
            }
            if (m.PlayerRoot != null && _minimapRotator != null && _minimapMapRect != null)
            {
                // Heading from the car's forward projected to XZ; smoothed with
                // a frame-rate independent LerpAngle.
                Vector3 fwd = m.PlayerRoot.forward;
                if (fwd.x * fwd.x + fwd.z * fwd.z > 1e-6f)
                {
                    float targetDeg = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
                    if (!_mapHeadingInit)
                    {
                        _mapHeadingDeg = targetDeg;
                        _mapHeadingInit = true;
                    }
                    else
                    {
                        _mapHeadingDeg = Mathf.LerpAngle(_mapHeadingDeg, targetDeg, 1f - Mathf.Exp(-8f * Time.deltaTime));
                    }
                }
                float headingRad = _mapHeadingDeg * Mathf.Deg2Rad;
                Vector3 ppos = m.PlayerRoot.position;
                var playerXZ = new Vector2(ppos.x, ppos.z);
                _minimapRotator.localRotation = Quaternion.Euler(0f, 0f, _mapHeadingDeg);
                if (_minimapSlant != null)
                    _minimapSlant.localScale = new Vector3(1f, Mathf.Clamp(MinimapSlantSquash, 0.5f, 1.25f), 1f);

                // Pin the player's texel below the viewport centre by the
                // forward bias: the map image slides opposite the player
                // while the rotator spins around it, and the bias vector is
                // counter-rotated into the rotator's local frame so the car
                // stays below centre (more road ahead visible) at any heading.
                // Full map: repaint the local road-network window as the player moves
                // (throttled; texture buffer reused -> no per-frame allocations).
                if (_fullMapLocalMinimap && Manager != null && _fmMiniTex != null && _fmMiniPx != null)
                {
                    float nowT = Time.unscaledTime;
                    float ddx = playerXZ.x - _fmMiniCenter.x, ddz = playerXZ.y - _fmMiniCenter.y;
                    if (nowT >= _fmMiniNextUpdate || ddx * ddx + ddz * ddz > 45f * 45f)
                    {
                        _fmMiniNextUpdate = nowT + 0.8f;
                        _fmMiniCenter = playerXZ;
                        Manager.PaintFullMapMinimap(_fmMiniPx, _mapTexSize, playerXZ.x, playerXZ.y, FullMapMiniSpanM);
                        _fmMiniTex.SetPixels32(_fmMiniPx);
                        _fmMiniTex.Apply(false);
                        _mapMidX = playerXZ.x; _mapMidZ = playerXZ.y;
                        _mapMinX = _mapMidX - FullMapMiniSpanM * 0.5f; _mapMaxX = _mapMidX + FullMapMiniSpanM * 0.5f;
                        _mapMinZ = _mapMidZ - FullMapMiniSpanM * 0.5f; _mapMaxZ = _mapMidZ + FullMapMiniSpanM * 0.5f;
                    }
                }

                float bias = MinimapForwardBiasPx;
                float texC = (_mapTexSize - 1) * 0.5f;
                float ptx = (playerXZ.x - _mapMidX) * _mapScale + texC;
                float ptz = (playerXZ.y - _mapMidZ) * _mapScale + texC;
                _minimapMapRect.anchoredPosition = new Vector2(
                    -(ptx - texC) * _mapDisplayScale - Mathf.Sin(headingRad) * bias,
                    -(ptz - texC) * _mapDisplayScale - Mathf.Cos(headingRad) * bias);

                if (_minimapNorth != null)
                {
                    float nr = MapViewportPx * 0.5f - 16f;
                    _minimapNorth.anchoredPosition = new Vector2(Mathf.Sin(-headingRad), Mathf.Cos(-headingRad)) * nr;
                }

                float k = MinimapPxPerMetre;
                if (_mapDots.Count > 0)
                {
                    PlaceDot(0, playerXZ, playerXZ, headingRad, k);
                    for (int i = 0; i < m.Bots.Count && i + 1 < _mapDots.Count; i++)
                    {
                        if (m.Bots[i] != null && m.Bots[i].Built != null && m.Bots[i].Built.Root != null)
                        {
                            Vector3 bp = m.Bots[i].Built.Root.transform.position;
                            PlaceDot(i + 1, new Vector2(bp.x, bp.z), playerXZ, headingRad, k);
                        }
                        else if (_mapDots[i + 1] != null) _mapDots[i + 1].gameObject.SetActive(false);
                    }
                    for (int i = m.Bots.Count + 1; i < _mapDots.Count; i++)
                        if (_mapDots[i] != null) _mapDots[i].gameObject.SetActive(false);
                }
            }
        }
    }

    /// <summary>Pointer bridge for the full-map landscape viewport:
    /// drag to pan, mouse wheel to zoom around the cursor.</summary>
    public class FullMapPanZoom : MonoBehaviour, IBeginDragHandler, IDragHandler, IScrollHandler
    {
        public KareraUI ui;
        public RectTransform viewport;
        Vector2 _last;

        Vector2 LocalPoint(PointerEventData e)
        {
            RectTransformUtility.ScreenPointToLocalPointInRectangle(viewport, e.position, e.pressEventCamera, out var lp);
            return lp;
        }

        public void OnBeginDrag(PointerEventData e)
        {
            if (viewport != null) _last = LocalPoint(e);
        }

        public void OnDrag(PointerEventData e)
        {
            if (viewport == null || ui == null) return;
            var cur = LocalPoint(e);
            ui.FullMapPan(cur - _last);
            _last = cur;
        }

        public void OnScroll(PointerEventData e)
        {
            if (viewport == null || ui == null) return;
            var lp = LocalPoint(e) - viewport.rect.center;
            ui.FullMapZoomAt(e.scrollDelta.y, lp);
        }
    }
}
