using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// Interactive rotary handle on the safe door.
/// - While locked: blocks rotation and plays a locked jiggle + LCD feedback.
/// - Once unlocked (door closed): rotating past unlockRotationThreshold opens the safe door.
/// - After the open door is clicked shut (awaiting relock): rotating the handle back to 0 re-locks the safe.
/// Works in VR (grab + twist/drag) and Desktop (E / Left Click).
/// </summary>
public class SafeRotaryHandle : InteractableBase
{
    public enum HandleMode
    {
        Locked,
        ReadyToOpen,
        DoorOpen,
        ReadyToRelock
    }

    [Header("Handle Rotation")]
    [Tooltip("Local axis of the handle shaft (Safe_Rotary_Handle shaft is local Y).")]
    [SerializeField] private Vector3 localShaftAxis = Vector3.up;
    [Tooltip("Handle rotation angle (degrees) required to open or re-lock the safe door.")]
    [SerializeField] private float unlockRotationThreshold = 75f;
    [Tooltip("Maximum handle rotation angle (degrees).")]
    [SerializeField] private float maxHandleAngle = 90f;
    [Tooltip("Speed (deg/s) for desktop auto-turn or spring-back when released before threshold.")]
    [SerializeField] private float autoTurnSpeed = 180f;

    [Header("Locked Feedback")]
    [SerializeField] private float lockedJiggleAngle = 7f;
    [SerializeField] private float lockedJiggleDuration = 0.25f;

    private SafeController controller;
    private Quaternion baseLocalRotation;
    private float currentAngle;
    private HandleMode mode = HandleMode.Locked;

    // VR grab rotation tracking
    private IXRSelectInteractor activeInteractor;
    private float grabStartAngle;
    private Vector3 grabStartDirOnPlane;
    private Quaternion grabStartInteractorRot;

    // Desktop auto-turn & locked jiggle state
    private bool desktopAutoTurning;
    private float jiggleTimer;

    protected override bool InvokeInteractOnXRSelect => false;
    public override bool CanInteract => base.CanInteract && mode != HandleMode.DoorOpen;
    public HandleMode Mode => mode;
    public float CurrentAngle => currentAngle;

    protected override void Awake()
    {
        baseLocalRotation = transform.localRotation;
        base.Awake();

        if (XRInteractable != null)
        {
            XRInteractable.selectEntered.AddListener(HandleXRGrabStart);
            XRInteractable.selectExited.AddListener(HandleXRGrabEnd);
        }
    }

    protected override void OnDestroy()
    {
        if (XRInteractable != null)
        {
            XRInteractable.selectEntered.RemoveListener(HandleXRGrabStart);
            XRInteractable.selectExited.RemoveListener(HandleXRGrabEnd);
        }
        base.OnDestroy();
    }

    public void Configure(SafeController safeController, float thresholdAngle, Vector3 shaftAxis)
    {
        controller = safeController;
        unlockRotationThreshold = Mathf.Clamp(thresholdAngle, 20f, 150f);
        maxHandleAngle = Mathf.Max(maxHandleAngle, unlockRotationThreshold + 15f);
        if (shaftAxis.sqrMagnitude > 0.001f)
        {
            localShaftAxis = shaftAxis.normalized;
        }
    }

    public void SetMode(HandleMode newMode)
    {
        mode = newMode;
        desktopAutoTurning = false;
        activeInteractor = null;

        if (mode == HandleMode.Locked || mode == HandleMode.ReadyToOpen)
        {
            currentAngle = 0f;
            ApplyHandleAngle(0f);
        }
        else if (mode == HandleMode.DoorOpen || mode == HandleMode.ReadyToRelock)
        {
            currentAngle = maxHandleAngle;
            ApplyHandleAngle(maxHandleAngle);
        }

        if (XRInteractable != null)
        {
            XRInteractable.enabled = mode != HandleMode.DoorOpen;
        }

        if (mode == HandleMode.DoorOpen && IsHovered)
        {
            OnHoverExit();
        }
    }

    protected override void OnInteract()
    {
        if (mode == HandleMode.Locked)
        {
            TriggerLockedFeedback();
            return;
        }

        if (mode == HandleMode.ReadyToOpen || mode == HandleMode.ReadyToRelock)
        {
            // Desktop fallback: smoothly rotate the handle to open or re-lock.
            if (!desktopAutoTurning)
            {
                controller?.NotifyHandleTurnStart();
            }
            desktopAutoTurning = true;
        }
    }

    private void HandleXRGrabStart(SelectEnterEventArgs args)
    {
        if (mode == HandleMode.Locked)
        {
            TriggerLockedFeedback();
            return;
        }

        if (mode != HandleMode.ReadyToOpen && mode != HandleMode.ReadyToRelock)
        {
            return;
        }

        activeInteractor = args.interactorObject;
        controller?.NotifyHandleTurnStart();
        grabStartAngle = currentAngle;

        Transform interactorTransform = activeInteractor.GetAttachTransform(XRInteractable);
        grabStartInteractorRot = interactorTransform.rotation;
        grabStartDirOnPlane = ProjectPointToShaftPlane(interactorTransform.position);
    }

    private void HandleXRGrabEnd(SelectExitEventArgs args)
    {
        if (args.interactorObject == activeInteractor)
        {
            activeInteractor = null;
        }
    }

