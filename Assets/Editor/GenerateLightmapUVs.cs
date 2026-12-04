using UnityEditor;
using UnityEngine;

public static class GenerateLightmapUVs
{
    [MenuItem("Tools/Generate Lightmap UVs (FlippedMeshes)")]
    public static void GenerateForFlippedMeshes()
    {
        string[] guids = AssetDatabase.FindAssets("t:Mesh", new[] { "Assets/FlippedMeshes" });
        int updated = 0;

        foreach (string guid in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (mesh == null) continue;

            // Genera UV2 (Lightmap UVs) solo se mancanti
            if (mesh.uv2 == null || mesh.uv2.Length == 0)
            {
                UnwrapParam.SetDefaults(out UnwrapParam param);
                param.packMargin = 0.04f; // margine per evitare bleeding tra chart
                Unwrapping.GenerateSecondaryUVSet(mesh, param);
                EditorUtility.SetDirty(mesh);
                updated++;
                Debug.Log($"[LightmapUV] Generate UV2 per: {path}", mesh);
            }
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log($"[LightmapUV] Completato. Mesh aggiornate: {updated}");
    }
}