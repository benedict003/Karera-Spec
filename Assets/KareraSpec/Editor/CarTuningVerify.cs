using System;
using System.Globalization;
using UnityEngine;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Verification harness for the car catalogue's handling feel: the
    /// Trueno's rear must stay planted in a corner (drift stat low enough
    /// that the rear-grip shaping sheds little lateral grip) while the
    /// handbrake still breaks traction. The formulas mirrored here are the
    /// ones VehicleController uses for rear lateral grip shaping.
    /// Output: CARTUNEVERIFY lines.
    /// </summary>
    public static class CarTuningVerify
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static int _pass, _fail;

        public static void RunAll()
        {
            _pass = 0; _fail = 0;
            Debug.Log("CARTUNEVERIFY START handling verification");
            RunGuarded("A.trueno_planted", TestTruenoPlanted);
            RunGuarded("B.rear_hold_loss", TestRearHoldLoss);
            RunGuarded("C.catalogue_sane", TestCatalogueSane);
            RunGuarded("D.gearbox_data", TestGearboxData);
            Debug.Log($"CARTUNEVERIFY SUMMARY pass={_pass} fail={_fail}");
        }

        static void RunGuarded(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { Check(name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        static CarDef Trueno()
        {
            GameData.Load();
            return GameData.ById("trueno");
        }

        static void TestTruenoPlanted()
        {
            var d = Trueno();
            bool ok = d.drift <= 0.45f && d.grip >= 1.05f && d.downforce >= 0.28f
                      && d.drive != null && d.drive.Trim().ToLowerInvariant().StartsWith("r");
            Check("A.trueno_planted", ok,
                $"drift={N(d.drift)} grip={N(d.grip)} downforce={N(d.downforce)} drive={d.drive}");
        }

        // Mirrors VehicleController's easier-driving rear lateral-grip shaping.
        static float DriftScale(float driftStat) => Mathf.Lerp(0.72f, 1.05f, Mathf.Clamp01(driftStat));
        static float HoldLoss(float driftStat, float speed01, float counter, float recovery)
        {
            float hold = Mathf.Lerp(0.14f, 0.24f, Mathf.Clamp01(speed01));
            float cnt = Mathf.Lerp(0.08f, 0.02f, Mathf.Clamp01(recovery));
            return Mathf.Lerp(hold, cnt, Mathf.Clamp01(counter)) * DriftScale(driftStat);
        }
        const float HandbrakeLoss = 0.42f;

        static void TestRearHoldLoss()
        {
            var trueno = Trueno();
            var silvia = GameData.ById("silvia");
            if (silvia == null) { Check("B.rear_hold_loss", false, "silvia missing from catalogue"); return; }

            // Mid-corner at pace, no countersteer, beta = 1 (worst case angle).
            float truenoLoss = HoldLoss(trueno.drift, 1f, 0f, 0f);
            float silviaLoss = HoldLoss(silvia.drift, 1f, 0f, 0f);
            float truenoGrip = 1f - truenoLoss;
            float hbGrip = 1f - HandbrakeLoss;

            bool ok = truenoGrip >= 0.72f          // planted: keeps >72% rear lateral grip
                      && truenoLoss < silviaLoss - 0.015f // and less loss than a sideways-happy car
                      && hbGrip <= 0.62f           // handbrake still breaks traction
                      && HoldLoss(trueno.drift, 1f, 1f, 1f) < truenoLoss * 0.5f; // countersteer restores grip

            Check("B.rear_hold_loss", ok,
                $"truenoGrip={N(truenoGrip)} truenoLoss={N(truenoLoss)} silviaLoss={N(silviaLoss)} hbGrip={N(hbGrip)} counterLoss={N(HoldLoss(trueno.drift, 1f, 1f, 1f))}");
        }

        static void TestCatalogueSane()
        {
            GameData.Load();
            int bad = 0;
            string first = "";
            foreach (var c in GameData.Cars)
            {
                bool ok = c.grip > 0.5f && c.grip < 2f
                          && c.drift >= 0f && c.drift <= 1f
                          && c.downforce >= 0f && c.downforce < 2f
                          && c.mass > 300f;
                if (!ok) { bad++; if (first.Length == 0) first = c.id; }
            }
            Check("C.catalogue_sane", bad == 0, $"cars={GameData.Cars.Length} bad={bad}{(first.Length > 0 ? " first=" + first : "")}");
        }

        // Every catalogue car must have a usable drivetrain spec: positive
        // torque and final drive, strictly decreasing gear ratios (1st..top),
        // and rpm anchors ordered idle < peak torque < peak power < redline.
        static void TestGearboxData()
        {
            GameData.Load();
            int bad = 0;
            string first = "";
            foreach (var c in GameData.Cars)
            {
                bool ok = c.engineTorque > 0f && c.finalDrive > 0f
                          && c.peakTorqueRpm > c.idleRpm && c.peakPowerRpm > c.peakTorqueRpm
                          && c.peakPowerRpm < c.redlineRpm
                          && c.gearRatios != null && c.gearRatios.Length >= 2;
                if (ok)
                    for (int i = 1; i < c.gearRatios.Length; i++)
                        if (!(c.gearRatios[i] > 0f && c.gearRatios[i] < c.gearRatios[i - 1])) { ok = false; break; }
                if (!ok) { bad++; if (first.Length == 0) first = c.id; }
            }
            Check("D.gearbox_data", bad == 0, $"cars={GameData.Cars.Length} bad={bad}{(first.Length > 0 ? " first=" + first : "")}");
        }

        static string N(float v) => v.ToString("0.###", Inv);

        static void Check(string name, bool ok, string detail)
        {
            if (ok) { _pass++; Debug.Log($"CARTUNEVERIFY PASS {name}"); }
            else { _fail++; Debug.Log($"CARTUNEVERIFY FAIL {name}: {detail}"); }
        }
    }
}
