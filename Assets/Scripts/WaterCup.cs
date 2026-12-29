using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Interactive disposable water cup spawned from the side dispenser of water_dispenser.
/// - Dynamic gravity-tilted liquid surface with slosh (VR & Desktop)
/// - Mixes cold and hot water: steam intensity scales with hotRatio
/// - Snaps neatly onto Cold/Hot drip-tray slots (Desktop click on slot, or VR release near slot)
/// - Also fillable while held directly in hand under a tap in VR
/// - Drinkable via F (Desktop 2-phase arc) or bringing to mouth (VR)
/// </summary>
public class WaterCup : MonoBehaviour
{
    public static readonly List<WaterCup> ActiveCups = new List<WaterCup>();
    public static WaterCup ActiveDesktopHeldCup { get; private set; }
    public static bool IsAnyHeldDesktop => ActiveDesktopHeldCup != null;

    [Header("Fill & Liquid")]
    [SerializeField] private Transform liquidTransform;
    [Range(0f, 1f)]
    [SerializeField] private float fillAmount = 0f;
    [Range(0f, 1f)]
    [SerializeField] private float hotRatio = 0f;

    [Header("Drinking")]
    [SerializeField] private Key desktopDrinkKey = Key.F;
    [SerializeField] private float fullDrinkDuration = 2.0f;
    [SerializeField] private float tapSipAmount = 0.34f;
    [SerializeField] private float vrDrinkDistance = 0.28f;

    [Header("Desktop Hold & 2-Phase Drink Arc (Camera Space)")]
    [SerializeField] private Vector3 desktopHoldLocalPos = new Vector3(0.20f, -0.17f, 0.44f);
    [SerializeField] private Vector3 desktopLiftLocalPos = new Vector3(0.03f, -0.10f, 0.33f);
    [SerializeField] private Vector3 desktopDrinkLocalPos = new Vector3(0.00f, -0.065f, 0.28f);
    [SerializeField] private float desktopDrinkTiltDegrees = 58f;
    [SerializeField] private float pickupTransitionDuration = 0.22f;
    [SerializeField] private float drinkArcSpeed = 3.2f;

    [Header("Slot Snap")]
    [SerializeField] private float slotSnapDuration = 0.16f;

    [Header("Liquid Surface Physics")]
    [SerializeField] private float liquidLevelSpeed = 12f;
    [SerializeField] private float maxSurfaceTiltDegrees = 52f;

    [Header("Hot Water Steam Rates")]
    [SerializeField] private float maxRestingSteamRate = 4.0f;
    [SerializeField] private float maxHeldSteamRate = 1.6f;

    [Header("Audio")]
    [SerializeField] private AudioSource cupAudioSource;
    [SerializeField] private AudioClip drinkClip;
    [SerializeField] private AudioClip dropImpactClip;

    private const int LiquidSegments = 24;

    private GrabbablePhysicsObject grabbable;
    private XRGrabInteractable xrGrab;
    private Rigidbody rb;
    private ParticleSystem cupSteam;
    private Mesh dynamicLiquidMesh;
    private Vector3[] meshVerts;
    private Vector3[] meshNormals;
    private int[] meshTris;

    // Measured in WaterDispenser_CupLiquid local space (water_dispenser.fbx)
    private float liquidBotRadius = 0.000210f;
    private float liquidTopRadius = 0.000272f;
    private float liquidFullHeight = 0.000704f;
    private float liquidMaxRimHeight = 0.000830f;

    private Vector3 smoothedLocalUp = Vector3.forward; // local +Z is UP in water_dispenser.fbx
    private WaterDispenserSlot currentSlot;
    private bool isSnappingToSlot;
    private float snapElapsed;
    private Vector3 snapStartPos;
    private Quaternion snapStartRot;
    private Vector3 snapTargetPos;
    private Quaternion snapTargetRot;

