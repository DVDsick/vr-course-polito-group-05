using UnityEngine;
using UnityEngine.InputSystem;

public class ChairSeat : InteractableBase
{
    [Header("Seat Placement")]
    [Tooltip("Optional child Transform marking exact seat position & forward direction. Defaults to this object.")]
    [SerializeField] private Transform seatAnchor;
    [SerializeField] private Vector3 seatOffset = new Vector3(0f, 0.02f, 0f);
    [Tooltip("Extra Y-axis rotation (e.g. 180) if the chair model faces backwards.")]
    [SerializeField] private float facingYawOffset = 0f;
    [Tooltip("Target Desktop eye height above the floor while seated (in meters), independent of PlayerCapsule scale.")]
    [SerializeField] private float desktopSeatedEyeHeight = 1.08f;
    [Tooltip("Maximum left/right head rotation in degrees while seated in Desktop mode.")]
    [SerializeField] private float maxSeatedHeadYaw = 90f;
    [Tooltip("Optional Y-offset for VR CameraFloorOffsetObject (keep 0 if user physically sits).")]
    [SerializeField] private float vrSeatedEyeDrop = 0f;

    [Header("Standing Up")]
    [SerializeField] private bool allowStandUpWithMoveOrJump = true;
    [SerializeField] private Vector3 standUpOffset = new Vector3(0f, 0f, 0.7f);
    [Tooltip("Optional XR InputAction (e.g. primary button / thumbstick click) to stand up in VR.")]
    [SerializeField] private InputActionReference vrStandUpAction;
    [SerializeField] private float exitCheckRadius = 0.25f;
    [SerializeField] private LayerMask obstacleLayers = ~0;

    [Header("Chair Audio")]
    [SerializeField] private AudioClip sitClip;
    [SerializeField] private AudioClip standUpClip;

    private static ChairSeat activeSeat;
    private Transform seatedRig;
    private Unity.XR.CoreUtils.XROrigin seatedXROrigin;
    private CharacterController seatedController;
    private Collider[] chairColliders;
    private Transform loweredCameraTarget;
    private StarterAssets.FirstPersonController seatedFps;
    private Vector3 originalCameraLocalPos;
    private Vector3 previousPosition;
    private Quaternion previousRotation;
    private int sitStartFrame = -1;

    protected override void Awake()
    {
        base.Awake();

        if (seatAnchor == null)
        {
            seatAnchor = transform;
        }

        chairColliders = GetComponentsInChildren<Collider>();
    }

    private void OnEnable()
    {
        if (vrStandUpAction != null && vrStandUpAction.action != null)
        {
            vrStandUpAction.action.Enable();
        }
    }

    private void Update()
    {
        if (activeSeat != this) return;

        // If the rig was deactivated (e.g. RigSwitcher toggled VR <-> Desktop while seated), clean up safely.
        if (seatedRig == null || !seatedRig.gameObject.activeInHierarchy)
        {
            ClearSeatState();
            return;
        }

        if (!allowStandUpWithMoveOrJump) return;

        bool keyboardStand = Keyboard.current != null &&
            (Keyboard.current.spaceKey.wasPressedThisFrame ||
             Keyboard.current.wKey.wasPressedThisFrame ||
             Keyboard.current.aKey.wasPressedThisFrame ||
             Keyboard.current.sKey.wasPressedThisFrame ||
             Keyboard.current.dKey.wasPressedThisFrame ||
             Keyboard.current.iKey.wasPressedThisFrame ||
             Keyboard.current.jKey.wasPressedThisFrame ||
             Keyboard.current.kKey.wasPressedThisFrame ||
             Keyboard.current.lKey.wasPressedThisFrame);

        bool vrButtonStand = vrStandUpAction != null &&
                             vrStandUpAction.action != null &&
                             vrStandUpAction.action.WasPressedThisFrame();

        bool gamepadStand = Time.frameCount > sitStartFrame && Gamepad.current != null &&
            (Gamepad.current.buttonSouth.wasPressedThisFrame ||
             Gamepad.current.buttonEast.wasPressedThisFrame ||
             Gamepad.current.leftStick.ReadValue().sqrMagnitude > 0.25f);

        if (keyboardStand || vrButtonStand || gamepadStand)
        {
            StandUp();
        }
    }

    protected override void OnInteract()
    {
        Sit();
    }

