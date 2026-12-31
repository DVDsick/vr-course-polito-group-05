using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Rebuilds the interior (Y = -16.85 m) and exterior (Y = -17.00 m) window wall of the Room mesh
/// from Post office.fbx using clean axis-aligned quads so there is no concave N-gon / collinear
/// sliver edge at Z = 1.0 m between the two waiting-hall windows.
/// </summary>
public static class FixRoomWallSeam
{
    private const string OutputMeshPath = "Assets/FlippedMeshes/Room_CleanWalls.asset";
    private const string FbxPath = "Assets/Models/Architecture/Post office.fbx";

    [MenuItem("Tools/Fix Room Wall Seam")]
    public static void FixWallSeam()
    {
        Mesh sourceMesh = FindRoomMeshInFbx();
        if (sourceMesh == null)
        {
            Debug.LogError($"[FixRoomWallSeam] Could not find 'Room' mesh inside {FbxPath}.");
            return;
        }

        // Detect Unity import scale (typically 0.01 because FBX node scale is 100) and X handedness sign
        float s = sourceMesh.bounds.size.z / 3.0f;
        float xSign = sourceMesh.bounds.center.x < 0f ? -1f : 1f;
        float yInt = -16.85f * s;
        float yExt = -17.00f * s;
        float planeEps = 0.02f * s;

        Vector3[] srcVerts = sourceMesh.vertices;
        Vector3[] srcNorms = sourceMesh.normals;
        Vector2[] srcUvs = sourceMesh.uv;
        int[] srcTris = sourceMesh.triangles;

        var verts = new List<Vector3>(srcVerts.Length + 80);
        var norms = new List<Vector3>(srcVerts.Length + 80);
        var uvs = new List<Vector2>(srcVerts.Length + 80);
        var tris = new List<int>(srcTris.Length + 120);

        int removedTris = 0;

        // 1. Copy all triangles NOT lying on the interior/exterior window wall
        for (int i = 0; i < srcTris.Length; i += 3)
        {
            int i0 = srcTris[i];
            int i1 = srcTris[i + 1];
            int i2 = srcTris[i + 2];

            Vector3 v0 = srcVerts[i0];
            Vector3 v1 = srcVerts[i1];
            Vector3 v2 = srcVerts[i2];

            bool onInt = Mathf.Abs(v0.y - yInt) < planeEps &&
                         Mathf.Abs(v1.y - yInt) < planeEps &&
                         Mathf.Abs(v2.y - yInt) < planeEps;
            bool onExt = Mathf.Abs(v0.y - yExt) < planeEps &&
                         Mathf.Abs(v1.y - yExt) < planeEps &&
                         Mathf.Abs(v2.y - yExt) < planeEps;

            if (onInt || onExt)
            {
                removedTris++;
                continue;
            }

            int baseIdx = verts.Count;
            verts.Add(v0); verts.Add(v1); verts.Add(v2);
            norms.Add(srcNorms[i0]); norms.Add(srcNorms[i1]); norms.Add(srcNorms[i2]);
            uvs.Add(srcUvs != null && srcUvs.Length > i0 ? srcUvs[i0] : Vector2.zero);
            uvs.Add(srcUvs != null && srcUvs.Length > i1 ? srcUvs[i1] : Vector2.zero);
            uvs.Add(srcUvs != null && srcUvs.Length > i2 ? srcUvs[i2] : Vector2.zero);
            tris.Add(baseIdx); tris.Add(baseIdx + 1); tris.Add(baseIdx + 2);
        }

        // Helper to emit a clean quad on a constant-Y wall plane with guaranteed outward normal winding
        void AddWallQuad(float x0m, float x1m, float z0m, float z1m, float yPlane, Vector3 desiredNormal, float uvXOffset, float uvXScale)
        {
            Vector3 p00 = new Vector3(xSign * x0m * s, yPlane, z0m * s);
            Vector3 p10 = new Vector3(xSign * x1m * s, yPlane, z0m * s);
            Vector3 p11 = new Vector3(xSign * x1m * s, yPlane, z1m * s);
            Vector3 p01 = new Vector3(xSign * x0m * s, yPlane, z1m * s);

            Vector2 uv00 = new Vector2((x0m - uvXOffset) * uvXScale, z0m);
            Vector2 uv10 = new Vector2((x1m - uvXOffset) * uvXScale, z0m);
            Vector2 uv11 = new Vector2((x1m - uvXOffset) * uvXScale, z1m);
            Vector2 uv01 = new Vector2((x0m - uvXOffset) * uvXScale, z1m);

            int b = verts.Count;
            verts.Add(p00); verts.Add(p10); verts.Add(p11); verts.Add(p01);
            norms.Add(desiredNormal); norms.Add(desiredNormal); norms.Add(desiredNormal); norms.Add(desiredNormal);
            uvs.Add(uv00); uvs.Add(uv10); uvs.Add(uv11); uvs.Add(uv01);

            Vector3 triNormal = Vector3.Cross(p10 - p00, p11 - p00);
            if (Vector3.Dot(triNormal, desiredNormal) >= 0f)
            {
                tris.Add(b); tris.Add(b + 1); tris.Add(b + 2);
                tris.Add(b); tris.Add(b + 2); tris.Add(b + 3);
            }
            else
            {
                tris.Add(b); tris.Add(b + 2); tris.Add(b + 1);
                tris.Add(b); tris.Add(b + 3); tris.Add(b + 2);
            }
        }

        // 2. Rebuild interior wall (Y = -16.85 m, normal = +Y) with 9 clean quads.
        //    Crucially, the pillar between the two windows [4.099..5.901] is ONE unbroken quad [0..3.0],
        //    eliminating the collinear horizontal seam at Z = 1.0 m completely.
        float intUvScale = 17.0f / 16.70f;
        AddWallQuad(0.15f,  1.901f, 0.0f,   3.0f,   yInt, Vector3.up, 0.15f, intUvScale);
        AddWallQuad(1.901f, 4.099f, 0.0f,   1.0f,   yInt, Vector3.up, 0.15f, intUvScale);
        AddWallQuad(1.901f, 4.099f, 2.398f, 3.0f,   yInt, Vector3.up, 0.15f, intUvScale);
        AddWallQuad(4.099f, 5.901f, 0.0f,   3.0f,   yInt, Vector3.up, 0.15f, intUvScale); // Unbroken pillar!
        AddWallQuad(5.901f, 8.099f, 0.0f,   1.0f,   yInt, Vector3.up, 0.15f, intUvScale);
        AddWallQuad(5.901f, 8.099f, 2.398f, 3.0f,   yInt, Vector3.up, 0.15f, intUvScale);
        AddWallQuad(8.099f, 13.5f,  0.0f,   3.0f,   yInt, Vector3.up, 0.15f, intUvScale);
        AddWallQuad(13.5f,  15.5f,  2.298f, 3.0f,   yInt, Vector3.up, 0.15f, intUvScale);
        AddWallQuad(15.5f,  16.85f, 0.0f,   3.0f,   yInt, Vector3.up, 0.15f, intUvScale);

        // 3. Rebuild exterior wall (Y = -17.00 m, normal = -Y) with 9 clean quads.
        AddWallQuad(0.0f,   1.901f, 0.0f,   3.0f,   yExt, Vector3.down, 0.0f, 1.0f);
        AddWallQuad(1.901f, 4.099f, 0.0f,   1.0f,   yExt, Vector3.down, 0.0f, 1.0f);
        AddWallQuad(1.901f, 4.099f, 2.398f, 3.0f,   yExt, Vector3.down, 0.0f, 1.0f);
        AddWallQuad(4.099f, 5.901f, 0.0f,   3.0f,   yExt, Vector3.down, 0.0f, 1.0f);
        AddWallQuad(5.901f, 8.099f, 0.0f,   1.0f,   yExt, Vector3.down, 0.0f, 1.0f);
        AddWallQuad(5.901f, 8.099f, 2.398f, 3.0f,   yExt, Vector3.down, 0.0f, 1.0f);
        AddWallQuad(8.099f, 13.5f,  0.0f,   3.0f,   yExt, Vector3.down, 0.0f, 1.0f);
        AddWallQuad(13.5f,  15.5f,  2.298f, 3.0f,   yExt, Vector3.down, 0.0f, 1.0f);
        AddWallQuad(15.5f,  17.0f,  0.0f,   3.0f,   yExt, Vector3.down, 0.0f, 1.0f);

        Mesh cleanMesh = new Mesh { name = "Room_CleanWalls" };
        cleanMesh.SetVertices(verts);
        cleanMesh.SetNormals(norms);
        cleanMesh.SetUVs(0, uvs);
        cleanMesh.SetTriangles(tris, 0);
        cleanMesh.RecalculateTangents();
        cleanMesh.RecalculateBounds();

        UnwrapParam.SetDefaults(out UnwrapParam param);
        param.packMargin = 0.04f;
        Unwrapping.GenerateSecondaryUVSet(cleanMesh, param);

        Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(OutputMeshPath);
        if (existing != null)
        {
            EditorUtility.CopySerialized(cleanMesh, existing);
            EditorUtility.SetDirty(existing);
            cleanMesh = existing;
        }
        else
        {
            AssetDatabase.CreateAsset(cleanMesh, OutputMeshPath);
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        // Assign to Room in active scene(s)
        int assigned = 0;
        foreach (MeshFilter mf in Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (mf.gameObject.name == "Room")
            {
                Undo.RecordObject(mf, "Assign Room_CleanWalls Mesh");
                mf.sharedMesh = cleanMesh;
                EditorUtility.SetDirty(mf);

                MeshCollider mc = mf.GetComponent<MeshCollider>();
                if (mc != null)
                {
                    Undo.RecordObject(mc, "Assign Room_CleanWalls Collider");
                    mc.sharedMesh = cleanMesh;
                    EditorUtility.SetDirty(mc);
                }

                EditorSceneManager.MarkSceneDirty(mf.gameObject.scene);
                assigned++;
            }
        }

        Debug.Log($"[FixRoomWallSeam] Built {OutputMeshPath} (replaced {removedTris} wall tris with 36 clean tris; assigned to {assigned} 'Room' object(s)). Save the scene and re-bake lighting if using baked lightmaps.");
    }

    private static Mesh FindRoomMeshInFbx()
    {
        Object[] assets = AssetDatabase.LoadAllAssetsAtPath(FbxPath);
        foreach (Object asset in assets)
        {
            if (asset is Mesh m && m.name == "Room")
                return m;
        }
        return null;
    }
}
