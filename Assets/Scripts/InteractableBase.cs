using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Abstract base class implementing Interactable for both VR (XRI) and Desktop (DesktopRaycaster).
/// Handles the Signal stage (3D MaterialPropertyBlock hover highlight + optional audio) and
/// automatically binds XRBaseInteractable hover/select events when present.
/// </summary>
public abstract class InteractableBase : MonoBehaviour, Interactable
{
    [Header("Interaction Contract")]
    [SerializeField] private string interactionPrompt = "Interact";

    [Header("Hover Signal (VR & Desktop)")]
    [SerializeField] private bool enableHoverHighlight = true;
    [Tooltip("Automatically picks between primary (Poste Yellow) and alternate (Poste Blue) for best contrast against each object's color.")]
    [SerializeField] private bool autoContrastPalette = true;
    [SerializeField] private Color hoverTintColor = new Color(1.000f, 0.824f, 0.259f, 1f); // Poste Giallo (#FFD242)
    [SerializeField] private Color alternateHoverTintColor = new Color(0.263f, 0.608f, 1.000f, 1f); // Poste Blu (#439BFF)
    [Range(0f, 1f)]
    [SerializeField] private float hoverTintStrength = 0.55f;
    [SerializeField] private Color hoverEmissionColor = new Color(0.30f, 0.24f, 0.06f, 1f);
    [SerializeField] private Color alternateHoverEmissionColor = new Color(0.08f, 0.22f, 0.40f, 1f);
    [Tooltip("Optional explicit renderers to highlight. Auto-discovers child Renderers when empty.")]
    [SerializeField] private Renderer[] highlightRenderers;