    public void Sit()
    {
        // If already sitting on this chair, toggle back to standing
        if (activeSeat == this)
        {
            StandUp();
            return;
        }

        // If sitting on another chair, release it first
        if (activeSeat != null)
        {
            activeSeat.ClearSeatState();
        }

        Transform rig = FindActivePlayerRig(out Unity.XR.CoreUtils.XROrigin xrOrigin);
        if (rig == null) return;

        previousPosition = rig.position;
        previousRotation = rig.rotation;
        seatedRig = rig;
        seatedXROrigin = xrOrigin;
        seatedController = rig.GetComponent<CharacterController>();
        activeSeat = this;
        sitStartFrame = Time.frameCount;

        SetChairCollisionIgnored(seatedController, true);
        ApplySeatedHeight(rig, xrOrigin);

        Quaternion targetRot = GetSeatYawRotation();
        Vector3 basePos = GetSeatBasePosition();
        Vector3 targetPos = basePos + targetRot * new Vector3(seatOffset.x, 0f, seatOffset.z);
        targetPos.y = GetFloorHeightUnderChair(targetPos, basePos.y) + Mathf.Min(seatOffset.y, 0.05f);

        TeleportRig(rig, xrOrigin, targetPos, targetRot);
        PlayClip(sitClip);
    }

    public void StandUp()
    {
        if (seatedRig != null && seatedRig.gameObject.activeInHierarchy)
        {
            Vector3 exitPos = FindSafeExitPosition();
            TeleportRig(seatedRig, seatedXROrigin, exitPos, previousRotation);
            PlayClip(standUpClip);
        }
        ClearSeatState();
    }

    private Vector3 FindSafeExitPosition()
    {
        Vector3 basePos = GetSeatBasePosition();
        Quaternion yawRot = GetSeatYawRotation();

        // Try configured exit (front), then back, right, left, and finally previous standing position.
        Vector3[] candidates =
        {
            basePos + yawRot * standUpOffset,
            basePos + yawRot * new Vector3(-standUpOffset.x, standUpOffset.y, -standUpOffset.z),
            basePos + yawRot * new Vector3(0.75f, standUpOffset.y, 0f),
            basePos + yawRot * new Vector3(-0.75f, standUpOffset.y, 0f),
            previousPosition
        };

        foreach (Vector3 candidate in candidates)
        {
            if (IsExitPositionClear(candidate))
            {
                return candidate;
            }
        }

        return candidates[0];
    }

    private bool IsExitPositionClear(Vector3 footPosition)
    {
        Vector3 checkCenter = footPosition + Vector3.up * (exitCheckRadius + 0.3f);
        Collider[] hits = Physics.OverlapSphere(checkCenter, exitCheckRadius, obstacleLayers, QueryTriggerInteraction.Ignore);

        foreach (Collider hit in hits)
        {
            if (hit == null || hit == seatedController) continue;
            if (IsChairCollider(hit)) continue;
            return false;
        }

        return true;
    }

    private bool IsChairCollider(Collider col)
    {
        if (chairColliders == null) return false;
        foreach (Collider chairCol in chairColliders)
        {
            if (chairCol == col) return true;
        }
        return false;
    }

    private Vector3 GetSeatBasePosition()
    {
        // If a custom seatAnchor child is assigned, use its exact world position.
        if (seatAnchor != transform)
        {
            return seatAnchor.position;
        }

        // Center horizontally on the chair's Collider bounds so off-center pivots or FBX scales still work.
        if (TryGetComponent(out Collider col))
        {
            return new Vector3(col.bounds.center.x, col.bounds.min.y, col.bounds.center.z);
        }

        return transform.position;
    }

    private float GetFloorHeightUnderChair(Vector3 xzPosition, float fallbackY)
    {
        Vector3 rayOrigin = new Vector3(xzPosition.x, fallbackY + 0.6f, xzPosition.z);
        RaycastHit[] hits = Physics.RaycastAll(rayOrigin, Vector3.down, 2.0f, obstacleLayers, QueryTriggerInteraction.Ignore);

        float bestY = float.NegativeInfinity;
        foreach (RaycastHit hit in hits)
        {
            if (hit.collider == null || hit.collider == seatedController || IsChairCollider(hit.collider))
            {
                continue;
            }

            if (hit.point.y > bestY)
            {
                bestY = hit.point.y;
            }
        }

        return bestY > float.NegativeInfinity ? bestY : fallbackY;
    }

    private Quaternion GetSeatYawRotation()
    {
        float effectiveYawOffset = facingYawOffset;
        if (Mathf.Approximately(effectiveYawOffset, 0f) && IsReversedChairModel())
        {
            effectiveYawOffset = 180f;
        }

        return Quaternion.Euler(0f, seatAnchor.eulerAngles.y + effectiveYawOffset, 0f);
    }

