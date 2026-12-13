using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KareraSpec.Editor
{
    /// <summary>
    /// Verification for the sky-dome "clouds following camera" fix: the dome
    /// must stay world-aligned (identity world rotation) for arbitrary
    /// camera rotations while remaining camera-positioned.
    /// Output: SKYDOMEVERIFY lines.
    /// </summary>
    public static class SkyDomeVerify
    {
        static int _pass, _fail;

        public static void RunAll()
        {
            _pass = 0; _fail = 0;
            Debug.Log("SKYDOMEVERIFY START sky dome alignment verification");
            RunGuarded("A.align_identity", TestAlign);
            Debug.Log($"SKYDOMEVERIFY SUMMARY pass={_pass} fail={_fail}");
        }

        static void RunGuarded(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { Check(name, false, $"unexpected {e.GetType().Name}: {e.Message}"); }
        }

        static void TestAlign()
        {
            var camGo = new GameObject("VerifyCam");
            var domeGo = new GameObject("VerifyDome");
            try
            {
                domeGo.transform.SetParent(camGo.transform, false);
                domeGo.transform.localPosition = Vector3.zero;
                domeGo.transform.localScale = Vector3.one * 400f;

                var cases = new[]
                {
                    new Vector3(20f, 90f, 15f),
                    new Vector3(-10f, -45f, 0f),
                    new Vector3(0f, 180f, 0f),
                    new Vector3(35f, 270f, -20f),
                };
                bool ok = true;
                string detail = "";
                foreach (var e in cases)
                {
                    camGo.transform.rotation = Quaternion.Euler(e);
                    domeGo.transform.localRotation = Quaternion.identity; // pre-fix inheritance
                    float before = Quaternion.Angle(domeGo.transform.rotation, Quaternion.identity);
                    GameManager.AlignSkyDome(domeGo.transform);
                    float after = Quaternion.Angle(domeGo.transform.rotation, Quaternion.identity);
                    bool followOk = Vector3.Distance(domeGo.transform.position, camGo.transform.position) < 1e-4f;
                    if (after > 0.1f || !followOk) ok = false;
                    detail += $"euler{e}: before={before:0.#} after={after:0.###} follow={followOk}; ";
                }
                Check("A.align_identity", ok, detail);
            }
            finally
            {
                Object.DestroyImmediate(camGo);
                Object.DestroyImmediate(domeGo);
            }
        }

        static void Check(string name, bool ok, string detail)
        {
            if (ok) { _pass++; Debug.Log($"SKYDOMEVERIFY PASS {name}"); }
            else { _fail++; Debug.Log($"SKYDOMEVERIFY FAIL {name}: {detail}"); }
        }
    }
}
