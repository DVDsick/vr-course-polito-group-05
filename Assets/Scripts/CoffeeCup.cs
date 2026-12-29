using System;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Controls a spawned coffee cup:
/// - Dynamically deforms the liquid mesh so its bottom stays glued to the cup floor,
///   its sides hug the tapered inner cup wall (zero clipping), and its top surface tilts
///   diagonally with gravity (with subtle slosh) in both VR and Desktop!
/// - Emits gentle hot-coffee steam while filled.
/// - Notifies CoffeeMachineController when picked up / removed from the niche.
/// - Natural 2-phase Desktop drinking arc (press/hold F): lifts to face, then tilts rim to drink.
/// - Smooth VR drinking when bringing the cup close to the mouth/head.
/// </summary>
public class CoffeeCup : MonoBehaviour
{
    [Header("Fill & Liquid")]
    [SerializeField] private Transform liquidTransform;
    [Range(0f, 1f)]
    [SerializeField] private float fillAmount = 0f;

    [Header("Drinking")]
    [SerializeField] private Key desktopDrinkKey = Key.F;
    [Tooltip("Duration in seconds to drain a full cup when drinking continuously.")]
    [SerializeField] private float fullDrinkDuration = 2.0f;
    [Tooltip("Minimum sip amount per tap of F on Desktop.")]
    [SerializeField] private float tapSipAmount = 0.34f;
    [Tooltip("Distance to head/camera in VR to start drinking.")]
    [SerializeField] private float vrDrinkDistance = 0.28f;

    [Header("Desktop Hold & 2-Phase Drink Arc (Camera Space)")]
    [Tooltip("FPS lower-right hand position relative to camera when holding the cup.")]
    [SerializeField] private Vector3 desktopHoldLocalPos = new Vector3(0.20f, -0.17f, 0.44f);
    [Tooltip("Mid-arc raised position before tilting the rim toward the mouth.")]
    [SerializeField] private Vector3 desktopLiftLocalPos = new Vector3(0.03f, -0.10f, 0.33f);
    [Tooltip("Close lower-center position relative to camera while tilted and sipping.")]
    [SerializeField] private Vector3 desktopDrinkLocalPos = new Vector3(0.00f, -0.065f, 0.28f);
    [Tooltip("Tilt angle (degrees) bringing the cup rim toward the player's face while sipping.")]
    [SerializeField] private float desktopDrinkTiltDegrees = 58f;
    [Tooltip("Duration in seconds for the smooth pull-in animation when grabbing the cup on Desktop.")]
    [SerializeField] private float pickupTransitionDuration = 0.22f;
    [Tooltip("Speed of raising/lowering the cup during the drinking arc.")]
    [SerializeField] private float drinkArcSpeed = 3.2f;

    [Header("Liquid Surface Physics")]
    [Tooltip("How fast the liquid surface aligns with world gravity (higher = snappier, lower = more slosh).")]
    [SerializeField] private float liquidLevelSpeed = 12f;
    [Tooltip("Maximum diagonal tilt angle of the liquid surface relative to the cup (degrees).")]
    [SerializeField] private float maxSurfaceTiltDegrees = 52f;

    [Header("Cup Steam Rates")]
    [SerializeField] private float restingSteamRate = 4.0f;
    [SerializeField] private float heldSteamRate = 1.6f;

    [Header("Audio")]
    [SerializeField] private AudioSource cupAudioSource;
    [SerializeField] private AudioClip drinkClip;
    [SerializeField] private AudioClip dropImpactClip;

    private const int LiquidSegments = 24;

    private GrabbablePhysicsObject grabbable;
    private ParticleSystem cupSteam;
    private Mesh dynamicLiquidMesh;
    private Vector3[] meshVerts;
    private Vector3[] meshNormals;
    private int[] meshTris;

    // Measured in CoffeeMachine_Liquid local space from the original FBX mesh
    private float liquidBotRadius = 0.000288f;
    private float liquidTopRadius = 0.000368f;
    private float liquidFullHeight = 0.000936f;
    private float liquidMaxRimHeight = 0.001100f;

    private Vector3 smoothedLocalUp = Vector3.forward; // local +Z is UP in the FBX
    private Vector3 nicheWorldPos;
    private bool notifiedRemoved;
    private bool canBeGrabbed;
    private Action<CoffeeCup> onRemovedFromNiche;

