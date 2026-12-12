using UnityEditor;
using UnityEngine;

namespace Sperlich.SPainterLink
{
    /// <summary>Window > SPainter Link: lists manifests and rebuilds materials.</summary>
    public sealed class SPainterLinkWindow : EditorWindow
    {
        Vector2 _scroll;

        [MenuItem("Window/SPainter Link")]
        static void Open() => GetWindow<SPainterLinkWindow>("SPainter Link");

        void OnGUI()
        {
            EditorGUILayout.LabelField("Export from SPainter into a folder inside Assets. Materials update automatically.", EditorStyles.wordWrappedLabel);
            if (GUILayout.Button("Rebuild all materials")) ShowNotification(new GUIContent($"{SPainterMaterialBuilder.BuildAll()} materials rebuilt"));
            EditorGUILayout.Space();
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (var guid in AssetDatabase.FindAssets("t:TextAsset"))
            {
                var p = AssetDatabase.GUIDToAssetPath(guid);
                if (!p.EndsWith(SPainterManifest.Suffix, System.StringComparison.OrdinalIgnoreCase)) continue;
                var m = SPainterManifest.Load(p);
                if (m == null) continue;
                EditorGUILayout.LabelField($"{m.material}  ({m.maps.Length} maps, {m.template})", EditorStyles.boldLabel);
                EditorGUILayout.LabelField(p, EditorStyles.miniLabel);
                EditorGUILayout.LabelField($"Exported {m.exported}", EditorStyles.miniLabel);
            }
            EditorGUILayout.EndScrollView();
        }
    }
}