    [Header("Optional Audio Feedback")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip hoverClip;
    [SerializeField] private AudioClip interactClip;

    private XRBaseInteractable xrInteractable;
    private MaterialPropertyBlock propertyBlock;
    private Color[] baseColors;
    private int[] baseColorPropertyIds;
    private bool isHovered;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int LegacyColorId = Shader.PropertyToID("_Color");
    private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

    public virtual bool CanInteract => isActiveAndEnabled;
    public virtual string InteractionPrompt => interactionPrompt;
    protected virtual bool InvokeInteractOnXRSelect => true;
    protected XRBaseInteractable XRInteractable => xrInteractable;
    protected bool IsHovered => isHovered;

    protected virtual void Awake()
    {
        CacheHighlightRenderers();
        BindXRInteractable();
    }

    protected virtual void OnDisable()
    {
        if (isHovered)
        {
            isHovered = false;
            ApplyHoverVisuals(false);
        }
    }

    protected virtual void OnDestroy()
    {
        UnbindXRInteractable();
    }

    public virtual void OnHoverEnter()
    {
        if (!CanInteract || isHovered) return;

        isHovered = true;
        ApplyHoverVisuals(true);
        PlayClip(hoverClip);
    }

    public virtual void OnHoverExit()
    {
        if (!isHovered) return;

        isHovered = false;
        ApplyHoverVisuals(false);
    }

    public void Interact()
    {
        if (!CanInteract) return;

        PlayClip(interactClip);
        OnInteract();
    }

    /// <summary>
    /// Concrete reaction implemented by each distinct Sportello 3 interactable class.
    /// </summary>
    protected abstract void OnInteract();

    protected void PlayClip(AudioClip clip, float volumeScale = 1f)
    {
        if (audioSource != null && clip != null)
        {
            audioSource.PlayOneShot(clip, Mathf.Clamp01(volumeScale));
        }
    }

    public void ConfigureAudio(AudioSource source, AudioClip hover = null, AudioClip interact = null)
    {
        if (source != null) audioSource = source;
        if (hover != null) hoverClip = hover;
        if (interact != null) interactClip = interact;
    }

    public void SetHighlightRenderers(Renderer[] renderers)
    {
        if (isHovered)
        {
            ApplyHoverVisuals(false);
        }

        highlightRenderers = renderers;
        CacheHighlightRenderers();

        if (isHovered)
        {
            ApplyHoverVisuals(true);
        }
    }

    private void CacheHighlightRenderers()
    {
        if (!enableHoverHighlight) return;

        if (highlightRenderers == null || highlightRenderers.Length == 0)
        {
            highlightRenderers = GetComponentsInChildren<Renderer>(true);
        }

        propertyBlock = new MaterialPropertyBlock();
        baseColors = new Color[highlightRenderers.Length];
        baseColorPropertyIds = new int[highlightRenderers.Length];

        for (int i = 0; i < highlightRenderers.Length; i++)
        {
            Renderer rend = highlightRenderers[i];
            if (rend == null || rend.sharedMaterial == null) continue;

            Material mat = rend.sharedMaterial;
            if (mat.HasProperty(BaseColorId))
            {
                baseColorPropertyIds[i] = BaseColorId;
                baseColors[i] = mat.GetColor(BaseColorId);
            }
            else if (mat.HasProperty(LegacyColorId))
            {
                baseColorPropertyIds[i] = LegacyColorId;
                baseColors[i] = mat.GetColor(LegacyColorId);
            }
        }
    }

    private void ApplyHoverVisuals(bool hovered)
    {
        if (!enableHoverHighlight || highlightRenderers == null || propertyBlock == null) return;

        for (int i = 0; i < highlightRenderers.Length; i++)
        {
            Renderer rend = highlightRenderers[i];
            if (rend == null) continue;

            if (!hovered)
            {
                rend.SetPropertyBlock(null);
                continue;
            }

            rend.GetPropertyBlock(propertyBlock);
            bool useAlternate = autoContrastPalette && ShouldUseAlternateColor(baseColors[i]);
            Color activeTint = useAlternate ? alternateHoverTintColor : hoverTintColor;
            Color activeEmission = useAlternate ? alternateHoverEmissionColor : hoverEmissionColor;

            int propId = baseColorPropertyIds[i];
            if (propId != 0)
            {
                Color blended = Color.Lerp(baseColors[i], activeTint, hoverTintStrength);
                propertyBlock.SetColor(propId, blended);
            }

            if (rend.sharedMaterial != null && rend.sharedMaterial.HasProperty(EmissionColorId))
            {
                propertyBlock.SetColor(EmissionColorId, activeEmission);
            }

            rend.SetPropertyBlock(propertyBlock);
        }
    }

    private bool ShouldUseAlternateColor(Color baseColor)
    {
        float distPrimary = ColorDistanceSq(baseColor, hoverTintColor);
        float distAlternate = ColorDistanceSq(baseColor, alternateHoverTintColor);
        return distAlternate > distPrimary;
    }

    private static float ColorDistanceSq(Color a, Color b)
    {
        float dr = a.r - b.r;
        float dg = a.g - b.g;
        float db = a.b - b.b;
        return dr * dr + dg * dg + db * db;
    }

    private void BindXRInteractable()
    {
        if (!TryGetComponent(out xrInteractable)) return;

        xrInteractable.firstHoverEntered.AddListener(HandleXRFirstHoverEntered);
        xrInteractable.lastHoverExited.AddListener(HandleXRLastHoverExited);

        if (InvokeInteractOnXRSelect)
        {
            xrInteractable.selectEntered.AddListener(HandleXRSelectEntered);
        }
    }

    private void UnbindXRInteractable()
    {
        if (xrInteractable == null) return;

        xrInteractable.firstHoverEntered.RemoveListener(HandleXRFirstHoverEntered);
        xrInteractable.lastHoverExited.RemoveListener(HandleXRLastHoverExited);

        if (InvokeInteractOnXRSelect)
        {
            xrInteractable.selectEntered.RemoveListener(HandleXRSelectEntered);
        }
    }

    private void HandleXRFirstHoverEntered(HoverEnterEventArgs _)
    {
        OnHoverEnter();
    }

    private void HandleXRLastHoverExited(HoverExitEventArgs _)
    {
        OnHoverExit();
    }

    private void HandleXRSelectEntered(SelectEnterEventArgs _)
    {
        Interact();
    }
}