    // Desktop hold & 2-phase drink animation state
    private float drinkArcProgress; // 0 = FPS hand, 0.45 = lifted near face, 1.0 = tilted & sipping
    private float pickupTransitionElapsed;
    private Vector3 pickupStartWorldPos;
    private Quaternion pickupStartWorldRot = Quaternion.identity;
    private bool wasHeldDesktopLastFrame;
    private float sipTargetFill = -1f;
    private float nextDrinkSfxTime;
    private bool isActivelyDrinking;
    private CupSpillEffect spillEffect;

    public float FillAmount => fillAmount;
    public bool IsEmpty => fillAmount <= 0.01f;

    public void Initialize(
        Vector3 nichePosition,
        ParticleSystem steamParticles,
        AudioClip sipAudioClip,
        AudioClip cupDropImpactClip,
        AudioClip splashAudioClip,
        UnityEngine.Audio.AudioMixerGroup sfxMixerGroup,
        Action<CoffeeCup> removedCallback)
    {
        nicheWorldPos = nichePosition;
        cupSteam = steamParticles;
        drinkClip = sipAudioClip;
        dropImpactClip = cupDropImpactClip;
        onRemovedFromNiche = removedCallback;

        if (liquidTransform == null)
        {
            liquidTransform = transform.Find("CoffeeMachine_Liquid");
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

        spillEffect = GetComponent<CupSpillEffect>();
        if (spillEffect == null) spillEffect = gameObject.AddComponent<CupSpillEffect>();
        spillEffect.Initialize(
            fillGetter: () => fillAmount,
            fillSetter: next => SetFillAmount(next),
            drinkingCheck: () => isActivelyDrinking || drinkArcProgress > 0.1f,
            desktopHeldCheck: () => grabbable != null && grabbable.IsHeldDesktop,
            liquidTransform: liquidTransform,
            fallbackColor: new Color(0.293f, 0.190f, 0.112f, 1.0f),
            cupAudio: cupAudioSource,
            splashAudioClip: splashAudioClip);

        SetFillAmount(0f);
        SetGrabbable(false);
    }

    private void OnDestroy()
    {
        if (dynamicLiquidMesh != null)
        {
            Destroy(dynamicLiquidMesh);
        }
    }

    public void SetFillAmount(float normalizedFill)
    {
        fillAmount = Mathf.Clamp01(normalizedFill);
        UpdateLiquidMesh();
        UpdateSteamState();
    }

    public void SetGrabbable(bool enabledGrab)
    {
        canBeGrabbed = enabledGrab;

        if (enabledGrab)
        {
            if (grabbable == null)
            {
                if (GetComponent<Collider>() == null)
                {
                    BoxCollider bc = gameObject.AddComponent<BoxCollider>();
                    if (TryGetComponent(out MeshFilter mf) && mf.sharedMesh != null)
                    {
                        bc.center = mf.sharedMesh.bounds.center;
                        bc.size = mf.sharedMesh.bounds.size;
                    }
                    else
                    {
                        bc.size = new Vector3(0.0008f, 0.0008f, 0.0010f);
                    }
                }

                grabbable = gameObject.AddComponent<GrabbablePhysicsObject>();
                if (cupAudioSource != null)
                {
                    grabbable.ConfigureAudio(cupAudioSource);
                }
                if (dropImpactClip != null)
                {
                    grabbable.ConfigurePropAudio(release: dropImpactClip, impact: dropImpactClip);
                }
            }
            grabbable.enabled = true;
        }
        else if (grabbable != null)
        {
            grabbable.enabled = false;
        }
    }

    private void Update()
    {
        if (!canBeGrabbed) return;

        CheckRemovedFromNiche();
        HandleDrinking();
    }

    private void LateUpdate()
    {
        // Update dynamic diagonal liquid surface after pose updates (works in both Desktop & VR!)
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

            // Clamp tilt angle relative to cup's local +Z axis so the plane stays well-behaved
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

    private void CheckRemovedFromNiche()
    {
        if (notifiedRemoved) return;

        bool held = grabbable != null && grabbable.IsHeld;
        float dist = Vector3.Distance(transform.position, nicheWorldPos);
        if (held || dist > 0.12f)
        {
            notifiedRemoved = true;
            onRemovedFromNiche?.Invoke(this);
        }
    }

    private void HandleDrinking()
    {
        if (grabbable == null) return;

        bool wantsToDrink = false;
        bool activelyDraining = false;

        // Desktop drinking: tap or hold F while holding the cup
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

        // 2-Phase Natural Drinking Arc on Desktop:
        // 0.00 -> 0.45: lift smoothly from lower-right FPS hand toward the face
        // 0.45 -> 1.00: tilt the rim toward the mouth and drain the coffee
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
                SetFillAmount(sipTargetFill);
                sipTargetFill = -1f;
            }
            else
            {
                SetFillAmount(nextFill);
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

            // Compute 2-phase pose in camera space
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
                // Tilt slightly more as the cup gets emptier so the last sips feel natural
                float maxTilt = Mathf.Lerp(desktopDrinkTiltDegrees + 10f, desktopDrinkTiltDegrees, fillAmount);
                tiltDeg = Mathf.Lerp(10f, maxTilt, tiltT);
            }

            // Cup open rim is local +Z; Euler(-90, 0, 0) puts local +Z straight UP (+Y).
            // Subtracting tiltDeg tilts the rim smoothly back toward the player's mouth.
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

        // VR drinking: bring cup close to head/mouth while held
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
                    SetFillAmount(fillAmount - Time.deltaTime / Mathf.Max(0.2f, fullDrinkDuration));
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

        // Measure the exact FBX liquid dimensions if the source mesh is readable;
        // otherwise keep the pre-measured millimeter defaults for distributore_caffe_v2.fbx.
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
                // Keep ~1% inner safety margin so the mesh never Z-fights with the inner cup wall
                liquidBotRadius = (maxRBot > 0.00005f ? maxRBot : maxRTop * 0.78f) * 0.985f;
                liquidTopRadius = maxRTop * 0.985f;
            }
        }

