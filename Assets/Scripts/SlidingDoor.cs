using UnityEngine;

/// <summary>
/// Smoothly slides a door/window panel (e.g. Window.R.005) horizontally when the active
/// VR or Desktop player comes close, then automatically closes after a few seconds.
/// Uses world-space meters so FBX parent scales (e.g. 100) do not distort slideDistance.
/// </summary>
public class SlidingDoor : MonoBehaviour
{
    [Header("Slide Settings")]
    [Tooltip("Automatically slide along the panel's widest horizontal axis (from Renderer/Collider bounds).")]
    [SerializeField] private bool autoDetectSlideAxis = true;
    [Tooltip("Optional target Transform to slide toward (e.g. Window.L.005). Overrides auto/manual direction.")]
    [SerializeField] private Transform slideTowardTarget;
    [Tooltip("Fraction of the distance toward Slide Toward Target (e.g. 0.7 = 70%, not at the max).")]
    [Range(0.05f, 1f)]
    [SerializeField] private float slideFraction = 0.7f;
    [Tooltip("Used if Auto Detect Slide Axis is off and Slide Toward Target is empty.")]
    [SerializeField] private Vector3 worldSlideDirection = Vector3.back;
    [Tooltip("Used if Slide Toward Target is empty: distance in meters to slide open.")]
    [SerializeField] private float slideDistance = 1.0f;
    [Tooltip("Seconds to complete the open/close slide animation.")]
    [SerializeField] private float slideDuration = 1.2f;

    [Header("Proximity & Auto-Close")]
    [SerializeField] private bool openOnProximity = true;
    [SerializeField] private float activationDistance = 2.5f;
    [Tooltip("Seconds to stay open before automatically sliding closed.")]
    [SerializeField] private float autoCloseDelay = 4.0f;