    private bool IsReversedChairModel()
    {
        string objName = gameObject.name;
        return objName.IndexOf("Sedia_Op", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
               objName.IndexOf("Sedia_capo", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
               objName.IndexOf("Sedica_capo", System.StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void ClearSeatState()
    {
        RestoreSeatedHeight();
        SetChairCollisionIgnored(seatedController, false);

        seatedController = null;
        seatedXROrigin = null;
        seatedRig = null;
        if (activeSeat == this) activeSeat = null;
    }

    protected override void OnDestroy()
    {
        base.OnDestroy();

        if (activeSeat == this)
        {
            ClearSeatState();
        }
    }

    private void SetChairCollisionIgnored(CharacterController controller, bool ignore)
    {
        if (controller == null || chairColliders == null) return;

        foreach (Collider col in chairColliders)
        {
            if (col != null)
            {
                Physics.IgnoreCollision(controller, col, ignore);
            }
        }
    }

    private void ApplySeatedHeight(Transform rig, Unity.XR.CoreUtils.XROrigin xrOrigin)
    {
        RestoreSeatedHeight();

        // Desktop FPS rig: set CinemachineCameraTarget (PlayerCameraRoot) to a realistic seated eye height above the floor
        if (rig.TryGetComponent(out StarterAssets.FirstPersonController fps) && fps.CinemachineCameraTarget != null)
        {
            seatedFps = fps;
            loweredCameraTarget = fps.CinemachineCameraTarget.transform;
            originalCameraLocalPos = loweredCameraTarget.localPosition;

            float scaleY = Mathf.Max(Mathf.Abs(rig.lossyScale.y), 0.01f);
            float targetLocalY = Mathf.Min(originalCameraLocalPos.y, desktopSeatedEyeHeight / scaleY);
            loweredCameraTarget.localPosition = new Vector3(originalCameraLocalPos.x, targetLocalY, originalCameraLocalPos.z);
            fps.SetSeatedYawLimit(true, maxSeatedHeadYaw);
            fps.ResetCameraPitch(0f);
            return;
        }

        // VR rig: optionally lower CameraFloorOffsetObject
        if (xrOrigin != null && xrOrigin.CameraFloorOffsetObject != null && Mathf.Abs(vrSeatedEyeDrop) > 0.001f)
        {
            loweredCameraTarget = xrOrigin.CameraFloorOffsetObject.transform;
            originalCameraLocalPos = loweredCameraTarget.localPosition;
            loweredCameraTarget.localPosition = originalCameraLocalPos - new Vector3(0f, vrSeatedEyeDrop, 0f);
            loweredCameraTarget.localRotation = Quaternion.identity;
        }
    }

    private void RestoreSeatedHeight()
    {
        if (seatedFps != null)
        {
            seatedFps.SetSeatedYawLimit(false);
            seatedFps = null;
        }

        if (loweredCameraTarget != null)
        {
            loweredCameraTarget.localPosition = originalCameraLocalPos;
            loweredCameraTarget = null;
        }
    }

    private Transform FindActivePlayerRig(out Unity.XR.CoreUtils.XROrigin activeXROrigin)
    {
        activeXROrigin = null;

        // Finds whichever rig is currently active in the scene
        var xrOrigin = FindFirstObjectByType<Unity.XR.CoreUtils.XROrigin>();
        if (xrOrigin != null && xrOrigin.gameObject.activeInHierarchy)
        {
            activeXROrigin = xrOrigin;
            return xrOrigin.transform;
        }

        GameObject desktopRig = GameObject.Find("DesktopRig");
        if (desktopRig != null && desktopRig.activeInHierarchy)
        {
            // Move PlayerCapsule if it holds the CharacterController, otherwise DesktopRig
            CharacterController cc = desktopRig.GetComponentInChildren<CharacterController>();
            return cc != null ? cc.transform : desktopRig.transform;
        }

        return null;
    }

    private void TeleportRig(Transform rig, Unity.XR.CoreUtils.XROrigin xrOrigin, Vector3 position, Quaternion rotation)
    {
        // Disable CharacterController briefly so Unity doesn't block or revert the position change
        CharacterController cc = rig.GetComponent<CharacterController>();
        if (cc != null) cc.enabled = false;

        if (xrOrigin != null)
        {
            // Center the VR headset horizontally over the target position and align forward yaw
            Vector3 cameraWorldPos = xrOrigin.Camera != null
                ? new Vector3(position.x, xrOrigin.Camera.transform.position.y, position.z)
                : position;
            xrOrigin.MatchOriginUpCameraForward(Vector3.up, rotation * Vector3.forward);
            xrOrigin.MoveCameraToWorldLocation(cameraWorldPos);
            rig.position = new Vector3(rig.position.x, position.y, rig.position.z);
        }
        else
        {
            rig.SetPositionAndRotation(position, rotation);
        }

        if (cc != null) cc.enabled = true;
        Physics.SyncTransforms();
    }
}