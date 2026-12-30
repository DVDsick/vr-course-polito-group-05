using System.Collections;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Attachment;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Makes any prop (e.g. a parcel "box") physically grabbable, placeable, and tossable in both:
/// - VR: via XRGrabInteractable (VelocityTracking + throwOnDetach)
/// - Desktop: via Interactable (E / Left Click to grab, E / Right Click to place/drop, Left Click / G to toss).
/// </summary>
[DefaultExecutionOrder(1000)]
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(XRGrabInteractable))]
public class GrabbablePhysicsObject : InteractableBase
{
    [Header("Desktop Carry & Placement")]
    [SerializeField] private float maxHoldDistance = 1.6f;
    [SerializeField] private float minHoldDistance = 0.55f;
    [Tooltip("Minimum horizontal distance kept between the player capsule and the held object when pressed against a wall/mesh.")]
    [SerializeField] private float minPlayerClearance = 0.42f;
    [Tooltip("Extra clearance gap between the held object and any obstacle surface.")]
    [SerializeField] private float obstacleMargin = 0.015f;
    [Tooltip("Brief pull-in duration if grabbed from farther than Max Hold Distance (seconds).")]
    [SerializeField] private float pickupSnapDuration = 0.1f;
    [SerializeField] private float placeDistance = 3.2f;
    [SerializeField] private LayerMask placementLayers = ~0;

    [Header("Desktop Toss")]
    [SerializeField] private float tossSpeed = 7.5f;
    [SerializeField] private float tossUpwardBoost = 2.0f;
    [SerializeField] private float tossSpin = 2.5f;
    [SerializeField] private Key placeOrDropKey = Key.E;
    [SerializeField] private Key tossKey = Key.G;

    [Header("Physics & VR")]
    [SerializeField] private float objectMass = 1.5f;
    [SerializeField] private float vrThrowVelocityScale = 1.5f;
    [Tooltip("If enabled, rotates the object on grab (both Desktop and VR) so viewerFacingLocalDirection points toward the player.")]
    [SerializeField] private bool orientFaceTowardViewerOnGrab = false;
    [Tooltip("Local direction on this object that should face the player's eyes when grabbed (e.g. label normal).")]
    [SerializeField] private Vector3 viewerFacingLocalDirection = Vector3.forward;
    [Tooltip("Local up direction of the viewer-facing surface so printed numbers/text stay upright.")]
    [SerializeField] private Vector3 viewerFacingLocalUp = Vector3.up;
    [SerializeField] private AudioClip grabClip;
    [SerializeField] [Range(0f, 1f)] private float grabClipVolume = 0.65f;
    [SerializeField] private AudioClip releaseClip;
    [SerializeField] [Range(0f, 1f)] private float releaseClipVolume = 0.85f;
    [SerializeField] private AudioClip tossClip;
    [SerializeField] private AudioClip impactClip;
    [SerializeField] private float impactSoundCooldown = 1.5f;

    private float lastImpactSoundTime = -10f;

    private Rigidbody rb;
    private XRGrabInteractable xrGrab;
    private Collider[] selfColliders;
    private CharacterController ignoredPlayerController;
    private Camera desktopHoldCamera;
    private Coroutine restoreCollisionCoroutine;

    private bool isHeldDesktop;
    private int holdStartFrame = -1;
    private int lastCameraSyncFrame = -1;
    private float holdElapsed;
    private Vector3 grabStartPos;
    private Quaternion grabStartLocalRotation = Quaternion.identity;
    private Vector3 heldLocalPosition;
    private Quaternion heldLocalRotation;
    private Vector3 cachedBoundsCenterLocal;
    private Transform viewerFacingAttachTransform;
    private Vector3 desktopVisualPosOffset;
    private Quaternion desktopVisualRotOffset = Quaternion.identity;
    private bool useDesktopPoseOverride;
    private Vector3 desktopOverrideLocalPos;
    private Quaternion desktopOverrideLocalRot = Quaternion.identity;
    private float cachedPivotBottomOffset = 0.2f;
    private float cachedBoundsRadius = 0.25f;
    private readonly Collider[] overlapBuffer = new Collider[24];

