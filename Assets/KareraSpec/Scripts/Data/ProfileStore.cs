using System;
using System.Collections.Generic;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>Per-car tuning + paint, mirroring CarTuning in shared/src/progress.ts.</summary>
    [Serializable]
    public class Tuning
    {
        public int engine, tires, weight;
        // Multiplier on the car's stock final drive: an editable "final drive"
        // tune (0 = stock). Higher = shorter gearing: more wheel torque,
        // slightly lower top speed. Editable per car in the garage.
        public float finalDrive;
        // Per-gear ratio multipliers (1 = stock, 0/null = stock), 1st..top.
        // Like Forza's gear tuning: each gear moves up/down on its own.
        public float[] gears;
        public string paint = "";
        public float GearMult(int i) => gears != null && i >= 0 && i < gears.Length && gears[i] > 0f ? gears[i] : 1f;
        public void SetGearMult(int i, float v)
        {
            if (gears == null || gears.Length < 6) { var g = new float[6]; if (gears != null) Array.Copy(gears, g, Mathf.Min(gears.Length, 6)); gears = g; }
            if (i >= 0 && i < gears.Length) gears[i] = v;
        }
        public float TopSpeedMult => 1f + 0.02f * engine;
        public float AccelMult => 1f + 0.035f * engine + 0.015f * weight;
        public float GripMult => 1f + 0.03f * tires;
        public float MassMult => 1f - 0.04f * weight;
        public float FinalDriveMult => finalDrive <= 0f ? 1f : finalDrive;
        public int Level(string kind) => kind == "engine" ? engine : kind == "tires" ? tires : weight;
        public void SetLevel(string kind, int v)
        {
            if (kind == "engine") engine = v; else if (kind == "tires") tires = v; else weight = v;
        }
    }

    public class ProfileData
    {
        public string Name = "Driver";
        public int Money;
        public string CarId = "coupe";
        public List<string> Owned = new List<string> { "coupe" };
        public Dictionary<string, Tuning> Tunings = new Dictionary<string, Tuning>();
        public int Races, Wins;
        public float BestLapSec;

        public Tuning TuningFor(string carId)
        {
            if (!Tunings.TryGetValue(carId, out var t)) { t = new Tuning(); Tunings[carId] = t; }
            return t;
        }
        public bool Owns(string carId) => Owned.Contains(carId);
        public CarDef CurrentDef() => GameData.ById(CarId);
    }

    /// <summary>
    /// Local profile persistence via PlayerPrefs (the web build uses the Node
    /// server + accounts; Unity keeps the same economy rules offline).
    /// </summary>
    public static class ProfileStore
    {
        const string P = "ks_";

        public static ProfileData Load()
        {
            GameData.Load();
            var p = new ProfileData();
            if (!PlayerPrefs.HasKey(P + "name"))
            {
                p.Name = "Driver";
                p.Money = GameData.StartingMoney;
                p.CarId = "coupe";
                p.Owned = new List<string> { "coupe" };
                Save(p);
                return p;
            }
            p.Name = PlayerPrefs.GetString(P + "name", "Driver");
            p.Money = PlayerPrefs.GetInt(P + "money", GameData.StartingMoney);
            p.CarId = PlayerPrefs.GetString(P + "car", "coupe");
            p.Races = PlayerPrefs.GetInt(P + "races", 0);
            p.Wins = PlayerPrefs.GetInt(P + "wins", 0);
            p.BestLapSec = PlayerPrefs.GetFloat(P + "bestlap", 0f);
            var ownedCsv = PlayerPrefs.GetString(P + "owned", "coupe");
            p.Owned = new List<string>(ownedCsv.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
            if (!p.Owned.Contains("coupe")) p.Owned.Insert(0, "coupe");
            // catalogue order
            var ordered = new List<string>();
            foreach (var c in GameData.Cars) if (p.Owned.Contains(c.id)) ordered.Add(c.id);
            p.Owned = ordered;
            if (!p.Owned.Contains(p.CarId)) p.CarId = p.Owned.Count > 0 ? p.Owned[0] : "coupe";
            foreach (var id in p.Owned)
            {
                p.Tunings[id] = new Tuning
                {
                    engine = PlayerPrefs.GetInt($"{P}tune_{id}_engine", 0),
                    tires = PlayerPrefs.GetInt($"{P}tune_{id}_tires", 0),
                    weight = PlayerPrefs.GetInt($"{P}tune_{id}_weight", 0),
                    finalDrive = PlayerPrefs.GetFloat($"{P}tune_{id}_fd", 0f),
                    gears = new[]
                    {
                        PlayerPrefs.GetFloat($"{P}tune_{id}_g0", 1f), PlayerPrefs.GetFloat($"{P}tune_{id}_g1", 1f),
                        PlayerPrefs.GetFloat($"{P}tune_{id}_g2", 1f), PlayerPrefs.GetFloat($"{P}tune_{id}_g3", 1f),
                        PlayerPrefs.GetFloat($"{P}tune_{id}_g4", 1f), PlayerPrefs.GetFloat($"{P}tune_{id}_g5", 1f),
                    },
                    paint = PlayerPrefs.GetString($"{P}tune_{id}_paint", ""),
                };
            }
            return p;
        }

        public static void Save(ProfileData p)
        {
            PlayerPrefs.SetString(P + "name", p.Name);
            PlayerPrefs.SetInt(P + "money", p.Money);
            PlayerPrefs.SetString(P + "car", p.CarId);
            PlayerPrefs.SetInt(P + "races", p.Races);
            PlayerPrefs.SetInt(P + "wins", p.Wins);
            PlayerPrefs.SetFloat(P + "bestlap", p.BestLapSec);
            PlayerPrefs.SetString(P + "owned", string.Join(",", p.Owned));
            foreach (var kv in p.Tunings)
            {
                PlayerPrefs.SetInt($"{P}tune_{kv.Key}_engine", kv.Value.engine);
                PlayerPrefs.SetInt($"{P}tune_{kv.Key}_tires", kv.Value.tires);
                PlayerPrefs.SetInt($"{P}tune_{kv.Key}_weight", kv.Value.weight);
                PlayerPrefs.SetFloat($"{P}tune_{kv.Key}_fd", kv.Value.finalDrive);
                for (int i = 0; i < 6; i++) PlayerPrefs.SetFloat($"{P}tune_{kv.Key}_g{i}", kv.Value.GearMult(i));
                PlayerPrefs.SetString($"{P}tune_{kv.Key}_paint", kv.Value.paint ?? "");
            }
            PlayerPrefs.Save();
        }

        public static void ResetAll()
        {
            PlayerPrefs.DeleteKey(P + "name");
            PlayerPrefs.DeleteKey(P + "money");
            PlayerPrefs.DeleteKey(P + "car");
            PlayerPrefs.DeleteKey(P + "races");
            PlayerPrefs.DeleteKey(P + "wins");
            PlayerPrefs.DeleteKey(P + "bestlap");
            PlayerPrefs.DeleteKey(P + "owned");
            GameData.Load();
            foreach (var c in GameData.Cars)
            {
                PlayerPrefs.DeleteKey($"{P}tune_{c.id}_engine");
                PlayerPrefs.DeleteKey($"{P}tune_{c.id}_tires");
                PlayerPrefs.DeleteKey($"{P}tune_{c.id}_weight");
                PlayerPrefs.DeleteKey($"{P}tune_{c.id}_fd");
                for (int i = 0; i < 6; i++) PlayerPrefs.DeleteKey($"{P}tune_{c.id}_g{i}");
                PlayerPrefs.DeleteKey($"{P}tune_{c.id}_paint");
            }
            PlayerPrefs.Save();
        }

        /// <summary>Dev/testing grant so every car/model can be tried without the grind.</summary>
        public static void GrantDebug(ProfileData p)
        {
            p.Money += 500000;
            p.Owned = new List<string>();
            foreach (var c in GameData.Cars) p.Owned.Add(c.id);
            Save(p);
        }
    }
}
