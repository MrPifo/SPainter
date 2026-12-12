using System.Collections.Generic;
using UnityEditor;

namespace Sperlich.SPainterLink
{
    /// <summary>Applies import settings from the manifest before a texture imports, and rebuilds materials when a manifest changes.</summary>
    public sealed class SPainterPostprocessor : AssetPostprocessor
    {
        void OnPreprocessTexture()
        {
            var (manifest, map) = SPainterManifest.FindFor(assetPath);
            if (manifest == null) return;
            var importer = (TextureImporter)assetImporter;
            importer.textureType = map.normalMap ? TextureImporterType.NormalMap : TextureImporterType.Default;
            importer.sRGBTexture = map.srgb && !map.normalMap;
            importer.alphaIsTransparency = false;
            importer.mipmapEnabled = true;
            importer.isReadable = false;
            if (map.bitDepth == 16)
            {
                // 16-bit maps (height) would be cut to 8 bits by the default compressed format.
                var settings = importer.GetDefaultPlatformTextureSettings();
                settings.format = TextureImporterFormat.R16;
                settings.textureCompression = TextureImporterCompression.Uncompressed;
                importer.SetPlatformTextureSettings(settings);
            }
        }

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            var manifests = new List<string>();
            foreach (var p in imported)
                if (p.EndsWith(SPainterManifest.Suffix, System.StringComparison.OrdinalIgnoreCase)) manifests.Add(p);
            if (manifests.Count == 0) return;
            // Textures of the same refresh are imported by now; create assets outside the import callback.
            EditorApplication.delayCall += () => { foreach (var m in manifests) SPainterMaterialBuilder.Build(m); };
        }
    }
}