    public bool IsHeldDesktop => isHeldDesktop;
    public bool IsHeldVR => xrGrab != null && xrGrab.isSelected;
    public bool IsHeld => isHeldDesktop || IsHeldVR;
    public Camera DesktopHoldCamera => desktopHoldCamera;
    public override bool CanInteract => !isHeldDesktop && base.CanInteract;
    protected override bool InvokeInteractOnXRSelect => false;

    public void SetDesktopHoldVisualOffset(Vector3 cameraSpacePosOffset, Quaternion localRotOffset)
    {
        desktopVisualPosOffset = cameraSpacePosOffset;
        desktopVisualRotOffset = localRotOffset;
    }

    public void SetDesktopPoseOverride(bool active, Vector3 cameraLocalPos, Quaternion cameraLocalRot)
    {
        useDesktopPoseOverride = active;
        desktopOverrideLocalPos = cameraLocalPos;
        desktopOverrideLocalRot = cameraLocalRot;
    }

    public void ConfigurePropAudio(AudioClip grab = null, AudioClip release = null, AudioClip toss = null, AudioClip impact = null)
    {
        if (grab != null) grabClip = grab;
        if (release != null) releaseClip = release;
        if (toss != null) tossClip = toss;
        if (impact != null) impactClip = impact;
    }

    /// <summary>
    /// Programmatically picks up this object into Desktop hold (e.g. when spawned directly from a dispenser).
    /// </summary>
    public void PickUpDesktopImmediate()
    {
        if (!isHeldDesktop)
        {
            PickUpDesktop();
        }
    }