    private bool wasHeldVR;
    private bool wasHeldDesktopLastFrame;
    private float drinkArcProgress;
    private float pickupTransitionElapsed;
    private Vector3 pickupStartWorldPos;
    private Quaternion pickupStartWorldRot = Quaternion.identity;
    private float sipTargetFill = -1f;
    private float nextDrinkSfxTime;
    private bool isActivelyDrinking;
    private CupSpillEffect spillEffect;

    private Action<WaterCup> onVRReleasedCallback;

    public float FillAmount => fillAmount;
    public float HotRatio => hotRatio;
    public bool IsFull => fillAmount >= 0.995f;
    public bool IsHeld => grabbable != null && grabbable.IsHeld;
    public bool IsHeldDesktop => grabbable != null && grabbable.IsHeldDesktop;
    public bool IsHeldVR => grabbable != null && grabbable.IsHeldVR;
    public WaterDispenserSlot CurrentSlot => currentSlot;
    public GrabbablePhysicsObject Grabbable => grabbable;
    public XRGrabInteractable XRGrab => xrGrab;

    /// <summary>
    /// World Y of the current liquid surface inside the cup (or cup floor if empty).
    /// </summary>
    public float CurrentLiquidSurfaceWorldY
    {
        get
        {
            if (liquidTransform != null)
            {
                float localZ = Mathf.Lerp(0.00002f, liquidFullHeight, fillAmount);
                return liquidTransform.TransformPoint(new Vector3(0f, 0f, localZ)).y;
            }
            return transform.position.y + Mathf.Lerp(0.008f, 0.10f, fillAmount);
        }
    }

    /// <summary>
    /// World position of the cup's top rim center (used for overflow splashes and in-hand fill detection).
    /// </summary>
    public Vector3 RimCenterWorld
    {
        get
        {
            if (TryGetComponent(out MeshFilter mf) && mf.sharedMesh != null)
            {
                Bounds b = mf.sharedMesh.bounds;
                return transform.TransformPoint(new Vector3(b.center.x, b.center.y, b.max.z));
            }
            return transform.position + transform.forward * 0.12f;
        }
    }

    public void Initialize(
        ParticleSystem steamParticles,
        AudioClip sipAudioClip,
        AudioClip cupDropImpactClip,
        AudioClip splashAudioClip,
        AudioMixerGroup sfxMixerGroup,
        Action<WaterCup> onVRReleased)
    {
        cupSteam = steamParticles;
        drinkClip = sipAudioClip;
        dropImpactClip = cupDropImpactClip;
        onVRReleasedCallback = onVRReleased;

        if (liquidTransform == null)
        {
            liquidTransform = transform.Find("WaterDispenser_CupLiquid");
        }

        SetupDynamicLiquidMesh();

        if (cupAudioSource == null)
        {
            cupAudioSource = gameObject.AddComponent<AudioSource>();
            cupAudioSource.playOnAwake = false;
            cupAudioSource.spatialBlend = 1f;
            cupAudioSource.spatialize = true;
            cupAudioSource.minDistance = 0.5f;
            cupAudioSource.maxDistance = 6f;
            if (sfxMixerGroup != null)
            {
                cupAudioSource.outputAudioMixerGroup = sfxMixerGroup;
            }
        }

        if (GetComponent<Collider>() == null)
        {
            BoxCollider bc = gameObject.AddComponent<BoxCollider>();
            if (TryGetComponent(out MeshFilter mf) && mf.sharedMesh != null)
            {
                Vector3 sz = mf.sharedMesh.bounds.size;
                bc.center = mf.sharedMesh.bounds.center;
                bc.size = new Vector3(sz.x * 1.35f, sz.y * 1.35f, sz.z * 1.15f);
            }
            else
            {
                bc.center = new Vector3(0f, 0f, 0.00044f);
                bc.size = new Vector3(0.00095f, 0.00095f, 0.00105f);
            }
        }

        grabbable = GetComponent<GrabbablePhysicsObject>();
        if (grabbable == null)
        {
            grabbable = gameObject.AddComponent<GrabbablePhysicsObject>();
        }
        if (cupAudioSource != null)
        {
            grabbable.ConfigureAudio(cupAudioSource);
        }
        if (dropImpactClip != null)
        {
            grabbable.ConfigurePropAudio(grab: dropImpactClip, release: dropImpactClip, impact: dropImpactClip);
        }

        rb = GetComponent<Rigidbody>();
        xrGrab = GetComponent<XRGrabInteractable>();

        spillEffect = GetComponent<CupSpillEffect>();
        if (spillEffect == null) spillEffect = gameObject.AddComponent<CupSpillEffect>();
        spillEffect.Initialize(
            fillGetter: () => fillAmount,
            fillSetter: next => SetFillAmount(next, hotRatio),
            drinkingCheck: () => isActivelyDrinking || drinkArcProgress > 0.1f,
            desktopHeldCheck: () => IsHeldDesktop,
            liquidTransform: liquidTransform,
            fallbackColor: new Color(0.313f, 0.774f, 0.982f, 0.85f),
            cupAudio: cupAudioSource,
            splashAudioClip: splashAudioClip);

        SetFillAmount(0f, 0f);
    }

