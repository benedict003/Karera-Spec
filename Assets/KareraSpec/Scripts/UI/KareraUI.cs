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

        static readonly Color PanelDark = new Color(0.06f, 0.07f, 0.10f, 0.90f);
        static readonly Color PanelMid = new Color(0.13f, 0.15f, 0.19f, 1f);
        static readonly Color Accent = new Color(0.95f, 0.45f, 0.14f);
        static readonly Color Txt = Color.white;
        static readonly Color TxtDim = new Color(0.72f, 0.75f, 0.8f);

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

        GameObject _menuPanel, _garagePanel, _hudPanel, _pausePanel, _resultsPanel, _helpPanel;
        Text _menuProfile, _menuCar, _garageTitle, _garageStats, _garageMsg, _notifyText, _countdownText;
        Text _hudInfo, _hudTime, _hudSpeed, _hudGear, _hudAssists, _hudNitroText;
        Text _resultsText, _resetButtonLabel;
        Button _garagePrimaryButton, _resetButton;
        readonly Button[] _upgradeButtons = new Button[3];
        readonly Text[] _upgradeLabels = new Text[3];
        readonly Button[] _trackButtons = new Button[6];
        readonly Text[] _trackLabels = new Text[6];
        Button _modeRaceButton, _modeFreeButton;
        RectTransform _rpmFill, _minimapRect;
        RectTransform _ae86Cluster, _ae86SpeedNeedle, _ae86TachNeedle;
        Text _ae86GearText, _ae86DigSpeed;
        readonly Image[] _nitroFills = new Image[5];
        readonly GameObject[] _nitroSegs = new GameObject[5];
        static Sprite _segEmptySprite, _segFullSprite;
        float _ae86SpeedAngle = 135f, _ae86TachAngle = 135f;
        static Sprite _needleSprite;
        RawImage _minimapRaw;
        readonly List<RectTransform> _mapDots = new List<RectTransform>();
        float _notifyUntil;
        float _resetConfirmUntil;
        float _mapMinX, _mapMaxX, _mapMinZ, _mapMaxZ;
        float _mapMidX, _mapMidZ, _mapScale;
        bool _built;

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
        }

        static void EnsureEventSystem()
        {
            if (FindFirstObjectByType<EventSystem>() != null) return;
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

        // ---------- panels ----------

        GameObject BuildMenu(Transform canvas)
        {
            var root = Fill(canvas, "MenuPanel", Vector2.zero, Vector2.zero, new Color(0.04f, 0.05f, 0.07f, 0.38f)).gameObject;
            var side = Fill(root.transform, "Side", new Vector2(-600, 0), Vector2.zero, PanelDark);
            // anchor the side panel to the right edge explicitly:
            side.anchorMin = new Vector2(1, 0); side.anchorMax = Vector2.one;
            side.offsetMin = new Vector2(-600, 0); side.offsetMax = Vector2.zero;

            TxtAt(side, "KARERA SPEC", 54, TextAnchor.MiddleLeft, Txt, TL, new Vector2(36, -34), new Vector2(540, 82), true);
            TxtAt(side, "Clay-circuit arcade racing — now in Unity", 18, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(38, -122), new Vector2(540, 34));
            _menuProfile = TxtAt(side, "", 20, TextAnchor.MiddleLeft, Txt, TL, new Vector2(38, -168), new Vector2(540, 48));
            _menuCar = TxtAt(side, "", 20, TextAnchor.MiddleLeft, Accent, TL, new Vector2(38, -222), new Vector2(540, 40));

            TxtAt(side, "TRACK", 16, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(38, -282), new Vector2(300, 24), true);
            if (Manager != null) GameData.Load();
            int trackCount = GameData.Tracks.Length;
            for (int i = 0; i < _trackButtons.Length; i++)
            {
                int idx = i;
                Action trackAction = null;
                if (idx < trackCount) trackAction = () => Manager?.SelectTrack(idx);
                _trackButtons[i] = BtnAt(side, "", trackAction, TL, new Vector2(38, -(312 + i * 48)), new Vector2(524, 42), PanelMid, 17);
                _trackLabels[i] = _trackButtons[i].GetComponentInChildren<Text>();
                if (idx >= trackCount) _trackButtons[i].gameObject.SetActive(false);
            }

            TxtAt(side, "MODE", 16, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(38, -522), new Vector2(300, 24), true);
            _modeRaceButton = BtnAt(side, "RACE (3 LAPS)", () => Manager?.SelectMode(true), TL, new Vector2(38, -552), new Vector2(256, 44), PanelMid, 18);
            _modeFreeButton = BtnAt(side, "FREE DRIVE", () => Manager?.SelectMode(false), TL, new Vector2(306, -552), new Vector2(256, 44), PanelMid, 18);

            BtnAt(side, "START RACE", () => Manager?.StartRaceFromUI(), TL, new Vector2(38, -616), new Vector2(524, 64), Accent, 28);
            BtnAt(side, "GARAGE & SHOP", () => Manager?.GoGarage(), TL, new Vector2(38, -696), new Vector2(524, 52), PanelMid, 22);
            BtnAt(side, "HOW TO PLAY", ToggleHelp, TL, new Vector2(38, -764), new Vector2(256, 48), PanelMid, 19);
            _resetButton = BtnAt(side, "RESET SAVE", ResetSaveClicked, TL, new Vector2(306, -764), new Vector2(256, 48), PanelMid, 19);
            _resetButtonLabel = _resetButton.GetComponentInChildren<Text>();
            BtnAt(side, "DEV: +500,000 cr & ALL CARS", () => Manager?.DebugGrant(), TL, new Vector2(38, -828), new Vector2(524, 38), PanelMid, 16);
            TxtAt(side, "W/Space/A/D drive · Esc pause · M mute", 16, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(38, -878), new Vector2(524, 28));

            _helpPanel = At(root.transform, "HelpPanel", C, C, Vector2.zero, new Vector2(700, 470), PanelDark).gameObject;
            TxtAt(_helpPanel.transform,
                "CONTROLS\n\nW — throttle\nS — front brake (hold at a standstill = reverse)\nSpace — handbrake (rear tyres slide)\nA / D — steer\nShift — nitro\nH — handbrake (also)\nE / Q — manual gears (T toggles auto/manual)\nB — ABS    C — traction control    V — stability\nR — restart race    F — reset to track centre\nEsc / P — pause    M — mute\n\nRace: 3 laps, 5 rivals.\nGarage: buy cars and upgrades with race credits.",
                19, TextAnchor.UpperLeft, Txt, TL, new Vector2(28, -18), new Vector2(644, 350));
            BtnAt(_helpPanel.transform, "CLOSE", ToggleHelp, BL, new Vector2(230, 18), new Vector2(240, 44), Accent, 20);
            _helpPanel.SetActive(false);
            return root;
        }

        void ToggleHelp() { if (_helpPanel != null) _helpPanel.SetActive(!_helpPanel.activeSelf); }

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
                _upgradeButtons[i] = BtnAt(side, names[i], () => Manager?.BuyUpgrade(kind), TL, new Vector2(30, -(460 + i * 52)), new Vector2(640, 44), PanelMid, 18);
                _upgradeLabels[i] = _upgradeButtons[i].GetComponentInChildren<Text>();
            }

            TxtAt(side, "PAINT", 16, TextAnchor.MiddleLeft, TxtDim, TL, new Vector2(30, -626), new Vector2(200, 24), true);
            for (int i = 0; i < Paints.Length; i++)
            {
                string hex = Paints[i].hex;
                int col = i % 5, row = i / 5;
                float x0 = 30f + col * 132f, y0 = 658f + row * 56f;
                var colr = hex == "" ? PanelMid : GameData.Hex(hex, Color.white);
                BtnAt(side, Paints[i].label, () => Manager?.SetGaragePaint(hex), TL, new Vector2(x0, -y0), new Vector2(124, 48), colr, 16);
            }
            BtnAt(side, "◀ BACK TO MENU", () => Manager?.GoMenu(), TL, new Vector2(30, -788), new Vector2(320, 48), PanelMid, 20);
            return root;
        }

        GameObject BuildHud(Transform canvas)
        {
            var root = Fill(canvas, "HudPanel", Vector2.zero, Vector2.zero).gameObject;

            var tl = At(root.transform, "TopLeft", TL, TL, new Vector2(24, -24), new Vector2(430, 126), new Color(0.05f, 0.06f, 0.09f, 0.62f));
            _hudInfo = TxtAt(tl, "", 26, TextAnchor.MiddleLeft, Txt, TL, new Vector2(16, -10), new Vector2(398, 40), true);
            _hudTime = TxtAt(tl, "", 19, TextAnchor.UpperLeft, TxtDim, TL, new Vector2(16, -56), new Vector2(398, 62));

            var tr = At(root.transform, "TopRight", TR, TR, new Vector2(-24, -24), new Vector2(240, 248), new Color(0.05f, 0.06f, 0.09f, 0.62f));
            _minimapRect = tr;
            var mm = At(tr, "Minimap", C, C, Vector2.zero, new Vector2(200, 200));
            _minimapRaw = mm.gameObject.AddComponent<RawImage>();
            _minimapRaw.raycastTarget = false;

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
            _pausePanel.SetActive(show);
        }

        public void ShowResultsPanel(string text)
        {
            EnsureBuilt();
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
            if (_menuProfile != null)
                _menuProfile.text = $"{m.Profile.Name}   ·   {Economy.FormatCredits(m.Profile.Money)} cr   ·   {m.Profile.Races} races · {m.Profile.Wins} wins";
            var cur = m.Profile.CurrentDef();
            if (_menuCar != null)
                _menuCar.text = $"Current car: {cur.name} ({cur.rarity}) · {Mathf.RoundToInt(cur.topSpeed * 3.6f)} km/h";
            GameData.Load();
            for (int i = 0; i < _trackButtons.Length; i++)
            {
                if (_trackLabels[i] == null) continue;
                if (i < GameData.Tracks.Length)
                {
                    var t = GameData.Tracks[i];
                    _trackLabels[i].text = $"{t.name}  ·  {Mathf.RoundToInt(m.TrackLengthOf(t.id))} m  ·  diff {t.difficulty}";
                    SetButtonColor(_trackButtons[i], i == m.SelectedTrackIndex ? Accent : PanelMid);
                }
            }
            SetButtonColor(_modeRaceButton, m.IsRaceMode ? Accent : PanelMid);
            SetButtonColor(_modeFreeButton, !m.IsRaceMode ? Accent : PanelMid);
        }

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
                    $"Redline {def.redlineRpm} rpm · Nitro x{def.nitroCharges}";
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
        }

        static string DriveLabel(string d) => d == "f" ? "FWD" : d == "a" ? "AWD" : "RWD";

        public static string FormatTime(float sec)
        {
            if (sec <= 0f) return "-:--.-";
            int m = Mathf.FloorToInt(sec / 60f);
            float s = sec - m * 60f;
            return $"{m}:{s:00.0}";
        }

        public void BuildMinimap(TrackProfile profile)
        {
            if (_minimapRaw == null || profile == null) return;
            const int S = 256;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false) { name = "Minimap", filterMode = FilterMode.Bilinear };
            var px = new Color32[S * S];
            var bg = new Color(0.05f, 0.07f, 0.09f, 0.9f);
            for (int i = 0; i < px.Length; i++) px[i] = bg;
            tex.SetPixels32(px);
            _mapMinX = profile.MinX - 12f; _mapMaxX = profile.MaxX + 12f;
            _mapMinZ = profile.MinZ - 12f; _mapMaxZ = profile.MaxZ + 12f;
            // Uniform scale + centring (NOT per-axis stretch): elongated
            // loops stay elongated instead of squashing into a round blob.
            _mapMidX = (profile.MinX + profile.MaxX) * 0.5f;
            _mapMidZ = (profile.MinZ + profile.MaxZ) * 0.5f;
            float maxRange = Mathf.Max(_mapMaxX - _mapMinX, _mapMaxZ - _mapMinZ);
            _mapScale = (S - 1) / Mathf.Max(maxRange, 0.01f);
            var road = new Color(0.92f, 0.92f, 0.9f, 1f);
            for (int i = 0; i < profile.Count; i += 2)
            {
                var p = profile.Points[i];
                int tx = Mathf.RoundToInt((p.x - _mapMidX) * _mapScale + (S - 1) * 0.5f);
                int ty = Mathf.RoundToInt((p.z - _mapMidZ) * _mapScale + (S - 1) * 0.5f);
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int x = tx + dx, y = ty + dy;
                        if (x >= 0 && x < S && y >= 0 && y < S) tex.SetPixel(x, y, road);
                    }
            }
            tex.Apply(false);
            _minimapRaw.texture = tex;
            // pooled dots parented to the minimap image itself (200x200 centre)
            var mmRect = _minimapRaw.rectTransform;
            _mapDots.Clear();
            for (int i = 0; i < 6; i++)
            {
                var dot = At(mmRect, $"Dot{i}", C, C, Vector2.zero, new Vector2(12, 12), i == 0 ? Color.white : new Color(1f, 0.35f, 0.25f));
                _mapDots.Add(dot);
            }
        }

        void PlaceDot(int i, Vector3 world)
        {
            if (i >= _mapDots.Count) return;
            float pxOff = (world.x - _mapMidX) * _mapScale * (200f / 256f);
            float pyOff = (world.z - _mapMidZ) * _mapScale * (200f / 256f);
            _mapDots[i].anchoredPosition = new Vector2(pxOff, pyOff);
            _mapDots[i].gameObject.SetActive(true);
        }

        public void RefreshHud(GameManager m)
        {
            if (m == null || m.PlayerCtrl == null) return;
            var c = m.PlayerCtrl;
            if (_hudInfo != null)
                _hudInfo.text = m.IsRaceMode ? $"P{m.PlayerPlace}/{m.TotalRacers}" : "FREE DRIVE";
            if (_hudTime != null)
                _hudTime.text = m.IsRaceMode
                    ? $"Lap {m.CurrentLap}/{m.TotalLaps}   ·   {FormatTime(m.RaceTimeSec)}\nLast {FormatTime(m.LastLapSec)}   Best {FormatTime(m.BestLapSecSession)}"
                    : $"Time {FormatTime(m.RaceTimeSec)}";
            if (_hudSpeed != null) _hudSpeed.text = $"{Mathf.RoundToInt(c.SpeedKmh)}";
            if (_hudGear != null) _hudGear.text = c.IsReversing ? "R" : c.GearIndex.ToString();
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
            if (_ae86GearText != null) _ae86GearText.text = c.IsReversing ? "R" : c.GearIndex.ToString();
            if (_ae86DigSpeed != null) _ae86DigSpeed.text = $"{Mathf.RoundToInt(c.SpeedKmh)}";
            if (isTrueno && _ae86SpeedNeedle != null)
            {
                // 270 deg sweep: 0 at down-left (rotation +135) clockwise to max.
                float spTarget = 135f - Mathf.Clamp(c.SpeedKmh, 0f, 180f) / 180f * 270f;
                float taTarget = 135f - Mathf.Clamp01(c.Rpm01) * 270f;
                float k = 1f - Mathf.Exp(-10f * Time.deltaTime);
                _ae86SpeedAngle += (spTarget - _ae86SpeedAngle) * k;
                _ae86TachAngle += (taTarget - _ae86TachAngle) * k;
                _ae86SpeedNeedle.localRotation = Quaternion.Euler(0f, 0f, _ae86SpeedAngle);
                _ae86TachNeedle.localRotation = Quaternion.Euler(0f, 0f, _ae86TachAngle);
            }
            if (_hudAssists != null)
                _hudAssists.text = $"ABS {(c.AbsOn ? "ON" : "OFF")}·TCS {(c.TcsOn ? "ON" : "OFF")}·ESC {(c.StabilityOn ? "ON" : "OFF")}·{(c.ManualGears ? "MANUAL" : "AUTO")}";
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
            if (_mapDots.Count > 0 && m.PlayerRoot != null)
            {
                PlaceDot(0, m.PlayerRoot.position);
                for (int i = 0; i < m.Bots.Count && i + 1 < _mapDots.Count; i++)
                {
                    if (m.Bots[i] != null && m.Bots[i].Built != null && m.Bots[i].Built.Root != null)
                        PlaceDot(i + 1, m.Bots[i].Built.Root.transform.position);
                    else if (i + 1 < _mapDots.Count) _mapDots[i + 1].gameObject.SetActive(false);
                }
                for (int i = m.Bots.Count + 1; i < _mapDots.Count; i++) _mapDots[i].gameObject.SetActive(false);
            }
        }
    }
}