    /// <summary>
    /// Programmatically releases this object from Desktop hold (e.g. when snapping into a dedicated slot).
    /// </summary>
    public void ReleaseDesktopHold(bool keepKinematic = false)
    {
        if (!isHeldDesktop) return;

        DropAtCurrentPose(Vector3.zero, Vector3.zero);
        if (keepKinematic && rb != null)
        {
            if (!rb.isKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            rb.isKinematic = true;
            rb.useGravity = false;
        }
    }

    protected override void Awake()
    {
        EnsureConvexColliders();
        ConfigurePhysics();
        base.Awake();
        ConfigureXRGrab();

        // Exclude Player layer from wall/placement raycasts
        int playerLayer = LayerMask.NameToLayer("Player");
        if (playerLayer >= 0 && placementLayers == ~0)
        {
            placementLayers &= ~(1 << playerLayer);
        }
    }

    private void OnEnable()
    {
        CinemachineCore.CameraUpdatedEvent.AddListener(OnCinemachineUpdated);

        if (xrGrab != null)
        {
            xrGrab.selectEntered.AddListener(OnXRGrabbed);
            xrGrab.selectExited.AddListener(OnXRReleased);
        }
    }

    protected override void OnDisable()
    {
        CinemachineCore.CameraUpdatedEvent.RemoveListener(OnCinemachineUpdated);

        if (isHeldDesktop)
        {
            DropAtCurrentPose(Vector3.zero, Vector3.zero);
        }

        if (xrGrab != null)
        {
            xrGrab.selectEntered.RemoveListener(OnXRGrabbed);
            xrGrab.selectExited.RemoveListener(OnXRReleased);
        }

        base.OnDisable();
    }

    private void Update()
    {
        if (!isHeldDesktop) return;

        if (desktopHoldCamera == null || !desktopHoldCamera.gameObject.activeInHierarchy)
        {
            DropAtCurrentPose(Vector3.zero, Vector3.zero);
            return;
        }

        if (Time.frameCount <= holdStartFrame) return;

        // If aiming at a water dispenser tap or tray slot while holding a WaterCup,
        // let them consume E / Left Click so clicking places the cup instead of tossing/dropping it.
        if ((WaterDispenserTap.IsAnyHovered || WaterDispenserSlot.IsAnyHovered) &&
            WaterCup.ActiveDesktopHeldCup != null &&
            WaterCup.ActiveDesktopHeldCup.gameObject == gameObject)
        {
            return;
        }

        // If aiming at a parcel shelf slot or row zone while holding a ParcelData,
        // let them consume E / Left Click so clicking snaps the parcel neatly onto the shelf.
        if ((ParcelShelfSocket.IsAnyHovered || ParcelShelfRowZone.IsAnyHovered) &&
            ParcelData.ActiveDesktopHeldParcel != null &&
            ParcelData.ActiveDesktopHeldParcel.gameObject == gameObject)
        {
            return;
        }

        bool dropOrPlacePressed =
            (Keyboard.current != null && Keyboard.current[placeOrDropKey].wasPressedThisFrame) ||
            (Mouse.current != null && Mouse.current.rightButton.wasPressedThisFrame) ||
            (Gamepad.current != null && (Gamepad.current.buttonEast.wasPressedThisFrame || Gamepad.current.leftTrigger.wasPressedThisFrame));

        bool tossPressed =
            (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame) ||
            (Keyboard.current != null && Keyboard.current[tossKey].wasPressedThisFrame) ||
            (Gamepad.current != null && Gamepad.current.rightTrigger.wasPressedThisFrame);

        if (tossPressed)
        {
            TossDesktop();
        }
        else if (dropOrPlacePressed)
        {
            PlaceOrDropDesktop();
        }
    }

    private void OnCinemachineUpdated(CinemachineBrain brain)
    {
        if (!isHeldDesktop || desktopHoldCamera == null) return;
        if (brain != null && brain.OutputCamera != desktopHoldCamera) return;

        UpdateHeldPose();
    }

    private void LateUpdate()
    {
        if (isHeldDesktop && desktopHoldCamera != null)
        {
            if (lastCameraSyncFrame == Time.frameCount) return;
            UpdateHeldPose();
            return;
        }

        // Sync VR-held object after locomotion providers & XRInteractionSimulator have moved XR Origin this frame
        if (xrGrab != null && xrGrab.isSelected)
        {
            xrGrab.ProcessInteractable(XRInteractionUpdateOrder.UpdatePhase.OnBeforeRender);
        }
    }

    private void UpdateHeldPose()
    {
        lastCameraSyncFrame = Time.frameCount;

        if (useDesktopPoseOverride)
        {
            Transform camTf = desktopHoldCamera.transform;
            Quaternion targetOverrideRot = camTf.rotation * desktopOverrideLocalRot;
            Vector3 targetOverridePos = camTf.TransformPoint(desktopOverrideLocalPos);
            transform.SetPositionAndRotation(targetOverridePos, targetOverrideRot);
            return;
        }

        Quaternion targetRot = desktopHoldCamera.transform.rotation * heldLocalRotation * desktopVisualRotOffset;
        Vector3 targetPos = ComputeSafeHoldPosition(targetRot, out bool tooCloseToCamera);
        if (desktopVisualPosOffset.sqrMagnitude > 0.000001f)
        {
            targetPos += desktopHoldCamera.transform.TransformDirection(desktopVisualPosOffset);
        }

        if (tooCloseToCamera)
        {
            transform.SetPositionAndRotation(targetPos, targetRot);
            DropAtCurrentPose(Vector3.zero, Vector3.zero);
            PlayClip(releaseClip, releaseClipVolume);
            return;
        }

        if (holdElapsed < pickupSnapDuration && pickupSnapDuration > 0.001f)
        {
            holdElapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(holdElapsed / pickupSnapDuration));
            Quaternion lerpedRot = orientFaceTowardViewerOnGrab
                ? desktopHoldCamera.transform.rotation * Quaternion.Slerp(grabStartLocalRotation, heldLocalRotation, t) * desktopVisualRotOffset
                : targetRot;
            Vector3 lerpedPos = Vector3.Lerp(grabStartPos, targetPos, t);
            lerpedPos = ResolveObstaclePenetration(lerpedPos, lerpedRot, out _);
            transform.SetPositionAndRotation(lerpedPos, lerpedRot);
        }
        else
        {
            transform.SetPositionAndRotation(targetPos, targetRot);
        }
    }

    protected override void OnInteract()
    {
        if (!isHeldDesktop)
        {
            PickUpDesktop();
        }
    }

    private void EnsureConvexColliders()
    {
        // Unity requires convex MeshColliders on non-kinematic Rigidbodies
        foreach (MeshCollider mc in GetComponentsInChildren<MeshCollider>(true))
        {
            if (mc != null && !mc.convex)
            {
                mc.convex = true;
            }
        }

        selfColliders = GetComponentsInChildren<Collider>(true);
        if (selfColliders.Length == 0)
        {
            BoxCollider box = gameObject.AddComponent<BoxCollider>();
            selfColliders = new Collider[] { box };
        }

        Bounds b = selfColliders[0].bounds;
        for (int i = 1; i < selfColliders.Length; i++)
        {
            if (selfColliders[i] != null) b.Encapsulate(selfColliders[i].bounds);
        }
        cachedPivotBottomOffset = Mathf.Max(transform.position.y - b.min.y, 0.01f);
        cachedBoundsRadius = Mathf.Max(b.extents.magnitude, 0.1f);
        cachedBoundsCenterLocal = transform.InverseTransformPoint(b.center);
    }

