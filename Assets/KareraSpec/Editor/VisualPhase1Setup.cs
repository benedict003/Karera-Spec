using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using ShadowResolution = UnityEngine.Rendering.Universal.ShadowResolution;

namespace KareraSpec.Editor
{
    /// <summary>Phase 1 (visual upgrade): creates the 3 URP pipeline assets + renderer
    /// data, assigns them to quality tiers, sets Linear colour space, and repoints
    /// the baked Smoke material to the URP particles shader.
    /// Run via: -executeMethod KareraSpec.Editor.VisualPhase1Setup.Run</summary>
    public static class VisualPhase1Setup
    {
        const string Dir = "Assets/KareraSpec/Settings";

        static void SetField(object obj, string name, object value)
        {
            var t = obj.GetType();
            var f = t.GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (f != null) { f.SetValue(obj, value); return; }
            var p = t.GetProperty(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (p != null && p.CanWrite) { p.SetValue(obj, value); return; }
            Debug.LogWarning($"VisualPhase1Setup: field/property '{name}' not found on {t.Name}");
        }

        static UniversalRenderPipelineAsset MakeAsset(string name, float renderScale, bool hdr, ShadowResolution shadowRes,
            float shadowDist, int cascades, LightRenderingMode addLights, int addLimit, MsaaQuality msaa)
        {
            // Use URP's own factory (private in 17.x) so postProcessData etc. are wired.
            UniversalRendererData rendererData;
            var createMethod = typeof(UniversalRenderPipelineAsset).GetMethod("CreateRendererData", BindingFlags.NonPublic | BindingFlags.Static);
            if (createMethod != null)
                rendererData = (UniversalRendererData)createMethod.Invoke(null, new object[] { RendererType.UniversalRenderer });
            else
                rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
            string rendererPath = $"{Dir}/{name}_Renderer.asset";
            AssetDatabase.CreateAsset(rendererData, rendererPath);

            var asset = ScriptableObject.CreateInstance<UniversalRenderPipelineAsset>();
            SetField(asset, "m_RendererDataList", new[] { (ScriptableRendererData)rendererData });
            SetField(asset, "m_DefaultRendererIndex", 0);
            SetField(asset, "m_RenderScale", renderScale);
            SetField(asset, "m_SupportsHDR", hdr);
            SetField(asset, "m_RequireDepthTexture", false);
            SetField(asset, "m_RequireOpaqueTexture", false);
            SetField(asset, "m_MSAA", msaa);
            SetField(asset, "m_UpscalingFilter", Enum.Parse(typeof(UpscalingFilterSelection), "Auto"));
            SetField(asset, "m_MainLightShadowsSupported", true);
            SetField(asset, "m_MainLightShadowmapResolution", shadowRes);
            SetField(asset, "m_ShadowDistance", shadowDist);
            SetField(asset, "m_ShadowCascadeCount", cascades);
            SetField(asset, "m_AdditionalLightsRenderingMode", addLights);
            SetField(asset, "m_AdditionalLightsPerObjectLimit", addLimit);
            SetField(asset, "m_AdditionalLightShadowsSupported", false);
            AssetDatabase.CreateAsset(asset, $"{Dir}/{name}.asset");
            EditorUtility.SetDirty(asset);
            EditorUtility.SetDirty(rendererData);
            Debug.Log($"VisualPhase1Setup: created {name} (scale {renderScale}, shadows {shadowRes}@{shadowDist}m x{cascades}, msaa {msaa})");
            return asset;
        }

        /// <summary>Repoint baked Smoke material to URP Particles/Unlit with transparent alpha surface.</summary>
        public static void RepointSmoke()
        {
            var smoke = AssetDatabase.LoadAssetAtPath<Material>("Assets/KareraSpec/Resources/Materials/Smoke.mat");
            var pshader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (smoke != null && pshader != null)
            {
                var oldTex = smoke.mainTexture;
                smoke.shader = pshader;
                if (oldTex != null && smoke.HasProperty("_BaseMap")) smoke.SetTexture("_BaseMap", oldTex);
                if (smoke.HasProperty("_BaseColor")) smoke.SetColor("_BaseColor", Color.white);
                smoke.mainTexture = oldTex;
                if (smoke.HasProperty("_Surface")) smoke.SetFloat("_Surface", 1f);
                if (smoke.HasProperty("_Blend")) smoke.SetFloat("_Blend", 0f);
                if (smoke.HasProperty("_SrcBlend")) smoke.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                if (smoke.HasProperty("_DstBlend")) smoke.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                if (smoke.HasProperty("_ZWrite")) smoke.SetFloat("_ZWrite", 0f);
                smoke.renderQueue = 3000;
                smoke.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                EditorUtility.SetDirty(smoke);
                AssetDatabase.SaveAssets();
                Debug.Log("VisualPhase1Setup: Smoke.mat repointed to URP Particles/Unlit (transparent)");
            }
            else Debug.LogWarning($"VisualPhase1Setup: Smoke repoint skipped (smoke={smoke != null}, shader={pshader != null})");
        }

        public static void Run()
        {
            Directory.CreateDirectory(Dir);

            var low = MakeAsset("URP_Low", 0.75f, false, ShadowResolution._1024, 60f, 2, LightRenderingMode.PerVertex, 2, MsaaQuality.Disabled);
            var med = MakeAsset("URP_Medium", 0.9f, true, ShadowResolution._2048, 70f, 2, LightRenderingMode.PerVertex, 4, MsaaQuality.Disabled);
            var high = MakeAsset("URP_High", 1.0f, true, ShadowResolution._2048, 100f, 3, LightRenderingMode.PerPixel, 8, MsaaQuality._2x);

            // Default pipeline (fallback) = Medium.
            GraphicsSettings.defaultRenderPipeline = med;

            // Assign per quality tier by name via the QualitySettings asset.
            var qPath = "ProjectSettings/QualitySettings.asset";
            var all = AssetDatabase.LoadAllAssetsAtPath(qPath);
            if (all.Length > 0)
            {
                var so = new SerializedObject(all[0]);
                var arr = so.FindProperty("m_QualitySettings.Array");
                for (int i = 0; i < arr.arraySize; i++)
                {
                    var el = arr.GetArrayElementAtIndex(i);
                    string tierName = el.FindPropertyRelative("name").stringValue;
                    var pipe = tierName switch
                    {
                        "Very Low" => (RenderPipelineAsset)low,
                        "Low" => low,
                        "Medium" => med,
                        "High" => high,
                        "Very High" => high,
                        "Ultra" => high,
                        _ => med,
                    };
                    el.FindPropertyRelative("customRenderPipeline").objectReferenceValue = pipe;
                    Debug.Log($"VisualPhase1Setup: tier '{tierName}' -> {pipe.name}");
                }
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(all[0]);
            }
            else Debug.LogWarning("VisualPhase1Setup: QualitySettings asset not found");

            // Linear colour space (desktop targets support it).
            PlayerSettings.colorSpace = ColorSpace.Linear;
            Debug.Log("VisualPhase1Setup: colorSpace = Linear");

            RepointSmoke();

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("VisualPhase1Setup: DONE");
        }
    }
}