        // Pre-allocate vertex/normal/triangle buffers (zero GC per frame)
        // Layout:
        //   [0]                        : top center
        //   [1 .. N]                   : top cap ring
        //   [N+1 .. 2N]                : side top ring
        //   [2N+1 .. 3N]               : side bottom ring
        //   [3N+1]                     : bottom center
        //   [3N+2 .. 4N+1]             : bottom cap ring
        int n = LiquidSegments;
        int vertCount = 4 * n + 2;
        meshVerts = new Vector3[vertCount];
        meshNormals = new Vector3[vertCount];

        // Triangles: top cap (N) + sides (2N) + bottom cap (N) = 4N triangles
        meshTris = new int[4 * n * 3];
        int t = 0;

        // Top cap (facing +Z / smoothedLocalUp)
        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            meshTris[t++] = 0;
            meshTris[t++] = 1 + i;
            meshTris[t++] = 1 + next;
        }

        // Side wall (facing outward)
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

        // Bottom cap (facing -Z)
        int botCenter = 3 * n + 1;
        int botRingStart = 3 * n + 2;
        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            meshTris[t++] = botCenter;
            meshTris[t++] = botRingStart + next;
            meshTris[t++] = botRingStart + i;
        }

        dynamicLiquidMesh = new Mesh { name = "DynamicCoffeeLiquid" };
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

            // Solve intersection of the tilted gravity plane with the tapered inner cup cone (2 iterations)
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

        // Top center sits on the tilted plane at (0, 0, average/clamped z)
        float centerZ = Mathf.Clamp(hCenter, 0.000002f, liquidMaxRimHeight);
        // Blend slightly with ring average when partially clipped by bottom or rim so surface stays flat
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

        bool shouldEmit = fillAmount > 0.08f && !pauseWhileDrinking;
        var emission = cupSteam.emission;
        if (emission.enabled != shouldEmit)
        {
            emission.enabled = shouldEmit;
        }

        if (shouldEmit)
        {
            bool isHeld = grabbable != null && grabbable.IsHeld;
            float targetRate = isHeld ? heldSteamRate : restingSteamRate;
            emission.rateOverTime = targetRate;
            if (!cupSteam.isPlaying)
            {
                cupSteam.Play();
            }
        }
    }
}