    private void ConfigurePhysics()
    {
        rb = GetComponent<Rigidbody>();
        rb.mass = objectMass;
        rb.isKinematic = false;
        rb.useGravity = true;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
    }

    private void ConfigureXRGrab()
    {
        xrGrab = GetComponent<XRGrabInteractable>();
        xrGrab.movementType = XRBaseInteractable.MovementType.Instantaneous;
        xrGrab.smoothPosition = false;
        xrGrab.smoothRotation = false;
        if (orientFaceTowardViewerOnGrab)
        {
            EnsureViewerFacingAttachTransform();
            xrGrab.useDynamicAttach = false;
            xrGrab.attachTransform = viewerFacingAttachTransform;
        }
        else
        {
            xrGrab.useDynamicAttach = true;
        }
        xrGrab.farAttachMode = InteractableFarAttachMode.Near;
        xrGrab.throwOnDetach = true;
        xrGrab.throwVelocityScale = vrThrowVelocityScale;

        // Register colliders (including any BoxCollider added at runtime in EnsureConvexColliders)
        // with XRGrabInteractable and refresh its XRInteractionManager registration.
        if (selfColliders != null && selfColliders.Length > 0)
        {
            bool addedAny = false;
            for (int i = 0; i < selfColliders.Length; i++)
            {
                Collider col = selfColliders[i];
                if (col != null && !xrGrab.colliders.Contains(col))
                {
                    xrGrab.colliders.Add(col);
                    addedAny = true;
                }
            }

            if (addedAny && xrGrab.enabled)
            {
                xrGrab.enabled = false;
                xrGrab.enabled = true;
            }
        }
    }

    private void PickUpDesktop()
    {
        Camera activeCam = FindActiveDesktopCamera();
        if (activeCam == null) return;

        OnHoverExit();
        desktopHoldCamera = activeCam;
        isHeldDesktop = true;
        holdStartFrame = Time.frameCount;
        holdElapsed = 0f;
        grabStartPos = transform.position;

        Transform camTf = desktopHoldCamera.transform;
        grabStartLocalRotation = Quaternion.Inverse(camTf.rotation) * transform.rotation;
        heldLocalRotation = orientFaceTowardViewerOnGrab
            ? ComputeViewerFacingLocalRotation()
            : grabStartLocalRotation;
        Vector3 localPos = camTf.InverseTransformPoint(transform.position);
        float dist = localPos.magnitude;
        if (dist > maxHoldDistance && dist > 0.001f)
        {
            localPos = localPos * (maxHoldDistance / dist);
        }
        else if (localPos.z < minHoldDistance)
        {
            localPos.z = minHoldDistance;
        }
        heldLocalPosition = localPos;
        // Skip pull-in lerp only if already in comfortable range AND no viewer-facing rotation is needed
        if (!orientFaceTowardViewerOnGrab && dist <= maxHoldDistance && localPos.z >= minHoldDistance)
        {
            holdElapsed = pickupSnapDuration;
        }

        if (xrGrab != null) xrGrab.enabled = false;

        if (!rb.isKinematic)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }
        rb.interpolation = RigidbodyInterpolation.None;
        rb.useGravity = false;
        rb.isKinematic = true;