    private void OnEnable()
    {
        if (!ActiveCups.Contains(this)) ActiveCups.Add(this);
    }

    private void OnDisable()
    {
        ActiveCups.Remove(this);
        if (ActiveDesktopHeldCup == this) ActiveDesktopHeldCup = null;
        DetachFromSlot();
    }

    private void OnDestroy()
    {
        ActiveCups.Remove(this);
        if (ActiveDesktopHeldCup == this) ActiveDesktopHeldCup = null;
        DetachFromSlot();
        if (dynamicLiquidMesh != null) Destroy(dynamicLiquidMesh);
    }

    /// <summary>
    /// Adds water to the cup, mixing hot/cold temperature proportionally.
    /// Returns true if the cup is already full and overflowing.
    /// </summary>
    public bool AddWater(float deltaFill, bool isHot)
    {
        if (deltaFill <= 0f) return IsFull;

        bool overflowing = fillAmount >= 0.995f;
        float prevFill = fillAmount;
        float nextFill = Mathf.Clamp01(prevFill + deltaFill);
        float added = Mathf.Max(0f, nextFill - prevFill);

        if (nextFill > 0.0001f)
        {
            // Weighted average of existing water temperature and newly poured water
            float effectiveAdded = overflowing ? deltaFill * 0.35f : added;
            hotRatio = Mathf.Clamp01((hotRatio * prevFill + (isHot ? 1f : 0f) * effectiveAdded) / (prevFill + effectiveAdded));
        }

        SetFillAmount(nextFill, hotRatio);
        return overflowing || nextFill >= 0.995f;
    }

    public void SetFillAmount(float normalizedFill, float newHotRatio)
    {
        fillAmount = Mathf.Clamp01(normalizedFill);
        hotRatio = fillAmount <= 0.005f ? 0f : Mathf.Clamp01(newHotRatio);
        UpdateLiquidMesh();
        UpdateSteamState();
    }