    private void Update()
    {
        if (jiggleTimer > 0f)
        {
            jiggleTimer = Mathf.Max(0f, jiggleTimer - Time.deltaTime);
            float t = 1f - (jiggleTimer / Mathf.Max(0.001f, lockedJiggleDuration));
            float jiggle = Mathf.Sin(t * Mathf.PI * 3f) * lockedJiggleAngle * (1f - t);
            ApplyHandleAngle(jiggle);
            return;
        }

        if (mode == HandleMode.ReadyToOpen)
        {
            UpdateOpenRotation();
        }
        else if (mode == HandleMode.ReadyToRelock)
        {
            UpdateRelockRotation();
        }
    }

    private void UpdateOpenRotation()
    {
        if (activeInteractor != null)
        {
            float delta = ComputeVRGrabDeltaDegrees();
            currentAngle = Mathf.Clamp(grabStartAngle + Mathf.Abs(delta), 0f, maxHandleAngle);
            ApplyHandleAngle(currentAngle);
            CheckOpenThreshold();
        }
        else if (desktopAutoTurning)
        {
            currentAngle = Mathf.MoveTowards(currentAngle, maxHandleAngle, autoTurnSpeed * Time.deltaTime);
            ApplyHandleAngle(currentAngle);
            CheckOpenThreshold();
        }
        else if (currentAngle > 0.01f)
        {
            currentAngle = Mathf.MoveTowards(currentAngle, 0f, autoTurnSpeed * Time.deltaTime);
            ApplyHandleAngle(currentAngle);
        }
    }

    private void UpdateRelockRotation()
    {
        if (activeInteractor != null)
        {
            float delta = ComputeVRGrabDeltaDegrees();
            currentAngle = Mathf.Clamp(grabStartAngle - Mathf.Abs(delta), 0f, maxHandleAngle);
            ApplyHandleAngle(currentAngle);
            CheckRelockThreshold();
        }
        else if (desktopAutoTurning)
        {
            currentAngle = Mathf.MoveTowards(currentAngle, 0f, autoTurnSpeed * Time.deltaTime);
            ApplyHandleAngle(currentAngle);
            CheckRelockThreshold();
        }
        else if (currentAngle < maxHandleAngle - 0.01f)
        {
            // Released before reaching relock threshold -> smoothly spring back to unlatched angle.
            currentAngle = Mathf.MoveTowards(currentAngle, maxHandleAngle, autoTurnSpeed * Time.deltaTime);
            ApplyHandleAngle(currentAngle);
        }
    }

    private float ComputeVRGrabDeltaDegrees()
    {
        Transform interactorTransform = activeInteractor.GetAttachTransform(XRInteractable);
        Vector3 worldAxis = GetWorldShaftAxis();

        Quaternion deltaRot = interactorTransform.rotation * Quaternion.Inverse(grabStartInteractorRot);
        deltaRot.ToAngleAxis(out float twistAngle, out Vector3 twistAxis);
        if (twistAngle > 180f) twistAngle -= 360f;
        float twistContribution = twistAxis.sqrMagnitude > 0.0001f
            ? twistAngle * Vector3.Dot(twistAxis.normalized, worldAxis)
            : 0f;

        Vector3 currentDirOnPlane = ProjectPointToShaftPlane(interactorTransform.position);
        float radialContribution = 0f;
        if (grabStartDirOnPlane.sqrMagnitude > 0.0004f && currentDirOnPlane.sqrMagnitude > 0.0004f)
        {
            radialContribution = Vector3.SignedAngle(grabStartDirOnPlane, currentDirOnPlane, worldAxis);
        }

        return Mathf.Abs(twistContribution) >= Mathf.Abs(radialContribution)
            ? twistContribution
            : radialContribution;
    }

    private void CheckOpenThreshold()
    {
        if (mode != HandleMode.ReadyToOpen || currentAngle < unlockRotationThreshold) return;

        desktopAutoTurning = false;
        activeInteractor = null;
        controller?.OpenDoor();
    }

    private void CheckRelockThreshold()
    {
        float relockAngleLimit = Mathf.Max(0f, maxHandleAngle - unlockRotationThreshold);
        if (mode != HandleMode.ReadyToRelock || currentAngle > relockAngleLimit) return;

        desktopAutoTurning = false;
        activeInteractor = null;
        controller?.CompleteRelock();
    }

    private void TriggerLockedFeedback()
    {
        jiggleTimer = lockedJiggleDuration;
        controller?.NotifyHandleLockedAttempt();
    }

    private Vector3 GetWorldShaftAxis()
    {
        return transform.parent != null
            ? transform.parent.TransformDirection(baseLocalRotation * localShaftAxis).normalized
            : transform.TransformDirection(localShaftAxis).normalized;
    }

    private Vector3 ProjectPointToShaftPlane(Vector3 worldPoint)
    {
        Vector3 worldAxis = GetWorldShaftAxis();
        Vector3 offset = worldPoint - transform.position;
        return Vector3.ProjectOnPlane(offset, worldAxis);
    }

    private void ApplyHandleAngle(float angleDegrees)
    {
        transform.localRotation = baseLocalRotation * Quaternion.AngleAxis(angleDegrees, localShaftAxis);
    }
}