        SetPlayerCollisionIgnored(true, immediately: true);
        PlayClip(grabClip, grabClipVolume);
    }

    private void PlaceOrDropDesktop()
    {
        if (desktopHoldCamera != null)
        {
            Ray ray = desktopHoldCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            RaycastHit[] hits = Physics.RaycastAll(ray, placeDistance, placementLayers, QueryTriggerInteraction.Ignore);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

            foreach (RaycastHit hit in hits)
            {
                if (IsSelfCollider(hit.collider)) continue;

                // If aiming at a horizontal surface (counter, desk, floor), place neatly on it
                if (Vector3.Dot(hit.normal, Vector3.up) > 0.6f)
                {
                    Vector3 placePos = hit.point + Vector3.up * (cachedPivotBottomOffset + 0.01f);
                    transform.position = ResolveObstaclePenetration(placePos, transform.rotation, out _);
                }
                break;
            }
        }

        DropAtCurrentPose(Vector3.zero, Vector3.zero);
        PlayClip(releaseClip, releaseClipVolume);
    }

    private void TossDesktop()
    {
        Vector3 velocity = desktopHoldCamera != null
            ? desktopHoldCamera.transform.forward * tossSpeed + Vector3.up * tossUpwardBoost
            : Vector3.forward * tossSpeed;

        Vector3 spin = desktopHoldCamera != null
            ? desktopHoldCamera.transform.right * tossSpin
            : Vector3.zero;

        DropAtCurrentPose(velocity, spin);
        PlayClip(tossClip != null ? tossClip : releaseClip, releaseClipVolume);
    }

    private void DropAtCurrentPose(Vector3 releaseVelocity, Vector3 releaseAngularVelocity)
    {
        isHeldDesktop = false;
        desktopHoldCamera = null;
        desktopVisualPosOffset = Vector3.zero;
        desktopVisualRotOffset = Quaternion.identity;
        useDesktopPoseOverride = false;

        if (xrGrab != null) xrGrab.enabled = true;

        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.isKinematic = false;
        rb.useGravity = true;
        rb.linearVelocity = releaseVelocity;
        rb.angularVelocity = releaseAngularVelocity;

        SetPlayerCollisionIgnored(false, immediately: false);
    }

    private void OnXRGrabbed(SelectEnterEventArgs _)
    {
        if (isHeldDesktop)
        {
            isHeldDesktop = false;
            desktopHoldCamera = null;
        }
        if (rb != null)
        {
            rb.interpolation = RigidbodyInterpolation.None;
        }
        SetPlayerCollisionIgnored(true, immediately: true);
        PlayClip(grabClip, grabClipVolume);
    }

    private void OnXRReleased(SelectExitEventArgs _)
    {
        if (rb != null)
        {
            rb.interpolation = RigidbodyInterpolation.Interpolate;
        }
        PlayClip(releaseClip, releaseClipVolume);
        SetPlayerCollisionIgnored(false, immediately: false);
    }

    private Vector3 ComputeSafeHoldPosition(Quaternion targetRot, out bool tooCloseToCamera)
    {
        tooCloseToCamera = false;
        Transform camTf = desktopHoldCamera.transform;
        Vector3 origin = camTf.position;
        Vector3 desiredWorldPos = camTf.TransformPoint(heldLocalPosition);
        Vector3 toDesired = desiredWorldPos - origin;
        float desiredDist = toDesired.magnitude;
        float minCamClearance = cachedBoundsRadius + desktopHoldCamera.nearClipPlane + 0.12f;

        if (desiredDist <= 0.001f)
        {
            return ResolveObstaclePenetration(desiredWorldPos, targetRot, out _);
        }

        Vector3 dir = toDesired / desiredDist;
        float castRadius = Mathf.Clamp(cachedBoundsRadius * 0.55f, 0.08f, 0.25f);
        Vector3 candidatePos = desiredWorldPos;
        bool blockedByObstacle = false;

        RaycastHit[] hits = Physics.SphereCastAll(
            origin,
            castRadius,
            dir,
            desiredDist + obstacleMargin,
            placementLayers,
            QueryTriggerInteraction.Ignore
        );
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        foreach (RaycastHit hit in hits)
        {
            if (IsSelfOrPlayerCollider(hit.collider)) continue;
            if (hit.distance <= 0.0001f) continue;

            float safeDist = Mathf.Clamp(hit.distance - obstacleMargin, 0.05f, desiredDist);
            candidatePos = origin + dir * safeDist;
            blockedByObstacle = true;
            break;
        }

        // Exact collider-vs-collider depenetration so corners/edges never intersect walls or furniture
        candidatePos = ResolveObstaclePenetration(candidatePos, targetRot, out bool penetratedObstacle);
        blockedByObstacle |= penetratedObstacle;

        // Whenever an obstacle pushes the held object too close to the camera or player,
        // push the player's CharacterController back so the object can never enter the camera.
        if (blockedByObstacle && ignoredPlayerController != null && ignoredPlayerController.enabled)
        {
            Vector3 playerPos = ignoredPlayerController.transform.position;
            Vector3 camToObj = candidatePos - origin;
            float camDist = camToObj.magnitude;
            Vector3 flatDelta = new Vector3(candidatePos.x - playerPos.x, 0f, candidatePos.z - playerPos.z);
            float flatDist = flatDelta.magnitude;

            float requiredPlayerClearance = Mathf.Max(
                minPlayerClearance,
                ignoredPlayerController.radius + cachedBoundsRadius * 0.75f
            );

            float pushNeeded = 0f;
            if (camDist < minCamClearance)
            {
                pushNeeded = Mathf.Max(pushNeeded, minCamClearance - camDist);
            }
            if (flatDist < requiredPlayerClearance)
            {
                pushNeeded = Mathf.Max(pushNeeded, requiredPlayerClearance - flatDist);
            }

            if (pushNeeded > 0.001f)
            {
                Vector3 pushBackDir = flatDist > 0.001f
                    ? -flatDelta / flatDist
                    : new Vector3(-camTf.forward.x, 0f, -camTf.forward.z).normalized;

                if (pushBackDir.sqrMagnitude > 0.001f)
                {
                    ignoredPlayerController.Move(pushBackDir * pushNeeded);
                }

                // Re-evaluate against obstacles after moving the player back
                candidatePos = ResolveObstaclePenetration(candidatePos, targetRot, out _);
            }
        }

        // Final safety check: if the player is wedged in a tight corner and the camera is still
        // inside the held object's bounding volume, drop the object cleanly instead of clipping into the camera.
        float finalCamDist = Vector3.Distance(camTf.position, candidatePos);
        if (finalCamDist < cachedBoundsRadius + desktopHoldCamera.nearClipPlane + 0.02f)
        {
            tooCloseToCamera = true;
        }

        return candidatePos;
    }

    private Vector3 ResolveObstaclePenetration(Vector3 position, Quaternion rotation, out bool penetrated)
    {
        penetrated = false;
        if (selfColliders == null || selfColliders.Length == 0) return position;

        Vector3 resolvedPos = position;
        float queryRadius = cachedBoundsRadius + 0.2f;

        for (int iter = 0; iter < 5; iter++)
        {
            int count = Physics.OverlapSphereNonAlloc(
                resolvedPos,
                queryRadius,
                overlapBuffer,
                placementLayers,
                QueryTriggerInteraction.Ignore
            );

            bool movedThisIter = false;
            for (int i = 0; i < count; i++)
            {
                Collider other = overlapBuffer[i];
                if (IsSelfOrPlayerCollider(other)) continue;

                foreach (Collider selfCol in selfColliders)
                {
                    if (selfCol == null || !selfCol.enabled) continue;

                    Vector3 colPos = resolvedPos;
                    Quaternion colRot = rotation;
                    if (selfCol.transform != transform)
                    {
                        Quaternion invRoot = Quaternion.Inverse(transform.rotation);
                        colPos = resolvedPos + rotation * (invRoot * (selfCol.transform.position - transform.position));
                        colRot = rotation * (invRoot * selfCol.transform.rotation);
                    }

                    if (Physics.ComputePenetration(
                        selfCol,
                        colPos,
                        colRot,
                        other,
                        other.transform.position,
                        other.transform.rotation,
                        out Vector3 sepDir,
                        out float sepDist))
                    {
                        if (sepDist > 0.0005f)
                        {
                            resolvedPos += sepDir * (sepDist + obstacleMargin);
                            penetrated = true;
                            movedThisIter = true;
                        }
                    }
                }
            }

            if (!movedThisIter) break;
        }

        return resolvedPos;
    }

    private bool IsSelfOrPlayerCollider(Collider col)
    {
        if (col == null) return true;
        if (ignoredPlayerController != null && col == ignoredPlayerController) return true;
        return IsSelfCollider(col);
    }

    private void SetPlayerCollisionIgnored(bool ignore, bool immediately)
    {
        if (restoreCollisionCoroutine != null)
        {
            StopCoroutine(restoreCollisionCoroutine);
            restoreCollisionCoroutine = null;
        }

        if (ignore)
        {
            ignoredPlayerController = FindActivePlayerController();
            ApplyPlayerCollisionIgnore(ignoredPlayerController, true);
        }
        else if (ignoredPlayerController != null)
        {
            if (immediately || !gameObject.activeInHierarchy)
            {
                ApplyPlayerCollisionIgnore(ignoredPlayerController, false);
                ignoredPlayerController = null;
            }
            else
            {
                restoreCollisionCoroutine = StartCoroutine(RestorePlayerCollisionAfterDelay(0.25f));
            }
        }
    }

    private IEnumerator RestorePlayerCollisionAfterDelay(float delay)
    {
        yield return new WaitForSeconds(delay);
        ApplyPlayerCollisionIgnore(ignoredPlayerController, false);
        ignoredPlayerController = null;
        restoreCollisionCoroutine = null;
    }

    private void ApplyPlayerCollisionIgnore(CharacterController controller, bool ignore)
    {
        if (controller == null || selfColliders == null) return;
        foreach (Collider col in selfColliders)
        {
            if (col != null)
            {
                Physics.IgnoreCollision(col, controller, ignore);
            }
        }
    }

    private bool IsSelfCollider(Collider col)
    {
        if (col == null || selfColliders == null) return false;
        foreach (Collider selfCol in selfColliders)
        {
            if (selfCol == col) return true;
        }
        return false;
    }

    private static Camera FindActiveDesktopCamera()
    {
        DesktopRaycaster raycaster = FindFirstObjectByType<DesktopRaycaster>();
        if (raycaster != null && raycaster.isActiveAndEnabled)
        {
            Camera cam = raycaster.GetComponent<Camera>();
            if (cam != null) return cam;
        }
        return Camera.main;
    }

    private static CharacterController FindActivePlayerController()
    {
        var xrOrigin = FindFirstObjectByType<Unity.XR.CoreUtils.XROrigin>();
        if (xrOrigin != null && xrOrigin.gameObject.activeInHierarchy)
        {
            return xrOrigin.GetComponent<CharacterController>();
        }

        GameObject desktopRig = GameObject.Find("DesktopRig");
        if (desktopRig != null && desktopRig.activeInHierarchy)
        {
            return desktopRig.GetComponentInChildren<CharacterController>();
        }

        return null;
    }

    private Quaternion ComputeViewerFacingLocalRotation()
    {
        Vector3 localOut = viewerFacingLocalDirection.sqrMagnitude > 0.0001f
            ? viewerFacingLocalDirection.normalized
            : Vector3.forward;
        Vector3 localUp = viewerFacingLocalUp.sqrMagnitude > 0.0001f
            ? viewerFacingLocalUp.normalized
            : Vector3.up;

        // Guard against collinear localOut and localUp
        if (Mathf.Abs(Vector3.Dot(localOut, localUp)) > 0.99f)
        {
            localUp = Mathf.Abs(Vector3.Dot(localOut, Vector3.up)) < 0.99f ? Vector3.up : Vector3.back;
        }

        Quaternion labelInLocal = Quaternion.LookRotation(localOut, localUp);
        Quaternion targetInViewerSpace = Quaternion.LookRotation(Vector3.back, Vector3.up);
        return targetInViewerSpace * Quaternion.Inverse(labelInLocal);
    }

    private void EnsureViewerFacingAttachTransform()
    {
        if (viewerFacingAttachTransform == null)
        {
            Transform existing = transform.Find("ViewerFacingAttach");
            if (existing != null)
            {
                viewerFacingAttachTransform = existing;
            }
            else
            {
                var go = new GameObject("ViewerFacingAttach");
                viewerFacingAttachTransform = go.transform;
                viewerFacingAttachTransform.SetParent(transform, false);
            }
        }

        viewerFacingAttachTransform.localPosition = cachedBoundsCenterLocal;
        viewerFacingAttachTransform.localRotation = Quaternion.Inverse(ComputeViewerFacingLocalRotation());
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (isHeldDesktop) return;
        if (Time.time - lastImpactSoundTime < impactSoundCooldown) return;

        float impactSpeed = collision.relativeVelocity.magnitude;
        if (impactSpeed > 1.8f)
        {
            lastImpactSoundTime = Time.time;
            float volume = Mathf.Lerp(0.15f, 1f, Mathf.InverseLerp(1.8f, 6.0f, impactSpeed));
            PlayClip(impactClip, volume);
        }
    }
}
