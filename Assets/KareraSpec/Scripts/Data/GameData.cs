using System;
using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>One catalogue car. Field names mirror shared/src/cars.ts + price from economy.ts.</summary>
    [Serializable]
    public class CarDef
    {
        public string id, name, tagline, rarity, brand, drive, bodyColor, accentColor, profile;
        public float topSpeed, accel, brake, grip, nitroBoost, mass, drift;
        public float engineTorque, finalDrive; // optional stock-spec overrides (0 = derive as before)
        public float[] gearRatios;            // optional real gearbox ratios, 1st..top (null = derive)
        public float peakTorqueRpm, peakPowerRpm; // rpm of peak torque / peak power (0 = derive from redline)
        public float aeroDrag, downforce, cornerStiffness, peakSlip, understeerK;
        public int nitroCharges, idleRpm, redlineRpm, price;

        public Color BodyColor() => GameData.Hex(bodyColor, Color.white);
        public Color AccentColor() => GameData.Hex(accentColor, Color.gray);
    }

    [Serializable]
    public class TrackPointDef { public float x, z, elevation, widthScale; }

    [Serializable]
    public class PitDef { public float start, end, side, speedLimit, entryRamp; }

    [Serializable]
    public class PaletteDef
    {
        public float[] sky, fog, ground, road, kerbA, kerbB, accent;
        public Color Sky() => GameData.Pal(sky);
        public Color Fog() => GameData.Pal(fog);
        public Color Ground() => GameData.Pal(ground);
        public Color Road() => GameData.Pal(road);
        public Color KerbA() => GameData.Pal(kerbA);
        public Color KerbB() => GameData.Pal(kerbB);
        public Color Accent() => GameData.Pal(accent);
    }

    [Serializable]
    public class TrackDef
    {
        public string id, name, theme, roadClass; // narrow2 | medium2 | wide2 | fourlane
        public bool sprint; // point-to-point A->B (open profile, no loop wrap)
        public int smoothPasses; // centreline smoothing passes (0 = default 4)
        public int laps, propSeed, musicKey, difficulty;
        public float halfWidth, aiLine;
        public TrackPointDef[] points;
        public PitDef[] pits;
        public PaletteDef palette;
        // Full-map (24-tile streamed world) fields; absent on classic spline tracks.
        public string kind;     // "fullmap" for the streamed TerraPrinter world
        public string mapId;    // Resources/Data/<mapId>.bytes data stem
        public bool freeRoam;   // optional flag (full map supports race + free drive)
        public float lengthM;   // optional precomputed route length for menu labels
        public bool IsFullMap => kind == "fullmap";
    }

    [Serializable] public class CarsFile { public int startingMoney; public CarDef[] cars; }
    [Serializable] public class TracksFile { public TrackDef[] tracks; }

    /// <summary>Money rules ported from shared/src/economy.ts (single source of truth there).</summary>
    public static class Economy
    {
        public const int UpgradeMax = 5;
        public const int RaceBaseReward = 250;
        public const int DnfReward = 100;
        public const int MinPlaceBonus = 200;
        static readonly int[] PlaceBonus = { 750, 500, 375, 300, 250, 250 };

        public static int RacePayout(int place, bool finished)
        {
            if (!finished) return DnfReward;
            int p = Mathf.Clamp(place, 1, 99);
            return RaceBaseReward + (p - 1 < PlaceBonus.Length ? PlaceBonus[p - 1] : MinPlaceBonus);
        }

        public static int UpgradeCost(string kind, int level)
        {
            int baseCost = kind == "engine" ? 6000 : kind == "tires" ? 4500 : 5000;
            return baseCost * (level + 1);
        }

        public static string FormatCredits(int amount)
        {
            return amount.ToString("N0");
        }
    }

    /// <summary>Loads Resources/Data/cars.json + tracks.json (canonical data files in Resources/Data).</summary>
    public static class GameData
    {
        public static CarDef[] Cars = Array.Empty<CarDef>();
        public static TrackDef[] Tracks = Array.Empty<TrackDef>();
        public static int StartingMoney = 9000;
        static bool _loaded;

        public static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            Cars = FallbackCars();
            Tracks = FallbackTracks();
            var carsText = Resources.Load<TextAsset>("Data/cars");
            if (carsText != null)
            {
                try
                {
                    var f = JsonUtility.FromJson<CarsFile>(carsText.text);
                    if (f?.cars != null && f.cars.Length > 0) { Cars = f.cars; StartingMoney = f.startingMoney > 0 ? f.startingMoney : 9000; }
                }
                catch (Exception e) { Debug.LogError($"GameData: cars.json failed to parse: {e.Message}"); }
            }
            else Debug.LogError("GameData: Resources/Data/cars.json missing from the project.");
            var tracksText = Resources.Load<TextAsset>("Data/tracks");
            if (tracksText != null)
            {
                try
                {
                    var f = JsonUtility.FromJson<TracksFile>(tracksText.text);
                    if (f?.tracks != null && f.tracks.Length > 0) Tracks = f.tracks;
                }
                catch (Exception e) { Debug.LogError($"GameData: tracks.json failed to parse: {e.Message}"); }
            }
            else Debug.LogError("GameData: Resources/Data/tracks.json missing from the project.");
            Debug.Log($"GameData loaded: {Cars.Length} cars, {Tracks.Length} tracks");
        }

        public static CarDef ById(string id)
        {
            Load();
            foreach (var c in Cars) if (c.id == id) return c;
            return Cars[0];
        }

        public static TrackDef TrackById(string id)
        {
            Load();
            foreach (var t in Tracks) if (t.id == id) return t;
            return Tracks[0];
        }

        public static Color Hex(string hex, Color fallback)
        {
            if (!string.IsNullOrEmpty(hex) && ColorUtility.TryParseHtmlString(hex, out var c)) return c;
            return fallback;
        }

        public static Color Pal(float[] rgb)
        {
            if (rgb == null || rgb.Length < 3) return Color.gray;
            return new Color(rgb[0], rgb[1], rgb[2]);
        }

        static CarDef[] FallbackCars()
        {
            return new[]
            {
                new CarDef { id = "coupe", name = "White Coupe", tagline = "Fallback.", rarity = "Common", brand = "Clay", drive = "r", bodyColor = "#e8e2d4", accentColor = "#3f4a5a", topSpeed = 61, accel = 8.7f, brake = 26, grip = 1.1f, nitroCharges = 3, nitroBoost = 9, mass = 940, drift = 0.35f, idleRpm = 900, redlineRpm = 6500, profile = "everyday", aeroDrag = 0.00032f, downforce = 0.15f, cornerStiffness = 1, peakSlip = 0.16f, understeerK = 0.0012f, price = 0 },
            };
        }

        static TrackDef[] FallbackTracks()
        {
            // Only Full Map ship now (Resources/Data/tracks.json);
            // no code-generated fallback circuit. If the JSON is missing the
            // Load() error log fires and the track list stays empty.
            return Array.Empty<TrackDef>();
        }
    }

    /// <summary>Shared material helper (URP Lit first, Built-in "Standard" fallback).</summary>
    public static class MatUtil
    {
        /// <summary>Sets the main texture on both Built-in (_MainTex) and URP (_BaseMap) shaders.</summary>
        public static void SetMainTex(Material m, Texture t)
        {
            if (m == null || t == null) return;
            m.mainTexture = t;
            if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", t);
        }

        static Shader _litShader;

        static Shader LitShader()
        {
            if (_litShader == null)
                _litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard") ?? Shader.Find("Sprites/Default");
            return _litShader;
        }

        public static Material Create(Color color, float metallic = 0f, float smoothness = 0.35f)
        {
            var m = new Material(LitShader()) { name = "KareraMat", color = color };
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color); // URP Lit main colour
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smoothness);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            return m;
        }

        /// <summary>Car paint (Phase 5): specular workflow with a strong F0 so
        /// probe/skybox reflections actually register (metallic workflow at
        /// 0.15 made paint look matte), plus high smoothness for sharp
        /// highlights. The _SPECULAR_SETUP keyword must be enabled alongside
        /// _WorkflowMode=0 or the specular path never compiles in.</summary>
        public static Material CreatePaint(Color color)
        {
            var m = Create(color, 0f, 0.82f);
            m.name = "KareraPaint";
            if (m.HasProperty("_WorkflowMode"))
            {
                m.SetFloat("_WorkflowMode", 0f);
                m.EnableKeyword("_SPECULAR_SETUP");
            }
            if (m.HasProperty("_SpecColor")) m.SetColor("_SpecColor", new Color(0.5f, 0.5f, 0.5f));
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.82f);
            return m;
        }

        /// <summary>Lightweight diffuse material (Karera/Lite custom shader) for large-area surfaces.</summary>
        public static Material CreateLite(Color color)
        {
            var shader = Shader.Find("Karera/Lite") ?? Shader.Find("Mobile/Diffuse") ?? Shader.Find("Standard");
            var m = new Material(shader) { name = "KareraLiteMat", color = color };
            m.enableInstancing = true; // Karera/Lite supports instancing (fences/bushes/props batch)
            return m;
        }
    }
}