    public void SnapToSlot(WaterDispenserSlot slot, Vector3 targetWorldPos, Quaternion targetWorldRot)
    {
        if (slot == null) return;

        // Release from Desktop hold if currently held
        if (grabbable != null && grabbable.IsHeldDesktop)
        {
            grabbable.ReleaseDesktopHold(keepKinematic: true);
        }

        if (ActiveDesktopHeldCup == this)
        {
            ActiveDesktopHeldCup = null;
        }

        DetachFromSlot();
        currentSlot = slot;
        currentSlot.SetOccupant(this);

        if (rb != null)
        {
            if (!rb.isKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            rb.isKinematic = true;
            rb.useGravity = false;
        }

        snapStartPos = transform.position;
        snapStartRot = transform.rotation;
        snapTargetPos = targetWorldPos;
        snapTargetRot = targetWorldRot;
        snapElapsed = 0f;
        isSnappingToSlot = true;

        if (dropImpactClip != null && cupAudioSource != null)
        {
            cupAudioSource.PlayOneShot(dropImpactClip, 0.75f);
        }
    }

    public void DetachFromSlot()
    {
        isSnappingToSlot = false;
        if (currentSlot != null)
        {
            WaterDispenserSlot prev = currentSlot;
            currentSlot = null;
            prev.ClearOccupant(this);
        }
    }

    private void Update()
    {
        if (grabbable == null) return;

        // Keep static Desktop-held reference synced
        if (grabbable.IsHeldDesktop)
        {
            ActiveDesktopHeldCup = this;
        }
        else if (ActiveDesktopHeldCup == this)
        {
            ActiveDesktopHeldCup = null;
        }

        // If seated in a slot and picked up (VR or Desktop), detach cleanly
        if (currentSlot != null && grabbable.IsHeld)
        {
            DetachFromSlot();
        }

        // Smooth snap interpolation when settling onto a tray slot
        if (isSnappingToSlot && currentSlot != null)
        {
            snapElapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(snapElapsed / Mathf.Max(0.01f, slotSnapDuration)));
            transform.SetPositionAndRotation(
                Vector3.Lerp(snapStartPos, snapTargetPos, t),
                Quaternion.Slerp(snapStartRot, snapTargetRot, t));

            if (t >= 1f)
            {
                isSnappingToSlot = false;
                transform.SetPositionAndRotation(snapTargetPos, snapTargetRot);
            }
        }

        // Detect VR release for automatic slot snapping
        bool heldVR = grabbable.IsHeldVR;
        if (wasHeldVR && !heldVR)
        {
            onVRReleasedCallback?.Invoke(this);
        }
        wasHeldVR = heldVR;

        HandleDrinking();
    }

    private void LateUpdate()
    {
        if (liquidTransform != null && fillAmount > 0.008f)
        {
            Vector3 targetLocalUp = liquidTransform.InverseTransformDirection(Vector3.up);
            if (targetLocalUp.sqrMagnitude > 0.0001f)
            {
                targetLocalUp.Normalize();
            }
            else
            {
                targetLocalUp = Vector3.forward;
            }

            float angleFromUp = Vector3.Angle(Vector3.forward, targetLocalUp);
            if (angleFromUp > maxSurfaceTiltDegrees)
            {
                Vector3 axis = Vector3.Cross(Vector3.forward, targetLocalUp);
                if (axis.sqrMagnitude > 0.0001f)
                {
                    targetLocalUp = Quaternion.AngleAxis(maxSurfaceTiltDegrees, axis.normalized) * Vector3.forward;
                }
            }

            smoothedLocalUp = Vector3.Slerp(
                smoothedLocalUp,
                targetLocalUp,
                1f - Mathf.Exp(-liquidLevelSpeed * Time.deltaTime));

            UpdateLiquidMesh();
        }
    }

