using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Attach to the root of cassettiera_chiusa. Automatically groups all drawer parts
/// (Cassetto_1, Cassetto_2, Cassetto_3) under their pivot transforms, ensures MeshColliders
/// exist on all drawer meshes, and wires XRSimpleInteractable + CabinetDrawer on each drawer.
/// </summary>
public class CabinetDrawerController : MonoBehaviour
{
    [Header("Drawer Travel")]
    [Tooltip("Fraction of each drawer's depth to slide open (e.g. 0.7 = 70%).")]
    [Range(0.2f, 0.95f)]
    [SerializeField] private float openFraction = 0.7f;
    [Tooltip("Fallback distance in meters if bounds cannot be measured.")]
    [SerializeField] private float fallbackOpenDistance = 0.35f;
    [Tooltip("Seconds to complete the open/close slide animation.")]
    [SerializeField] private float slideDuration = 0.7f;

    [Header("Optional Audio")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip hoverClip;
    [SerializeField] private AudioClip openDrawerClip;
    [SerializeField] private AudioClip closeDrawerClip;
    [Tooltip("Optional start offset in seconds to skip leading silence in the drawer clip.")]
    [Min(0f)]
    [SerializeField] private float clipStartTime = 0.1f;
    [Tooltip("Optional max playback duration in seconds of source clip (0 = play until end).")]
    [Min(0f)]
    [SerializeField] private float clipMaxDuration = 1.1f;
    [Tooltip("Playback speed / pitch multiplier for the drawer sound.")]
    [Range(0.5f, 3f)]
    [SerializeField] private float audioPitch = 1.55f;

    private static readonly string[] DrawerKeys = { "Cassetto_1", "Cassetto_2", "Cassetto_3" };

    private void Awake()
    {
        SetupDrawers();
    }

    private void SetupDrawers()
    {
        // If another CabinetDrawerController exists on an ancestor (e.g. cassettiera_chiusa root), let the root handle all drawers.
        if (transform.parent != null && transform.parent.GetComponentInParent<CabinetDrawerController>() != null)
        {
            return;
        }

        // If placed on an individual drawer part (e.g. Maniglia_Barra), walk up to the cabinet root and wire just that drawer.
        string singleDrawerKey = FindMatchingDrawerKey(name);
        Transform searchRoot = transform;
        if (singleDrawerKey != null)
        {
            searchRoot = FindCabinetRoot();
        }

        Vector3 outwardDir = ComputeCabinetOutwardDirection(searchRoot);
        Transform[] allTransforms = searchRoot.GetComponentsInChildren<Transform>(true);

        int wiredCount = 0;
        foreach (string key in DrawerKeys)
        {
            if (singleDrawerKey != null && !string.Equals(key, singleDrawerKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Transform pivot = FindOrGroupDrawerPivot(key, searchRoot, allTransforms);
            if (pivot == null) continue;

            // Ensure every mesh in this drawer has a Collider so DesktopRaycaster & XRI can hit it
            foreach (MeshFilter mf in pivot.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf != null && mf.sharedMesh != null && mf.GetComponent<Collider>() == null)
                {
                    mf.gameObject.AddComponent<MeshCollider>();
                }
            }

            Collider[] childColliders = pivot.GetComponentsInChildren<Collider>(true);
            if (childColliders.Length == 0)
            {
                Debug.LogWarning($"[CabinetDrawerController] Drawer '{pivot.name}' has no colliders.", pivot);
                continue;
            }

            XRSimpleInteractable xr = pivot.GetComponent<XRSimpleInteractable>();
            if (xr == null)
            {
                xr = pivot.gameObject.AddComponent<XRSimpleInteractable>();
            }
            if (xr.colliders.Count == 0)
            {
                foreach (Collider col in childColliders)
                {
                    if (col != null) xr.colliders.Add(col);
                }
            }

            CabinetDrawer drawer = pivot.GetComponent<CabinetDrawer>();
            if (drawer == null)
            {
                drawer = pivot.gameObject.AddComponent<CabinetDrawer>();
            }

            float travel = ComputeDrawerTravelDistance(pivot, outwardDir);
            drawer.Initialize(outwardDir, travel, slideDuration);
            drawer.ConfigureDrawerAudio(audioSource, openDrawerClip, closeDrawerClip, hoverClip, clipStartTime, clipMaxDuration, audioPitch);
            wiredCount++;
        }

        if (wiredCount == 0)
        {
            Debug.LogWarning($"[CabinetDrawerController] No drawers matching Cassetto_1/2/3 found under '{name}'.", this);
        }
    }

    private string FindMatchingDrawerKey(string objectName)
    {
        foreach (string key in DrawerKeys)
        {
            if (objectName.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return key;
            }
        }
        return null;
    }

    private Transform FindCabinetRoot()
    {
        Transform current = transform.parent;
        while (current != null)
        {
            if (current.name.IndexOf("Cassettiera", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return current;
            }
            if (current.parent == null)
            {
                return current;
            }
            current = current.parent;
        }
        return transform;
    }

    private Transform FindOrGroupDrawerPivot(string drawerKey, Transform searchRoot, Transform[] allTransforms)
    {
        Transform pivot = null;
        List<Transform> drawerParts = new List<Transform>();

        foreach (Transform t in allTransforms)
        {
            if (t == null || t == searchRoot) continue;
            if (t.name.IndexOf(drawerKey, StringComparison.OrdinalIgnoreCase) < 0) continue;

            drawerParts.Add(t);
            if (pivot == null && t.name.IndexOf("Pivot", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                pivot = t;
            }
        }

        if (drawerParts.Count == 0) return null;
        if (pivot == null) pivot = drawerParts[0];

        // If Blender exported drawer parts as siblings of Pivot instead of children, parent them under Pivot
        foreach (Transform part in drawerParts)
        {
            if (part == pivot) continue;
            if (!part.IsChildOf(pivot))
            {
                part.SetParent(pivot, true);
            }
        }

        return pivot;
    }

    private Vector3 ComputeCabinetOutwardDirection(Transform searchRoot)
    {
        bool hasFront = TryGetBoundsMatching(searchRoot, "Maniglia", out Bounds frontBounds) ||
                        TryGetBoundsMatching(searchRoot, "Frontale", out frontBounds);
        bool hasBack = TryGetBoundsMatching(searchRoot, "Schienale", out Bounds backBounds);

        if (hasFront && hasBack)
        {
            Vector3 delta = frontBounds.center - backBounds.center;
            delta.y = 0f;
            if (delta.sqrMagnitude > 0.0001f)
            {
                return Mathf.Abs(delta.x) >= Mathf.Abs(delta.z)
                    ? new Vector3(Mathf.Sign(delta.x), 0f, 0f)
                    : new Vector3(0f, 0f, Mathf.Sign(delta.z));
            }
        }

        if (hasFront && TryGetBoundsMatching(searchRoot, "", out Bounds totalBounds))
        {
            Vector3 delta = frontBounds.center - totalBounds.center;
            delta.y = 0f;
            if (delta.sqrMagnitude > 0.0001f)
            {
                return Mathf.Abs(delta.x) >= Mathf.Abs(delta.z)
                    ? new Vector3(Mathf.Sign(delta.x), 0f, 0f)
                    : new Vector3(0f, 0f, Mathf.Sign(delta.z));
            }
        }

        // Consolidated Blender FBXs (e.g. scrivania_OP, bancone Sportello3 drawers) may embed the
        // handle as a submesh with material name containing "Maniglia" instead of a separate GameObject.
        if (TryGetMaterialSubmeshOutwardXZ(searchRoot, "Maniglia", out Vector3 matOutward))
        {
            return matOutward;
        }

        // Never slide drawers vertically when the FBX root is rotated -90° around X (Blender export).
        Vector3 horizForward = searchRoot.forward;
        horizForward.y = 0f;
        if (horizForward.sqrMagnitude < 0.01f)
        {
            horizForward = -searchRoot.up;
            horizForward.y = 0f;
        }

        if (horizForward.sqrMagnitude > 0.0001f)
        {
            return Mathf.Abs(horizForward.x) >= Mathf.Abs(horizForward.z)
                ? new Vector3(Mathf.Sign(horizForward.x), 0f, 0f)
                : new Vector3(0f, 0f, Mathf.Sign(horizForward.z));
        }

        return Vector3.forward;
    }

    private bool TryGetMaterialSubmeshOutwardXZ(Transform searchRoot, string materialNameContains, out Vector3 outwardXZ)
    {
        outwardXZ = Vector3.zero;
        Vector3 handleSum = Vector3.zero;
        int handleCount = 0;
        Vector3 bodySum = Vector3.zero;
        int bodyCount = 0;

        foreach (MeshFilter mf in searchRoot.GetComponentsInChildren<MeshFilter>(true))
        {
            if (mf == null || mf.sharedMesh == null || !mf.sharedMesh.isReadable) continue;
            if (FindMatchingDrawerKey(mf.name) == null) continue;

            MeshRenderer mr = mf.GetComponent<MeshRenderer>();
            if (mr == null) continue;

            Mesh mesh = mf.sharedMesh;
            Material[] mats = mr.sharedMaterials;
            Vector3[] verts = mesh.vertices;

            for (int s = 0; s < mesh.subMeshCount && s < mats.Length; s++)
            {
                if (mats[s] == null) continue;
                int[] tris = mesh.GetTriangles(s);
                if (tris == null || tris.Length == 0) continue;

                bool isHandle = mats[s].name.IndexOf(materialNameContains, StringComparison.OrdinalIgnoreCase) >= 0;
                for (int i = 0; i < tris.Length; i++)
                {
                    Vector3 ws = mf.transform.TransformPoint(verts[tris[i]]);
                    if (isHandle) { handleSum += ws; handleCount++; }
                    else { bodySum += ws; bodyCount++; }
                }
            }
        }

        if (handleCount == 0 || bodyCount == 0) return false;

        Vector3 delta = (handleSum / handleCount) - (bodySum / bodyCount);
        delta.y = 0f;
        if (delta.sqrMagnitude < 0.0001f) return false;

        outwardXZ = Mathf.Abs(delta.x) >= Mathf.Abs(delta.z)
            ? new Vector3(Mathf.Sign(delta.x), 0f, 0f)
            : new Vector3(0f, 0f, Mathf.Sign(delta.z));
        return true;
    }

    private float ComputeDrawerTravelDistance(Transform pivot, Vector3 outwardDir)
    {
        Renderer[] renderers = pivot.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length == 0) return fallbackOpenDistance;

        Bounds b = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
        {
            if (renderers[i] != null) b.Encapsulate(renderers[i].bounds);
        }

        float depth = Mathf.Abs(outwardDir.x) >= Mathf.Abs(outwardDir.z) ? b.size.x : b.size.z;
        return depth > 0.05f ? depth * openFraction : fallbackOpenDistance;
    }

    private bool TryGetBoundsMatching(Transform searchRoot, string nameContains, out Bounds combined)
    {
        combined = default;
        bool hasBounds = false;

        foreach (Renderer rend in searchRoot.GetComponentsInChildren<Renderer>(true))
        {
            if (rend == null) continue;
            if (!string.IsNullOrEmpty(nameContains) &&
                rend.name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            if (!hasBounds)
            {
                combined = rend.bounds;
                hasBounds = true;
            }
            else
            {
                combined.Encapsulate(rend.bounds);
            }
        }

        return hasBounds;
    }
}
