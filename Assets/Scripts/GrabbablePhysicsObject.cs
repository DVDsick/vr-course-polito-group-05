using System.Collections;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Makes any prop (e.g. a parcel "box") physically grabbable, placeable, and tossable in both:
/// - VR: via XRGrabInteractable (VelocityTracking + throwOnDetach)
/// - Desktop: via IInteractable (E / Left Click to grab, E / Right Click to place/drop, Left Click / G to toss).
/// </summary>
[DefaultExecutionOrder(1000)]
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(XRGrabInteractable))]
public class GrabbablePhysicsObject : InteractableBase
{
    [Header("Desktop Carry & Placement")]
    [SerializeField] private float maxHoldDistance = 1.6f;
    [SerializeField] private float minHoldDistance = 0.55f;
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
    [SerializeField] private AudioClip releaseClip;
    [SerializeField] private AudioClip impactClip;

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
    private Vector3 heldLocalPosition;
    private Quaternion heldLocalRotation;
    private float cachedPivotBottomOffset = 0.2f;

    public override bool CanInteract => !isHeldDesktop && base.CanInteract;
    protected override bool InvokeInteractOnXRSelect => false;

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

        bool dropOrPlacePressed =
            (Keyboard.current != null && Keyboard.current[placeOrDropKey].wasPressedThisFrame) ||
            (Mouse.current != null && Mouse.current.rightButton.wasPressedThisFrame);

        bool tossPressed =
            (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame) ||
            (Keyboard.current != null && Keyboard.current[tossKey].wasPressedThisFrame);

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
        if (!isHeldDesktop || desktopHoldCamera == null) return;
        if (lastCameraSyncFrame == Time.frameCount) return;

        UpdateHeldPose();
    }

    private void UpdateHeldPose()
    {
        lastCameraSyncFrame = Time.frameCount;

        Vector3 targetPos = ComputeSafeHoldPosition();
        Quaternion targetRot = desktopHoldCamera.transform.rotation * heldLocalRotation;

        if (holdElapsed < pickupSnapDuration && pickupSnapDuration > 0.001f)
        {
            holdElapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(holdElapsed / pickupSnapDuration));
            transform.SetPositionAndRotation(Vector3.Lerp(grabStartPos, targetPos, t), targetRot);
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
        xrGrab.movementType = XRBaseInteractable.MovementType.VelocityTracking;
        xrGrab.useDynamicAttach = true;
        xrGrab.throwOnDetach = true;
        xrGrab.throwVelocityScale = vrThrowVelocityScale;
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
        heldLocalRotation = Quaternion.Inverse(camTf.rotation) * transform.rotation;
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
        // Skip pull-in lerp if the object is already within comfortable hold range
        if (dist <= maxHoldDistance && localPos.z >= minHoldDistance)
        {
            holdElapsed = pickupSnapDuration;
        }

        if (xrGrab != null) xrGrab.enabled = false;

        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.interpolation = RigidbodyInterpolation.None;
        rb.useGravity = false;
        rb.isKinematic = true;

        SetPlayerCollisionIgnored(true, immediately: true);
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
                    transform.position = hit.point + Vector3.up * (cachedPivotBottomOffset + 0.01f);
                }
                break;
            }
        }

        DropAtCurrentPose(Vector3.zero, Vector3.zero);
        PlayClip(releaseClip);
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
        PlayClip(releaseClip);
    }

    private void DropAtCurrentPose(Vector3 releaseVelocity, Vector3 releaseAngularVelocity)
    {
        isHeldDesktop = false;
        desktopHoldCamera = null;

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
        SetPlayerCollisionIgnored(true, immediately: true);
    }

    private void OnXRReleased(SelectExitEventArgs _)
    {
        PlayClip(releaseClip);
        SetPlayerCollisionIgnored(false, immediately: false);
    }

    private Vector3 ComputeSafeHoldPosition()
    {
        Transform camTf = desktopHoldCamera.transform;
        Vector3 origin = camTf.position;
        Vector3 desiredWorldPos = camTf.TransformPoint(heldLocalPosition);
        Vector3 toDesired = desiredWorldPos - origin;
        float desiredDist = toDesired.magnitude;

        if (desiredDist <= 0.001f) return desiredWorldPos;

        Vector3 dir = toDesired / desiredDist;
        RaycastHit[] hits = Physics.RaycastAll(
            origin,
            dir,
            desiredDist + 0.15f,
            placementLayers,
            QueryTriggerInteraction.Ignore
        );
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        foreach (RaycastHit hit in hits)
        {
            if (IsSelfCollider(hit.collider)) continue;
            float safeDist = Mathf.Clamp(hit.distance - 0.25f, minHoldDistance, desiredDist);
            return origin + dir * safeDist;
        }

        return desiredWorldPos;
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

    private void OnCollisionEnter(Collision collision)
    {
        if (!isHeldDesktop && collision.relativeVelocity.magnitude > 1.2f)
        {
            PlayClip(impactClip);
        }
    }
}