    private void HandleDrinking()
    {
        if (grabbable == null) return;

        bool wantsToDrink = false;
        bool activelyDraining = false;

        if (grabbable.IsHeldDesktop && fillAmount > 0.005f)
        {
            bool keyDown = Keyboard.current != null && Keyboard.current[desktopDrinkKey].wasPressedThisFrame;
            bool keyHeld = Keyboard.current != null && Keyboard.current[desktopDrinkKey].isPressed;

            if (keyDown)
            {
                sipTargetFill = Mathf.Max(0f, fillAmount - tapSipAmount);
            }

            if (keyHeld)
            {
                wantsToDrink = true;
                sipTargetFill = Mathf.Min(sipTargetFill < 0f ? fillAmount : sipTargetFill, fillAmount);
            }
            else if (sipTargetFill >= 0f && fillAmount > sipTargetFill + 0.002f)
            {
                wantsToDrink = true;
            }
            else
            {
                sipTargetFill = -1f;
            }
        }
        else
        {
            sipTargetFill = -1f;
        }

        float targetArc = wantsToDrink ? 1f : 0f;
        drinkArcProgress = Mathf.MoveTowards(drinkArcProgress, targetArc, Time.deltaTime * drinkArcSpeed);

        if (wantsToDrink && drinkArcProgress >= 0.55f)
        {
            activelyDraining = true;
            float drainDelta = Time.deltaTime / Mathf.Max(0.2f, fullDrinkDuration);
            float nextFill = fillAmount - drainDelta;

            bool keyHeld = Keyboard.current != null && Keyboard.current[desktopDrinkKey].isPressed;
            if (!keyHeld && sipTargetFill >= 0f && nextFill <= sipTargetFill)
            {
                SetFillAmount(sipTargetFill, hotRatio);
                sipTargetFill = -1f;
            }
            else
            {
                SetFillAmount(nextFill, hotRatio);
            }
        }

        if (grabbable.IsHeldDesktop)
        {
            if (!wasHeldDesktopLastFrame)
            {
                wasHeldDesktopLastFrame = true;
                pickupTransitionElapsed = 0f;
                pickupStartWorldPos = transform.position;
                pickupStartWorldRot = transform.rotation;
            }

            Vector3 targetLocalPos;
            float tiltDeg;
            if (drinkArcProgress <= 0.45f)
            {
                float liftT = Mathf.SmoothStep(0f, 1f, drinkArcProgress / 0.45f);
                targetLocalPos = Vector3.Lerp(desktopHoldLocalPos, desktopLiftLocalPos, liftT);
                tiltDeg = Mathf.Lerp(0f, 10f, liftT);
            }
            else
            {
                float tiltT = Mathf.SmoothStep(0f, 1f, (drinkArcProgress - 0.45f) / 0.55f);
                targetLocalPos = Vector3.Lerp(desktopLiftLocalPos, desktopDrinkLocalPos, tiltT);
                float maxTilt = Mathf.Lerp(desktopDrinkTiltDegrees + 10f, desktopDrinkTiltDegrees, fillAmount);
                tiltDeg = Mathf.Lerp(10f, maxTilt, tiltT);
            }

            Quaternion targetLocalRot = Quaternion.Euler(-90f - tiltDeg, 0f, 0f);

            if (pickupTransitionElapsed < pickupTransitionDuration && grabbable.DesktopHoldCamera != null)
            {
                pickupTransitionElapsed += Time.deltaTime;
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(pickupTransitionElapsed / Mathf.Max(0.01f, pickupTransitionDuration)));

                Transform camTf = grabbable.DesktopHoldCamera.transform;
                Vector3 targetWorldPos = camTf.TransformPoint(targetLocalPos);
                Quaternion targetWorldRot = camTf.rotation * targetLocalRot;

                Vector3 blendedWorldPos = Vector3.Lerp(pickupStartWorldPos, targetWorldPos, t);
                Quaternion blendedWorldRot = Quaternion.Slerp(pickupStartWorldRot, targetWorldRot, t);

                targetLocalPos = camTf.InverseTransformPoint(blendedWorldPos);
                targetLocalRot = Quaternion.Inverse(camTf.rotation) * blendedWorldRot;
            }

            grabbable.SetDesktopPoseOverride(true, targetLocalPos, targetLocalRot);
        }
        else if (wasHeldDesktopLastFrame)
        {
            wasHeldDesktopLastFrame = false;
            pickupTransitionElapsed = 0f;
            drinkArcProgress = 0f;
            grabbable.SetDesktopPoseOverride(false, Vector3.zero, Quaternion.identity);
        }

