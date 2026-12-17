using UnityEngine;

/// <summary>
/// Interactive cabinet drawer implementing Interactable (via InteractableBase) for both
/// VR (XRSimpleInteractable) and Desktop (DesktopRaycaster). Slides smoothly in world space
/// so FBX parent scales/rotations do not distort drawer travel.
/// </summary>
public class CabinetDrawer : InteractableBase
{
    [Header("Drawer Slide Settings")]
    [Tooltip("Distance in world meters to slide open.")]
    [SerializeField] private float openDistance = 0.38f;
    [Tooltip("Seconds to complete the open/close slide animation.")]
    [SerializeField] private float slideDuration = 0.7f;
    [Tooltip("Optional override for world-space outward pull direction (auto-detected when zero).")]
    [SerializeField] private Vector3 worldPullDirection = Vector3.zero;

    [Header("Drawer Audio")]
    [SerializeField] private AudioClip openDrawerClip;
    [SerializeField] private AudioClip closeDrawerClip;
    [Min(0f)]
    [SerializeField] private float clipStartTime = 0.1f;
    [Min(0f)]
    [SerializeField] private float clipMaxDuration = 1.1f;
    [Range(0.5f, 3f)]
    [SerializeField] private float audioPitch = 1.55f;

    private AudioSource drawerAudioSource;

    private Vector3 closedWorldPos;
    private Vector3 openWorldPos;
    private float currentProgress;
    private float targetProgress;
    private bool initialized;

    public bool IsOpen => targetProgress > 0.5f;

    protected override void Awake()
    {
        base.Awake();
        if (!initialized)
        {
            Initialize(DetectPullDirectionFromHierarchy());
        }
    }

    /// <summary>
    /// Initializes closed/open world positions using a known outward horizontal direction.
    /// </summary>
    public void Initialize(Vector3 outwardWorldDir, float customOpenDistance = -1f, float customSlideDuration = -1f)
    {
        if (customOpenDistance > 0f)
        {
            openDistance = customOpenDistance;
        }
        if (customSlideDuration > 0f)
        {
            slideDuration = customSlideDuration;
        }

        Vector3 dir = new Vector3(outwardWorldDir.x, 0f, outwardWorldDir.z);
        if (dir.sqrMagnitude < 0.0001f)
        {
            dir = DetectPullDirectionFromHierarchy();
        }
        dir.Normalize();

        worldPullDirection = dir;
        closedWorldPos = transform.position;
        openWorldPos = closedWorldPos + dir * openDistance;
        initialized = true;
    }

    public void ConfigureDrawerAudio(
        AudioSource source,
        AudioClip openClip,
        AudioClip closeClip,
        AudioClip hover = null,
        float startTime = 0.1f,
        float maxDuration = 1.1f,
        float pitch = 1.55f)
    {
        drawerAudioSource = source;
        ConfigureAudio(source, hover);
        if (openClip != null) openDrawerClip = openClip;
        if (closeClip != null) closeDrawerClip = closeClip;
        clipStartTime = Mathf.Max(0f, startTime);
        clipMaxDuration = Mathf.Max(0f, maxDuration);
        audioPitch = Mathf.Clamp(pitch, 0.5f, 3f);
    }

    private void Update()
    {
        if (!initialized || Mathf.Approximately(currentProgress, targetProgress)) return;

        float step = slideDuration > 0.001f ? Time.deltaTime / slideDuration : 1f;
        currentProgress = Mathf.MoveTowards(currentProgress, targetProgress, step);

        float eased = Mathf.SmoothStep(0f, 1f, currentProgress);
        transform.position = Vector3.Lerp(closedWorldPos, openWorldPos, eased);
    }

    protected override void OnInteract()
    {
        Toggle();
    }

    public void Toggle()
    {
        if (IsOpen) Close();
        else Open();
    }

    public void Open()
    {
        if (Mathf.Approximately(targetProgress, 1f)) return;
        targetProgress = 1f;
        PlayDrawerClip(openDrawerClip);
    }

    public void Close()
    {
        if (Mathf.Approximately(targetProgress, 0f)) return;
        targetProgress = 0f;
        PlayDrawerClip(closeDrawerClip);
    }

    private void PlayDrawerClip(AudioClip clip)
    {
        if (clip == null) return;

        AudioSource src = drawerAudioSource != null ? drawerAudioSource : GetComponent<AudioSource>();
        if (src != null && (clipStartTime > 0f || clipMaxDuration > 0f || !Mathf.Approximately(audioPitch, 1f)))
        {
            float pitch = Mathf.Max(0.1f, audioPitch);
            src.Stop();
            src.clip = clip;
            src.pitch = pitch;
            src.time = Mathf.Clamp(clipStartTime, 0f, Mathf.Max(0f, clip.length - 0.01f));
            src.Play();

            if (clipMaxDuration > 0f)
            {
                src.SetScheduledEndTime(AudioSettings.dspTime + (clipMaxDuration / pitch));
            }
        }
        else
        {
            PlayClip(clip);
        }
    }

    private Vector3 DetectPullDirectionFromHierarchy()
    {
        if (worldPullDirection.sqrMagnitude > 0.0001f)
        {
            return new Vector3(worldPullDirection.x, 0f, worldPullDirection.z).normalized;
        }

        // Compare drawer front/handle bounds against parent cabinet bounds in world XZ
        if (transform.parent != null &&
            TryGetCombinedBounds(transform, out Bounds drawerBounds) &&
            TryGetCombinedBounds(transform.parent, out Bounds cabinetBounds))
        {
            Vector3 delta = drawerBounds.center - cabinetBounds.center;
            delta.y = 0f;
            if (delta.sqrMagnitude > 0.0001f)
            {
                // Snap to dominant horizontal axis (X or Z) so drawer slides straight
                return Mathf.Abs(delta.x) >= Mathf.Abs(delta.z)
                    ? new Vector3(Mathf.Sign(delta.x), 0f, 0f)
                    : new Vector3(0f, 0f, Mathf.Sign(delta.z));
            }
        }

        // Fallback for Blender FBX (-90 X rotation): local -Y often points forward in world XZ
        Vector3 fallback = new Vector3(-transform.up.x, 0f, -transform.up.z);
        return fallback.sqrMagnitude > 0.0001f ? fallback.normalized : Vector3.forward;
    }

    private static bool TryGetCombinedBounds(Transform root, out Bounds combined)
    {
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
        combined = default;
        bool hasBounds = false;

        foreach (Renderer rend in renderers)
        {
            if (rend == null) continue;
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
