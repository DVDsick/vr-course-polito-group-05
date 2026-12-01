using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Lightweight VR head-clipping safeguard: fades the view to black when the
/// VR camera physically leans inside solid geometry. Does not move the rig,
/// so it will not conflict with ChairSeat or RigSwitcher.
/// </summary>
[RequireComponent(typeof(Camera))]
public class VRHeadClipFade : MonoBehaviour
{
    [Header("Collision Check")]
    [SerializeField] private float headCheckRadius = 0.08f;
    [SerializeField] private LayerMask obstacleLayers = ~0;
    [SerializeField] private float fadeSpeed = 10f;

    private Camera targetCamera;
    private Transform rigRoot;
    private Material fadeMaterial;
    private Renderer fadeRenderer;
    private float currentAlpha;
    private readonly Collider[] overlapBuffer = new Collider[16];

    private void Awake()
    {
        targetCamera = GetComponent<Camera>();
        rigRoot = transform.root;

        // Exclude the Player layer by default if obstacleLayers is Everything (~0)
        int playerLayer = LayerMask.NameToLayer("Player");
        if (playerLayer >= 0 && obstacleLayers == ~0)
        {
            obstacleLayers &= ~(1 << playerLayer);
        }

        CreateFadeQuad();
    }

    private void CreateFadeQuad()
    {
        GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.name = "VRHeadClipFadeQuad";
        Destroy(quad.GetComponent<Collider>());

        quad.transform.SetParent(transform, false);
        float dist = targetCamera != null ? Mathf.Max(targetCamera.nearClipPlane + 0.005f, 0.02f) : 0.05f;
        quad.transform.localPosition = new Vector3(0f, 0f, dist);
        quad.transform.localRotation = Quaternion.identity;
        quad.transform.localScale = new Vector3(2f, 2f, 1f);

        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) shader = Shader.Find("Unlit/Color");

        fadeMaterial = new Material(shader);
        ConfigureTransparentMaterial(fadeMaterial);

        fadeRenderer = quad.GetComponent<Renderer>();
        fadeRenderer.sharedMaterial = fadeMaterial;
        fadeRenderer.shadowCastingMode = ShadowCastingMode.Off;
        fadeRenderer.receiveShadows = false;
        fadeRenderer.enabled = false;
    }

    private void LateUpdate()
    {
        if (fadeMaterial == null) return;

        bool insideWall = IsHeadInsideGeometry();

        float targetAlpha = insideWall ? 1f : 0f;
        currentAlpha = Mathf.MoveTowards(currentAlpha, targetAlpha, fadeSpeed * Time.unscaledDeltaTime);

        if (currentAlpha <= 0.001f)
        {
            if (fadeRenderer.enabled) fadeRenderer.enabled = false;
            return;
        }

        if (!fadeRenderer.enabled) fadeRenderer.enabled = true;
        Color c = new Color(0f, 0f, 0f, currentAlpha);
        fadeMaterial.color = c;
        if (fadeMaterial.HasProperty("_BaseColor"))
        {
            fadeMaterial.SetColor("_BaseColor", c);
        }
    }

    private void OnDisable()
    {
        currentAlpha = 0f;
        if (fadeRenderer != null) fadeRenderer.enabled = false;
    }

    private void OnDestroy()
    {
        if (fadeMaterial != null) Destroy(fadeMaterial);
    }

    private bool IsHeadInsideGeometry()
    {
        int count = Physics.OverlapSphereNonAlloc(
            transform.position,
            headCheckRadius,
            overlapBuffer,
            obstacleLayers,
            QueryTriggerInteraction.Ignore
        );

        for (int i = 0; i < count; i++)
        {
            Collider col = overlapBuffer[i];
            if (col == null) continue;
            if (rigRoot != null && col.transform.IsChildOf(rigRoot)) continue;
            return true;
        }

        return false;
    }

    private static void ConfigureTransparentMaterial(Material mat)
    {
        if (mat == null) return;
        mat.color = new Color(0f, 0f, 0f, 0f);
        if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
        if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
        if (mat.HasProperty("_SrcBlend")) mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        if (mat.HasProperty("_DstBlend")) mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        if (mat.HasProperty("_ZWrite")) mat.SetInt("_ZWrite", 0);
        mat.renderQueue = (int)RenderQueue.Overlay;
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
    }
}
