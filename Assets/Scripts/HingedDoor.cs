using UnityEngine;

/// <summary>
/// Smoothly opens and closes a hinged door around a vertical hinge axis.
/// Intended to be triggered only by DoorHandle(s) (via SharedInteractable / XRSimpleInteractable)
/// so clicking the door panel itself does nothing.
/// </summary>
public class HingedDoor : MonoBehaviour
{
    [Header("Hinge Settings")]
    [Tooltip("Optional hinge pivot Transform. Defaults to this door's Transform.")]
    [SerializeField] private Transform hingePivot;
    [Tooltip("Target yaw angle in degrees when open (e.g. 90 or -90).")]
    [SerializeField] private float openAngle = 90f;
    [Tooltip("Seconds to complete the open/close rotation.")]
    [SerializeField] private float swingDuration = 0.8f;

    [Header("Optional Auto-Close")]
    [Tooltip("Set > 0 to automatically close after this many seconds (0 = stay open until handle is used again).")]
    [SerializeField] private float autoCloseDelay = 0f;

    [Header("Optional Audio")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip openClip;
    [SerializeField] private AudioClip closeClip;

    private Vector3 hingeWorldPos;
    private Vector3 closedOffsetFromHinge;
    private Quaternion closedWorldRot;
    private float currentProgress; // 0 = closed, 1 = open
    private float targetProgress;  // 0 or 1
    private float openTimer;
    private bool isWaitingToClose;

    public bool IsOpen => targetProgress > 0.5f;

    private void Awake()
    {
        Transform pivot = hingePivot != null ? hingePivot : transform;
        hingeWorldPos = pivot.position;
        closedWorldRot = transform.rotation;
        closedOffsetFromHinge = transform.position - hingeWorldPos;
    }

    private void Update()
    {
        if (isWaitingToClose && Mathf.Approximately(currentProgress, 1f))
        {
            openTimer -= Time.deltaTime;
            if (openTimer <= 0f)
            {
                Close();
            }
        }

        if (Mathf.Approximately(currentProgress, targetProgress)) return;

        float step = swingDuration > 0.001f ? Time.deltaTime / swingDuration : 1f;
        currentProgress = Mathf.MoveTowards(currentProgress, targetProgress, step);

        float eased = Mathf.SmoothStep(0f, 1f, currentProgress);
        Quaternion swingRot = Quaternion.AngleAxis(openAngle * eased, Vector3.up);

        transform.SetPositionAndRotation(
            hingeWorldPos + swingRot * closedOffsetFromHinge,
            swingRot * closedWorldRot
        );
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
        if (IsOpen) Close();
        else Open();
    }

    private void PlayClip(AudioClip clip)
    {
        if (audioSource != null && clip != null)
        {
            audioSource.PlayOneShot(clip);
        }
    }

    private void OnDrawGizmosSelected()
    {
        Transform pivot = hingePivot != null ? hingePivot : transform;
        Gizmos.color = Color.yellow;
        Gizmos.DrawSphere(pivot.position, 0.05f);
        Gizmos.DrawLine(pivot.position, pivot.position + Vector3.up * 2f);
    }
}