        // VR drinking: bring cup close to mouth while held
        if (grabbable.IsHeldVR && fillAmount > 0.005f)
        {
            Camera headCam = Camera.main;
            if (headCam != null)
            {
                Vector3 mouthPos = headCam.transform.position - headCam.transform.up * 0.08f + headCam.transform.forward * 0.08f;
                float distToMouth = Vector3.Distance(transform.position, mouthPos);
                if (distToMouth <= vrDrinkDistance)
                {
                    activelyDraining = true;
                    SetFillAmount(fillAmount - Time.deltaTime / Mathf.Max(0.2f, fullDrinkDuration), hotRatio);
                }
            }
        }

        isActivelyDrinking = activelyDraining;

        if (activelyDraining && drinkClip != null && cupAudioSource != null && Time.time >= nextDrinkSfxTime)
        {
            cupAudioSource.PlayOneShot(drinkClip, 0.85f);
            nextDrinkSfxTime = Time.time + Mathf.Max(0.45f, drinkClip.length * 0.85f);
        }

        UpdateSteamState(pauseWhileDrinking: drinkArcProgress > 0.25f || activelyDraining);
    }

    private void SetupDynamicLiquidMesh()
    {
        if (liquidTransform == null) return;

        MeshFilter mf = liquidTransform.GetComponent<MeshFilter>();
        if (mf == null) return;

        if (mf.sharedMesh != null && mf.sharedMesh.isReadable)
        {
            Vector3[] srcVerts = mf.sharedMesh.vertices;
            float minZ = float.MaxValue;
            float maxZ = float.MinValue;
            foreach (Vector3 v in srcVerts)
            {
                if (v.z < minZ) minZ = v.z;
                if (v.z > maxZ) maxZ = v.z;
            }

            float maxRBot = 0f;
            float maxRTop = 0f;
            foreach (Vector3 v in srcVerts)
            {
                float r = Mathf.Sqrt(v.x * v.x + v.y * v.y);
                if (v.z < minZ + 0.00005f && r > maxRBot) maxRBot = r;
                if (v.z > maxZ - 0.00005f && r > maxRTop) maxRTop = r;
            }

            if (maxZ > 0.0001f && maxRTop > 0.00005f)
            {
                liquidFullHeight = maxZ;
                liquidMaxRimHeight = maxZ * 1.18f;
                liquidBotRadius = (maxRBot > 0.00005f ? maxRBot : maxRTop * 0.78f) * 0.985f;
                liquidTopRadius = maxRTop * 0.985f;
            }
        }

        int n = LiquidSegments;
        int vertCount = 4 * n + 2;
        meshVerts = new Vector3[vertCount];
        meshNormals = new Vector3[vertCount];
        meshTris = new int[4 * n * 3];
        int t = 0;

        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            meshTris[t++] = 0;
            meshTris[t++] = 1 + i;
            meshTris[t++] = 1 + next;
        }

        int sideTopStart = n + 1;
        int sideBotStart = 2 * n + 1;
        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            int t0 = sideTopStart + i;
            int t1 = sideTopStart + next;
            int b0 = sideBotStart + i;
            int b1 = sideBotStart + next;

            meshTris[t++] = t0;
            meshTris[t++] = b0;
            meshTris[t++] = b1;

            meshTris[t++] = t0;
            meshTris[t++] = b1;
            meshTris[t++] = t1;
        }

        int botCenter = 3 * n + 1;
        int botRingStart = 3 * n + 2;
        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            meshTris[t++] = botCenter;
            meshTris[t++] = botRingStart + next;
            meshTris[t++] = botRingStart + i;
        }

        dynamicLiquidMesh = new Mesh { name = "DynamicWaterLiquid" };
        dynamicLiquidMesh.MarkDynamic();
        dynamicLiquidMesh.vertices = meshVerts;
        dynamicLiquidMesh.normals = meshNormals;
        dynamicLiquidMesh.triangles = meshTris;

        liquidTransform.localScale = Vector3.one;
        liquidTransform.localRotation = Quaternion.identity;
        mf.sharedMesh = dynamicLiquidMesh;
    }

    private void UpdateLiquidMesh()
    {
        if (liquidTransform == null) return;

        bool visible = fillAmount > 0.008f;
        if (liquidTransform.gameObject.activeSelf != visible)
        {
            liquidTransform.gameObject.SetActive(visible);
        }

        if (!visible || dynamicLiquidMesh == null) return;

        Vector3 up = smoothedLocalUp.sqrMagnitude > 0.0001f ? smoothedLocalUp.normalized : Vector3.forward;
        float nz = Mathf.Max(0.25f, up.z);
        float hCenter = Mathf.Lerp(0.00002f, liquidFullHeight, fillAmount);
        float slopeFactor = (liquidTopRadius - liquidBotRadius) / Mathf.Max(0.00001f, liquidFullHeight);

        int n = LiquidSegments;
        int sideTopStart = n + 1;
        int sideBotStart = 2 * n + 1;
        int botCenter = 3 * n + 1;
        int botRingStart = 3 * n + 2;

        float zSum = 0f;
        float rMid = liquidBotRadius + slopeFactor * hCenter;

        for (int i = 0; i < n; i++)
        {
            float angle = (i / (float)n) * Mathf.PI * 2f;
            float cos = Mathf.Cos(angle);
            float sin = Mathf.Sin(angle);

            float proj = up.x * cos + up.y * sin;
            float z = Mathf.Clamp(hCenter - (proj / nz) * rMid, 0.000002f, liquidMaxRimHeight);
            float r = liquidBotRadius + slopeFactor * z;
            z = Mathf.Clamp(hCenter - (proj / nz) * r, 0.000002f, liquidMaxRimHeight);
            r = liquidBotRadius + slopeFactor * z;

            Vector3 topPos = new Vector3(cos * r, sin * r, z);
            Vector3 botPos = new Vector3(cos * liquidBotRadius, sin * liquidBotRadius, 0f);
            Vector3 sideNormal = new Vector3(cos, sin, 0f);

            meshVerts[1 + i] = topPos;
            meshNormals[1 + i] = up;

            meshVerts[sideTopStart + i] = topPos;
            meshNormals[sideTopStart + i] = sideNormal;

            meshVerts[sideBotStart + i] = botPos;
            meshNormals[sideBotStart + i] = sideNormal;

            meshVerts[botRingStart + i] = botPos;
            meshNormals[botRingStart + i] = Vector3.back;

            zSum += z;
        }

        float centerZ = Mathf.Clamp(hCenter, 0.000002f, liquidMaxRimHeight);
        centerZ = Mathf.Lerp(centerZ, zSum / n, 0.5f);
        meshVerts[0] = new Vector3(0f, 0f, centerZ);
        meshNormals[0] = up;

        meshVerts[botCenter] = Vector3.zero;
        meshNormals[botCenter] = Vector3.back;

        dynamicLiquidMesh.vertices = meshVerts;
        dynamicLiquidMesh.normals = meshNormals;
        dynamicLiquidMesh.RecalculateBounds();
    }

    private void UpdateSteamState(bool pauseWhileDrinking = false)
    {
        if (cupSteam == null) return;

        bool shouldEmit = fillAmount > 0.08f && hotRatio > 0.15f && !pauseWhileDrinking;
        var emission = cupSteam.emission;
        if (emission.enabled != shouldEmit)
        {
            emission.enabled = shouldEmit;
        }

        if (shouldEmit)
        {
            bool isHeld = grabbable != null && grabbable.IsHeld;
            float baseRate = isHeld ? maxHeldSteamRate : maxRestingSteamRate;
            float tempScale = Mathf.InverseLerp(0.15f, 1.0f, hotRatio);
            emission.rateOverTime = baseRate * Mathf.Lerp(0.25f, 1.0f, tempScale);
            if (!cupSteam.isPlaying)
            {
                cupSteam.Play();
            }
        }
    }
}