    [Header("Optional Audio")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip openClip;
    [SerializeField] private AudioClip closeClip;
    [Range(0f, 3f)]
    [SerializeField] private float volumeScale = 1f;
    [Tooltip("Optional start offset in seconds to skip leading silence in the audio clip.")]
    [Min(0f)]
    [SerializeField] private float clipStartTime = 0f;
    [Tooltip("Optional max playback duration in seconds of source clip (0 = play until end of clip).")]
    [Min(0f)]
    [SerializeField] private float clipMaxDuration = 0f;
    [Tooltip("Playback speed / pitch multiplier for the sliding sound (e.g. 1.67 to fit a 2s clip into a 1.2s slide).")]
    [Range(0.5f, 3f)]
    [SerializeField] private float audioPitch = 1f;

    private Vector3 closedWorldPos;
    private Vector3 openWorldPos;
    private Vector3 closedCenterOffset;
    private Bounds closedBounds;
    private bool hasClosedBounds;
    private Vector3 doorNormal;
    private float currentProgress; // 0 = closed, 1 = open
    private float targetProgress;  // 0 or 1
    private float openTimer;
    private bool isWaitingToClose;
    private bool triggeredWhileInRange;
    private int triggerSideSign;

    private void Awake()
    {
        closedWorldPos = transform.position;
        Vector3 selfCenter = GetVisualCenter(transform);
        closedCenterOffset = selfCenter - closedWorldPos;
        hasClosedBounds = TryGetVisualBounds(transform, out closedBounds);

        Vector3 slideVec = ComputeSlideVector(selfCenter);
        openWorldPos = closedWorldPos + slideVec;

        Vector3 slideDir = new Vector3(slideVec.x, 0f, slideVec.z).normalized;
        doorNormal = slideDir.sqrMagnitude > 0.0001f
            ? new Vector3(-slideDir.z, 0f, slideDir.x)
            : Vector3.right;
    }

    private Vector3 ComputeSlideVector(Vector3 selfCenter)
    {
        if (slideTowardTarget != null)
        {
            Vector3 targetCenter = GetVisualCenter(slideTowardTarget);
            Vector3 delta = new Vector3(targetCenter.x - selfCenter.x, 0f, targetCenter.z - selfCenter.z);
            if (delta.sqrMagnitude > 0.0001f)
            {
                return delta * slideFraction;
            }
        }

        if (autoDetectSlideAxis)
        {
            Vector3 detectedDir = DetectWideHorizontalAxis();
            if (detectedDir.sqrMagnitude > 0.0001f)
            {
                return detectedDir * slideDistance;
            }
        }

        Vector3 dir = new Vector3(worldSlideDirection.x, 0f, worldSlideDirection.z);
        if (dir.sqrMagnitude < 0.0001f)
        {
            dir = Vector3.back;
        }
        return dir.normalized * slideDistance;
    }

    private Vector3 DetectWideHorizontalAxis()
    {
        Vector3 size = Vector3.zero;
        if (TryGetComponent(out Renderer rend))
        {
            size = rend.bounds.size;
        }
        else if (TryGetComponent(out Collider col))
        {
            size = col.bounds.size;
        }

        if (size.x <= 0.0001f && size.z <= 0.0001f)
        {
            return Vector3.zero;
        }

        return size.z >= size.x ? Vector3.back : Vector3.left;
    }

    private void Update()
    {
        if (openOnProximity)
        {
            UpdateProximityTrigger();
        }

        if (isWaitingToClose && Mathf.Approximately(currentProgress, 1f))
        {
            openTimer -= Time.deltaTime;
            if (openTimer <= 0f)
            {
                Close();
            }
        }

        UpdateSlideAnimation();
    }

    public void Open()
    {
        if (Mathf.Approximately(targetProgress, 1f)) return;

        targetProgress = 1f;
        openTimer = autoCloseDelay;
        isWaitingToClose = autoCloseDelay > 0f;
        PlayClip(openClip);
    }

    public void Close()
    {
        if (Mathf.Approximately(targetProgress, 0f)) return;

        targetProgress = 0f;
        isWaitingToClose = false;
        PlayClip(closeClip);
    }

    public void Toggle()
    {
        if (targetProgress > 0.5f) Close();
        else Open();
    }

    private void UpdateProximityTrigger()
    {
        Transform player = FindActivePlayerTransform();
        if (player == null) return;

        // Measure horizontal distance to the closed door's bounds (symmetric on both sides and along full width)
        Vector3 doorCenter = closedWorldPos + closedCenterOffset;
        Vector3 playerFlat = new Vector3(player.position.x, 0f, player.position.z);

        Vector3 referencePoint = doorCenter;
        if (hasClosedBounds)
        {
            Vector3 sample = new Vector3(player.position.x, closedBounds.center.y, player.position.z);
            referencePoint = closedBounds.ClosestPoint(sample);
        }

        Vector3 refFlat = new Vector3(referencePoint.x, 0f, referencePoint.z);
        float distance = Vector3.Distance(refFlat, playerFlat);

        // Track which side of the door the player is on so crossing to the other side can re-trigger cleanly
        Vector3 toPlayer = playerFlat - new Vector3(doorCenter.x, 0f, doorCenter.z);
        float sideDot = Vector3.Dot(toPlayer, doorNormal);
        int currentSideSign = sideDot >= 0f ? 1 : -1;

        if (triggeredWhileInRange && Mathf.Abs(sideDot) > 0.25f && currentSideSign != triggerSideSign && Mathf.Approximately(currentProgress, 0f))
        {
            triggeredWhileInRange = false;
        }

        if (distance <= activationDistance)
        {
            if (!triggeredWhileInRange)
            {
                triggeredWhileInRange = true;
                triggerSideSign = currentSideSign;
                Open();
            }
        }
        else if (distance > activationDistance + 0.4f)
        {
            // Hysteresis prevents immediate re-triggering at the boundary
            triggeredWhileInRange = false;
        }
    }

    private void UpdateSlideAnimation()
    {
        if (Mathf.Approximately(currentProgress, targetProgress)) return;

        float step = slideDuration > 0.001f ? Time.deltaTime / slideDuration : 1f;
        currentProgress = Mathf.MoveTowards(currentProgress, targetProgress, step);

        // Smooth ease-in-out curve for a natural sliding door motion
        float eased = Mathf.SmoothStep(0f, 1f, currentProgress);
        transform.position = Vector3.Lerp(closedWorldPos, openWorldPos, eased);
    }

    private Transform FindActivePlayerTransform()
    {
        var xrOrigin = FindFirstObjectByType<Unity.XR.CoreUtils.XROrigin>();
        if (xrOrigin != null && xrOrigin.gameObject.activeInHierarchy)
        {
            return xrOrigin.Camera != null ? xrOrigin.Camera.transform : xrOrigin.transform;
        }

        GameObject desktopRig = GameObject.Find("DesktopRig");
        if (desktopRig != null && desktopRig.activeInHierarchy)
        {
            CharacterController cc = desktopRig.GetComponentInChildren<CharacterController>();
            if (cc != null) return cc.transform;

            Camera cam = desktopRig.GetComponentInChildren<Camera>();
            if (cam != null) return cam.transform;

            return desktopRig.transform;
        }

        Camera mainCam = Camera.main;
        return mainCam != null ? mainCam.transform : null;
    }

    private bool TryGetVisualBounds(Transform target, out Bounds bounds)
    {
        if (target.TryGetComponent(out Renderer rend))
        {
            bounds = rend.bounds;
            return true;
        }
        if (target.TryGetComponent(out Collider col))
        {
            bounds = col.bounds;
            return true;
        }
        bounds = default;
        return false;
    }

    private Vector3 GetVisualCenter(Transform target)
    {
        if (target.TryGetComponent(out Renderer rend))
        {
            return rend.bounds.center;
        }
        if (target.TryGetComponent(out Collider col))
        {
            return col.bounds.center;
        }
        return target.position;
    }

    private void PlayClip(AudioClip clip)
    {
        if (audioSource == null || clip == null) return;

        float pitch = Mathf.Max(0.1f, audioPitch);
        audioSource.pitch = pitch;

        if (clipStartTime > 0f || clipMaxDuration > 0f)
        {
            audioSource.Stop();
            audioSource.clip = clip;
            audioSource.time = Mathf.Clamp(clipStartTime, 0f, Mathf.Max(0f, clip.length - 0.01f));
            audioSource.volume = Mathf.Clamp01(volumeScale);
            audioSource.Play();

            if (clipMaxDuration > 0f)
            {
                audioSource.SetScheduledEndTime(AudioSettings.dspTime + (clipMaxDuration / pitch));
            }
        }
        else
        {
            audioSource.PlayOneShot(clip, volumeScale);
        }
    }

    private void OnDrawGizmosSelected()
    {
        Vector3 center = Application.isPlaying ? (closedWorldPos + closedCenterOffset) : GetVisualCenter(transform);
        Vector3 end = center + ComputeSlideVector(center);

        Gizmos.color = Color.cyan;
        Gizmos.DrawLine(center, end);
        Gizmos.DrawWireSphere(end, 0.1f);

        Gizmos.color = new Color(0f, 1f, 0f, 0.35f);
        Gizmos.DrawWireSphere(center, activationDistance);
    }
}
