using System;
using System.IO;
using UnityEngine;

namespace Sperlich.SPainterLink
{
    /// <summary>One exported map as described in the manifest.</summary>
    [Serializable]
    public sealed class ManifestMap
    {
        public string name;
        public string file;
        public string hash;
        public bool srgb;
        public bool normalMap;
        public string property;
        public string keyword;
        public int bitDepth;
    }

    /// <summary>The <c>*.spainter.json</c> file SPainter writes after the textures of one texture set.</summary>
    [Serializable]
    public sealed class SPainterManifest
    {
        public const string Suffix = ".spainter.json";
        public int schema;
        public string app;
        public string mesh;
        public string set;
        public string material;
        public string shader;
        public string template;
        public string normalConvention;
        public ManifestMap[] maps;
        public string exported;

        /// <summary>Asset path of the manifest (not part of the JSON).</summary>
        [NonSerialized] public string path;

        public string Folder => Path.GetDirectoryName(path)?.Replace('\\', '/');

        public static SPainterManifest Load(string assetPath)
        {
            try
            {
                var m = JsonUtility.FromJson<SPainterManifest>(File.ReadAllText(assetPath));
                if (m == null || m.maps == null) return null;
                m.path = assetPath;
                return m;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"SPainter Link: could not read {assetPath}: {e.Message}");
                return null;
            }
        }

        /// <summary>The manifest in the same folder that lists this texture file, or null.</summary>
        public static (SPainterManifest Manifest, ManifestMap Map) FindFor(string textureAssetPath)
        {
            var folder = Path.GetDirectoryName(textureAssetPath);
            var file = Path.GetFileName(textureAssetPath);
            if (folder == null || !Directory.Exists(folder)) return (null, null);
            foreach (var mf in Directory.GetFiles(folder, "*" + Suffix))
            {
                var m = Load(mf.Replace('\\', '/'));
                if (m == null) continue;
                foreach (var map in m.maps)
                    if (string.Equals(map.file, file, StringComparison.OrdinalIgnoreCase)) return (m, map);
            }
            return (null, null);
        }
    }
}
