using System.IO;
using UnityEditor;
using UnityEngine;

namespace Sperlich.SPainterLink
{
    /// <summary>Creates or updates the material of one texture set. Changes only the properties the manifest manages.</summary>
    public static class SPainterMaterialBuilder
    {
        public static Material Build(string manifestPath)
        {
            var m = SPainterManifest.Load(manifestPath);
            if (m == null) return null;
            if (string.IsNullOrEmpty(m.shader)) return null; // engine-neutral template: textures only
            var shader = Shader.Find(m.shader);
            if (shader == null)
            {
                Debug.LogWarning($"SPainter Link: shader '{m.shader}' not found. Is the Universal Render Pipeline installed and active? Textures are imported, no material was made.");
                return null;
            }
            var matPath = $"{m.Folder}/{m.material}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            var created = mat == null;
            if (created) mat = new Material(shader) { name = m.material };
            else if (mat.shader != shader) mat.shader = shader;

            foreach (var map in m.maps)
            {
                if (string.IsNullOrEmpty(map.property)) continue;
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{m.Folder}/{map.file}");
                if (tex == null) { Debug.LogWarning($"SPainter Link: texture {map.file} missing for {m.material}."); continue; }
                mat.SetTexture(map.property, tex);
                if (!string.IsNullOrEmpty(map.keyword)) mat.EnableKeyword(map.keyword);
                switch (map.property)
                {
                    case "_MetallicGlossMap": Set(mat, "_Smoothness", 1f); Set(mat, "_SmoothnessTextureChannel", 0f); Set(mat, "_Metallic", 1f); break;
                    case "_SpecGlossMap":
                        Set(mat, "_WorkflowMode", 0f); Set(mat, "_Smoothness", 1f); Set(mat, "_GlossMapScale", 1f); Set(mat, "_SmoothnessTextureChannel", 0f);
                        if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", Color.white);
                        mat.EnableKeyword("_SPECULAR_SETUP");
                        break;
                    case "_BumpMap": Set(mat, "_BumpScale", 1f); break;
                    case "_OcclusionMap": Set(mat, "_OcclusionStrength", 1f); break;
                    case "_EmissionMap":
                        mat.SetColor("_EmissionColor", Color.white);
                        mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                        break;
                }
            }
            if (created) AssetDatabase.CreateAsset(mat, matPath);
            else EditorUtility.SetDirty(mat);
            AssetDatabase.SaveAssetIfDirty(mat);
            Debug.Log($"SPainter Link: {(created ? "created" : "updated")} {matPath}");
            return mat;
        }

        /// <summary>Rebuilds every material from all manifests in the project.</summary>
        public static int BuildAll()
        {
            var n = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:TextAsset"))
            {
                var p = AssetDatabase.GUIDToAssetPath(guid);
                if (p.EndsWith(SPainterManifest.Suffix, System.StringComparison.OrdinalIgnoreCase) && Build(p) != null) n++;
            }
            return n;
        }

        static void Set(Material m, string name, float v) { if (m.HasProperty(name)) m.SetFloat(name, v); }
    }
}
