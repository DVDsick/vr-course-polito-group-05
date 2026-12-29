using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// Orchestrates the interactive Water Dispenser (water_dispenser.fbx):
/// - Finite visual stack of cups on the side dispenser (default 12 cups, more than jug capacity)
/// - Two dedicated placement slots on the drip tray (Cold & Hot):
///     * Desktop: hover & click slot while holding a cup to snap it under that tap
///     * VR: release cup near a slot to snap, OR hold cup directly under the stream in hand
/// - Two hold-to-open taps (Cold blue / Hot red) that dispense water proportionally while held
/// - Hot tap emits steam on the stream and heats the cup (mixed hotRatio drives cup steam)
/// - Overflowing a full cup (>100%) triggers splash droplets onto the drip tray
/// - Top jug water level (WaterDispenser_JugWater) drains gradually (~10 full cups) with rising bubbles,
///   and stops dispensing when completely empty
/// - Cups are drinkable (F on Desktop, bring to mouth in VR) with dynamic gravity-tilted liquid
/// </summary>
public class WaterDispenserController : MonoBehaviour
{
    [Header("Hierarchy References (Auto-discovered if empty)")]
    [SerializeField] private Transform bodyTransform;
    [SerializeField] private Transform cupTemplateTransform;
    [SerializeField] private Transform cupDispenserPoint;
    [SerializeField] private Transform cupFillPointCold;
    [SerializeField] private Transform cupFillPointHot;
    [SerializeField] private Transform steamSpawnPointHot;
    [SerializeField] private Transform tapColdTransform;
    [SerializeField] private Transform tapHotTransform;
    [SerializeField] private Transform streamColdTransform;
    [SerializeField] private Transform streamHotTransform;
    [SerializeField] private Transform jugTransform;
    [SerializeField] private Transform jugWaterTransform;

    [Header("Cup Stack (Finite, > Jug Capacity)")]
    [Tooltip("Total cups available in the side dispenser stack (higher than jugCapacityCups).")]
    [SerializeField] private int initialCupCount = 12;
    [Tooltip("Vertical nesting spacing between stacked cups in FBX local Z units.")]
    [SerializeField] private float stackCupLocalZSpacing = 0.00016f;
    [SerializeField] private float stackDropShiftDuration = 0.14f;

    [Header("Dispensing & Jug Capacity")]
    [Tooltip("Seconds of continuous flow required to fill one cup from 0% to 100%.")]
    [SerializeField] private float fullCupFillSeconds = 2.6f;
    [Tooltip("Total full cups the upper jug holds before running dry.")]
    [SerializeField] private float jugCapacityCups = 10f;
    [SerializeField] private float streamExtendDuration = 0.22f;
    [SerializeField] private float streamRetractDuration = 0.20f;
    [SerializeField] private float vrSlotSnapRadius = 0.14f;
    [SerializeField] private float inHandFillHorizontalRadius = 0.075f;
    [SerializeField] private float inHandFillMaxDropDistance = 0.32f;

    [Header("Audio (Dedicated Spatialized SFX)")]
    [SerializeField] private AudioSource pourAudioSource;
    [SerializeField] private AudioSource oneShotAudioSource;
    [SerializeField] private AudioMixerGroup sfxMixerGroup;
    [SerializeField] private AudioClip cupDropClip;
    [SerializeField] private AudioClip cupDrinkClip;
    [Tooltip("Optional lever click SFX when opening/closing a tap (assign in Inspector).")]
    [SerializeField] private AudioClip tapClickClip;
    [Tooltip("Optional looping water pouring SFX while a tap is open (assign in Inspector).")]
    [SerializeField] private AudioClip waterPourClip;
    [Tooltip("Trim leading silence from waterPourClip (seconds). Auto-measured for water_dipenser_pouring.mp3.")]
    [Min(0f)]
    [SerializeField] private float waterPourTrimStart = 0.68f;
    [Tooltip("Normalize waterPourClip peak to this level (0..1) so quiet recordings play at full clarity.")]
    [Range(0.1f, 1f)]
    [SerializeField] private float waterPourTargetPeak = 0.60f;
    [Tooltip("Optional overflow splash SFX (assign in Inspector).")]
    [SerializeField] private AudioClip splashClip;

    private WaterDispenserCupStack cupStackInteractable;
    private WaterDispenserTap tapCold;
    private WaterDispenserTap tapHot;
    private WaterDispenserSlot slotCold;
    private WaterDispenserSlot slotHot;

    private readonly List<Transform> visualStackCups = new List<Transform>();
    private int remainingCups;
    private float jugWaterNormalized = 1f;
    private Vector3 jugWaterBaseLocalScale = Vector3.one;

    private enum StreamPhase
    {
        Idle,
        Extending,
        Flowing,
        Retracting
    }

    private sealed class StreamAnimState
    {
        public StreamPhase phase = StreamPhase.Idle;
        public float phaseElapsed;
        public float lastFullLength;
        public Vector3 baseLocalPos;
        public Vector3 baseLocalScale = Vector3.one;
        public Vector3 retractStartWorldPos;
    }

    private StreamAnimState coldStreamState = new StreamAnimState();
    private StreamAnimState hotStreamState = new StreamAnimState();
    private float streamUnitWorldLength = 0.11234f;
    private float trayGrilleTopWorldY = float.NaN;

    private ParticleSystem hotTapSteam;
    private ParticleSystem splashCold;
    private ParticleSystem splashHot;

    private float nextSplashSfxTime;
    private Coroutine stackShiftCoroutine;
    private AudioClip runtimeWaterPourClip;

    private static Mesh cachedParticleCubeMesh;
    private static Material cachedSteamMaterial;
    private static Material cachedWaterParticleMaterial;

    public bool HasRemainingCups => remainingCups > 0;
    public int RemainingCups => remainingCups;
    public float JugWaterNormalized => jugWaterNormalized;

    private void Awake()
    {
        AutoDiscoverReferences();
        MeasureTrayGrilleTopY();
        SetupAudioSources();
        SetupJugWater();
        SetupStreams();
        SetupTaps();
        SetupSlots();
        SetupCupStack();
        SetupParticles();
    }

    private void MeasureTrayGrilleTopY()
    {
        if (bodyTransform == null) return;
        MeshFilter mf = bodyTransform.GetComponent<MeshFilter>();
        MeshRenderer mr = bodyTransform.GetComponent<MeshRenderer>();
        if (mf == null || mf.sharedMesh == null || mr == null) return;

        Mesh mesh = mf.sharedMesh;
        Vector3[] verts = mesh.vertices;
        Material[] mats = mr.sharedMaterials;
        for (int s = 0; s < mesh.subMeshCount && s < mats.Length; s++)
        {
            if (mats[s] == null || !mats[s].name.Contains("Grille")) continue;
            int[] tris = mesh.GetTriangles(s);
            float maxY = float.MinValue;
            for (int i = 0; i < tris.Length; i++)
            {
                float wy = bodyTransform.TransformPoint(verts[tris[i]]).y;
                if (wy > maxY) maxY = wy;
            }
            if (maxY > float.MinValue * 0.5f)
            {
                trayGrilleTopWorldY = maxY;
            }
            return;
        }
    }

    /// <summary>
    /// Computes the exact world snap position centered under the Cold or Hot stream
    /// and resting flush on the drip tray grille surface.
    /// </summary>
    public Vector3 GetSlotSnapWorldPosition(bool isHot)
    {
        Transform streamTr = isHot ? streamHotTransform : streamColdTransform;
        Transform fillAnchor = isHot ? cupFillPointHot : cupFillPointCold;

        float x = streamTr != null ? streamTr.position.x : (fillAnchor != null ? fillAnchor.position.x : transform.position.x);
        float z = streamTr != null ? streamTr.position.z : (fillAnchor != null ? fillAnchor.position.z : transform.position.z);
        float y = !float.IsNaN(trayGrilleTopWorldY)
            ? trayGrilleTopWorldY
            : (fillAnchor != null ? fillAnchor.position.y : transform.position.y);

        return new Vector3(x, y, z);
    }

    private void Update()
    {
        UpdateDispensing();
    }

    public void OnTapStateChanged(WaterDispenserTap tap, bool isOpen)
    {
        if (tapClickClip != null && oneShotAudioSource != null)
        {
            oneShotAudioSource.PlayOneShot(tapClickClip, 0.8f);
        }
    }

    public void DispenseCupForDesktop()
    {
        if (!HasRemainingCups) return;

        WaterCup cup = PopAndSpawnCup();
        if (cup != null && cup.Grabbable != null)
        {
            cup.Grabbable.PickUpDesktopImmediate();
        }
    }

    public void DispenseCupForVR(IXRSelectInteractor interactor, XRInteractionManager manager)
    {
        if (!HasRemainingCups) return;

        WaterCup cup = PopAndSpawnCup();
        if (cup == null) return;

        if (interactor != null && manager != null && cup.XRGrab != null)
        {
            StartCoroutine(TransferVRGrabNextFrame(manager, interactor, cup.XRGrab));
        }
    }

    private IEnumerator TransferVRGrabNextFrame(XRInteractionManager manager, IXRSelectInteractor interactor, XRGrabInteractable targetGrab)
    {
        yield return null;
        if (manager == null || interactor == null || targetGrab == null) yield break;

        if (cupStackInteractable != null && cupStackInteractable.TryGetComponent(out XRBaseInteractable stackXr) && stackXr.isSelected)
        {
            manager.SelectExit(interactor, stackXr);
        }

        if (targetGrab.isActiveAndEnabled && !targetGrab.isSelected)
        {
            manager.SelectEnter(interactor, targetGrab);
        }
    }

    public void PlaceHeldCupUnderTap(WaterCup cup, WaterDispenserTap tap)
    {
        if (cup == null || tap == null) return;

        WaterDispenserSlot slot = tap.IsHotTap ? slotHot : slotCold;
        if (slot == null || !slot.IsEmpty) return;

        SnapCupToSlot(cup, slot);
    }

    public void SnapCupToSlot(WaterCup cup, WaterDispenserSlot slot)
    {
        if (cup == null || slot == null || !slot.IsEmpty) return;

        Vector3 targetPos = GetSlotSnapWorldPosition(slot.IsHotSlot);
        Quaternion targetRot = cupTemplateTransform != null ? cupTemplateTransform.rotation : Quaternion.Euler(-90f, 90f, 0f);

        cup.SnapToSlot(slot, targetPos, targetRot);
    }

    private void OnCupVRReleased(WaterCup cup)
    {
        if (cup == null || cup.CurrentSlot != null) return;

        WaterDispenserSlot bestSlot = null;
        float bestDist = vrSlotSnapRadius;

        if (slotCold != null && slotCold.IsEmpty)
        {
            float d = Vector3.Distance(cup.transform.position, GetSlotSnapWorldPosition(isHot: false));
            if (d < bestDist)
            {
                bestDist = d;
                bestSlot = slotCold;
            }
        }

        if (slotHot != null && slotHot.IsEmpty)
        {
            float d = Vector3.Distance(cup.transform.position, GetSlotSnapWorldPosition(isHot: true));
            if (d < bestDist)
            {
                bestDist = d;
                bestSlot = slotHot;
            }
        }

        if (bestSlot != null)
        {
            SnapCupToSlot(cup, bestSlot);
        }
    }

    private WaterCup PopAndSpawnCup()
    {
        if (remainingCups <= 0 || cupTemplateTransform == null) return null;

        remainingCups--;

        // Remove bottom visual cup from stack and smoothly slide remaining cups down
        if (visualStackCups.Count > 0)
        {
            Transform bottomVisual = visualStackCups[0];
            visualStackCups.RemoveAt(0);
            if (bottomVisual != null)
            {
                Destroy(bottomVisual.gameObject);
            }

            RefreshCupStackHighlightRenderers();

            if (stackShiftCoroutine != null) StopCoroutine(stackShiftCoroutine);
            stackShiftCoroutine = StartCoroutine(ShiftStackDownRoutine());
        }

        Vector3 spawnPos = cupDispenserPoint != null ? cupDispenserPoint.position : cupTemplateTransform.position;
        Quaternion spawnRot = cupTemplateTransform.rotation;

        GameObject cupObj = Instantiate(cupTemplateTransform.gameObject, spawnPos, spawnRot);
        cupObj.name = "WaterCup_Instance";
        cupObj.transform.SetParent(null, true);
        cupObj.transform.localScale = cupTemplateTransform.lossyScale;
        cupObj.SetActive(true);

        // Ensure cup and its liquid are not static so they move & render freely
        cupObj.isStatic = false;
        foreach (Transform child in cupObj.GetComponentsInChildren<Transform>(true))
        {
            child.gameObject.isStatic = false;
        }

        ParticleSystem cupSteam = CreateSteamParticles(
            cupObj.transform,
            "WaterCup_Steam",
            worldOffset: Vector3.up * 0.115f,
            rateOverTime: 3.5f,
            startSizeMin: 0.014f,
            startSizeMax: 0.026f,
            startSpeedMin: 0.045f,
            startSpeedMax: 0.09f,
            startLifetime: 1.15f,
            alpha: 0.88f);

        WaterCup cupComp = cupObj.GetComponent<WaterCup>();
        if (cupComp == null)
        {
            cupComp = cupObj.AddComponent<WaterCup>();
        }

        cupComp.Initialize(cupSteam, cupDrinkClip, cupDropClip, splashClip, sfxMixerGroup, OnCupVRReleased);
        return cupComp;
    }

    private IEnumerator ShiftStackDownRoutine()
    {
        if (visualStackCups.Count == 0 || cupDispenserPoint == null) yield break;

        Vector3 baseLocalPos = cupDispenserPoint.localPosition;
        Vector3[] startPositions = new Vector3[visualStackCups.Count];
        Vector3[] targetPositions = new Vector3[visualStackCups.Count];

        for (int i = 0; i < visualStackCups.Count; i++)
        {
            if (visualStackCups[i] == null) continue;
            startPositions[i] = visualStackCups[i].localPosition;
            targetPositions[i] = baseLocalPos + new Vector3(0f, 0f, i * stackCupLocalZSpacing);
        }

        float elapsed = 0f;
        while (elapsed < stackDropShiftDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / Mathf.Max(0.01f, stackDropShiftDuration)));
            for (int i = 0; i < visualStackCups.Count; i++)
            {
                if (visualStackCups[i] != null)
                {
                    visualStackCups[i].localPosition = Vector3.Lerp(startPositions[i], targetPositions[i], t);
                }
            }
            yield return null;
        }

        for (int i = 0; i < visualStackCups.Count; i++)
        {
            if (visualStackCups[i] != null)
            {
                visualStackCups[i].localPosition = targetPositions[i];
            }
        }
        stackShiftCoroutine = null;
    }

    private void UpdateDispensing()
    {
        bool hasWater = jugWaterNormalized > 0.0005f;
        bool coldFlowing = hasWater && tapCold != null && tapCold.IsOpen;
        bool hotFlowing = hasWater && tapHot != null && tapHot.IsOpen;

        float totalDrainCups = 0f;
        bool anyFillingCup = false;
        bool anyTraySplash = false;
        bool anyOverflowSplash = false;

        UpdateStreamAndDispense(
            wantFlow: coldFlowing,
            isHot: false,
            streamTransform: streamColdTransform,
            st: coldStreamState,
            fillPoint: cupFillPointCold,
            slot: slotCold,
            splashPs: splashCold,
            out float drainCold,
            out bool fillingCupCold,
            out bool traySplashCold,
            out bool overflowSplashCold);
        totalDrainCups += drainCold;
        anyFillingCup |= fillingCupCold;
        anyTraySplash |= traySplashCold;
        anyOverflowSplash |= overflowSplashCold;

        UpdateStreamAndDispense(
            wantFlow: hotFlowing,
            isHot: true,
            streamTransform: streamHotTransform,
            st: hotStreamState,
            fillPoint: cupFillPointHot,
            slot: slotHot,
            splashPs: splashHot,
            out float drainHot,
            out bool fillingCupHot,
            out bool traySplashHot,
            out bool overflowSplashHot);
        totalDrainCups += drainHot;
        anyFillingCup |= fillingCupHot;
        anyTraySplash |= traySplashHot;
        anyOverflowSplash |= overflowSplashHot;

        // Drain jug water level proportionally while flowing
        bool anyFlowing = coldFlowing || hotFlowing;
        if (anyFlowing && totalDrainCups > 0f)
        {
            jugWaterNormalized = Mathf.Clamp01(jugWaterNormalized - totalDrainCups / Mathf.Max(1f, jugCapacityCups));
            UpdateJugWaterVisual();
        }

        SetParticleEmission(hotTapSteam, hotFlowing);

        // Play the cup-filling pouring loop ONLY when water is actually filling a cup underneath
        AudioClip activePourClip = runtimeWaterPourClip != null ? runtimeWaterPourClip : waterPourClip;
        if (pourAudioSource != null && activePourClip != null)
        {
            pourAudioSource.volume = 1.0f;
            if (anyFillingCup && !pourAudioSource.isPlaying)
            {
                pourAudioSource.clip = activePourClip;
                pourAudioSource.loop = true;
                pourAudioSource.Play();
            }
            else if (!anyFillingCup && pourAudioSource.isPlaying)
            {
                pourAudioSource.Stop();
            }
        }

        // Play splash sound (slightly softer on empty drip tray, fuller when overflowing a cup)
        AudioClip activeSplashClip = CupSpillEffect.GetOrCreateFirstSplashClip(splashClip);
        if ((anyTraySplash || anyOverflowSplash) && activeSplashClip != null && oneShotAudioSource != null && Time.time >= nextSplashSfxTime)
        {
            float splashVol = anyOverflowSplash ? 0.75f : 0.42f;
            oneShotAudioSource.PlayOneShot(activeSplashClip, splashVol);
            nextSplashSfxTime = Time.time + Mathf.Max(0.42f, activeSplashClip.length * 0.80f);
        }
    }

    private void UpdateStreamAndDispense(
        bool wantFlow,
        bool isHot,
        Transform streamTransform,
        StreamAnimState st,
        Transform fillPoint,
        WaterDispenserSlot slot,
        ParticleSystem splashPs,
        out float drainCups,
        out bool isFillingCup,
        out bool isTraySplash,
        out bool isOverflowSplash)
    {
        drainCups = 0f;
        isFillingCup = false;
        isTraySplash = false;
        isOverflowSplash = false;
        if (streamTransform == null) return;

        // Compute spout position from its resting local position so retract animation never drifts the anchor
        Vector3 spoutWorldPos = streamTransform.parent != null
            ? streamTransform.parent.TransformPoint(st.baseLocalPos)
            : streamTransform.position;

        float trayWorldY = !float.IsNaN(trayGrilleTopWorldY)
            ? trayGrilleTopWorldY
            : (fillPoint != null ? fillPoint.position.y : spoutWorldPos.y - 0.12f);

        WaterCup targetCup = wantFlow ? FindCupUnderStream(spoutWorldPos, trayWorldY, slot) : null;
        float targetSurfaceY = targetCup != null ? targetCup.CurrentLiquidSurfaceWorldY : trayWorldY;
        float fullLen = Mathf.Max(0.015f, spoutWorldPos.y - targetSurfaceY);

        if (wantFlow)
        {
            if (st.phase == StreamPhase.Idle || st.phase == StreamPhase.Retracting)
            {
                streamTransform.localPosition = st.baseLocalPos;
                streamTransform.gameObject.SetActive(true);
                st.phase = StreamPhase.Extending;
                st.phaseElapsed = 0f;
            }

            if (st.phase == StreamPhase.Extending)
            {
                st.phaseElapsed += Time.deltaTime;
                float t = Mathf.Clamp01(st.phaseElapsed / Mathf.Max(0.05f, streamExtendDuration));
                float len = fullLen * t;
                float zScale = len / Mathf.Max(0.001f, streamUnitWorldLength);
                streamTransform.localPosition = st.baseLocalPos;
                streamTransform.localScale = new Vector3(st.baseLocalScale.x, st.baseLocalScale.y, zScale);
                st.lastFullLength = len;

                // Show light tray splash right as stream touches down
                if (t >= 0.85f && targetCup == null)
                {
                    isTraySplash = true;
                    if (splashPs != null)
                    {
                        ConfigureSplashMode(splashPs, isOverflow: false);
                        splashPs.transform.position = new Vector3(spoutWorldPos.x, trayWorldY + 0.008f, spoutWorldPos.z);
                        SetParticleEmission(splashPs, true);
                    }
                }
                else
                {
                    SetParticleEmission(splashPs, false);
                }

                if (t >= 1f)
                {
                    st.phase = StreamPhase.Flowing;
                    st.phaseElapsed = 0f;
                }
            }
            else // Flowing
            {
                float fillDelta = Time.deltaTime / Mathf.Max(0.25f, fullCupFillSeconds);
                drainCups = fillDelta;

                bool isOverflowing = false;
                if (targetCup != null)
                {
                    isOverflowing = targetCup.AddWater(fillDelta, isHot);
                    isFillingCup = !isOverflowing;
                    isOverflowSplash = isOverflowing;
                    targetSurfaceY = targetCup.CurrentLiquidSurfaceWorldY;
                    fullLen = Mathf.Max(0.015f, spoutWorldPos.y - targetSurfaceY);
                }
                else
                {
                    isTraySplash = true;
                }

                float shimmer = 0.88f + 0.14f * Mathf.Sin(Time.time * 32f + (isHot ? 1.7f : 0f));
                float zScale = fullLen / Mathf.Max(0.001f, streamUnitWorldLength);
                streamTransform.localPosition = st.baseLocalPos;
                streamTransform.localScale = new Vector3(st.baseLocalScale.x * shimmer, st.baseLocalScale.y * shimmer, zScale);
                st.lastFullLength = fullLen;

                if (splashPs != null)
                {
                    if (targetCup == null)
                    {
                        // Splash directly on the drip tray grille when no cup is placed
                        ConfigureSplashMode(splashPs, isOverflow: false);
                        splashPs.transform.position = new Vector3(spoutWorldPos.x, trayWorldY + 0.008f, spoutWorldPos.z);
                        SetParticleEmission(splashPs, true);
                    }
                    else if (isOverflowing)
                    {
                        // Splash around the cup rim when overflowing (>100%)
                        ConfigureSplashMode(splashPs, isOverflow: true);
                        splashPs.transform.position = targetCup.RimCenterWorld;
                        SetParticleEmission(splashPs, true);
                    }
                    else
                    {
                        SetParticleEmission(splashPs, false);
                    }
                }
            }
        }
        else
        {
            SetParticleEmission(splashPs, false);

            if (st.phase == StreamPhase.Extending || st.phase == StreamPhase.Flowing)
            {
                // Detach from nozzle and fall downward until disappearing (matches coffee machine)
                st.phase = StreamPhase.Retracting;
                st.phaseElapsed = 0f;
                st.retractStartWorldPos = streamTransform.position;
                if (st.lastFullLength <= 0.015f) st.lastFullLength = fullLen;
            }

            if (st.phase == StreamPhase.Retracting)
            {
                st.phaseElapsed += Time.deltaTime;
                float t = Mathf.Clamp01(st.phaseElapsed / Mathf.Max(0.05f, streamRetractDuration));
                float fallDist = st.lastFullLength * t;
                float remainingLen = Mathf.Max(0f, st.lastFullLength * (1f - t));
                float radiusScale = Mathf.Lerp(0.85f, 0.20f, t);

                streamTransform.position = st.retractStartWorldPos - Vector3.up * fallDist;
                streamTransform.localScale = new Vector3(
                    st.baseLocalScale.x * radiusScale,
                    st.baseLocalScale.y * radiusScale,
                    remainingLen / Mathf.Max(0.001f, streamUnitWorldLength));

                if (t >= 1f)
                {
                    st.phase = StreamPhase.Idle;
                    streamTransform.gameObject.SetActive(false);
                    streamTransform.localPosition = st.baseLocalPos;
                    streamTransform.localScale = st.baseLocalScale;
                }
            }
            else if (streamTransform.gameObject.activeSelf)
            {
                streamTransform.gameObject.SetActive(false);
                streamTransform.localPosition = st.baseLocalPos;
                streamTransform.localScale = st.baseLocalScale;
            }
        }
    }

    private static void ConfigureSplashMode(ParticleSystem ps, bool isOverflow)
    {
        if (ps == null) return;
        var main = ps.main;
        var emission = ps.emission;
        var shape = ps.shape;

        if (isOverflow)
        {
            emission.rateOverTime = 38f;
            main.startSize = new ParticleSystem.MinMaxCurve(0.012f, 0.022f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.45f, 0.85f);
            shape.angle = 58f;
            shape.radius = 0.042f;
        }
        else
        {
            // More contained, realistic droplets when hitting the drip tray grille directly
            emission.rateOverTime = 24f;
            main.startSize = new ParticleSystem.MinMaxCurve(0.007f, 0.014f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.28f, 0.52f);
            shape.angle = 50f;
            shape.radius = 0.025f;
        }
    }

    private WaterCup FindCupUnderStream(Vector3 spoutWorldPos, float trayWorldY, WaterDispenserSlot slot)
    {
        if (slot != null && slot.Occupant != null)
        {
            return slot.Occupant;
        }

        WaterCup closest = null;
        float bestHorizDist = inHandFillHorizontalRadius;

        for (int i = 0; i < WaterCup.ActiveCups.Count; i++)
        {
            WaterCup cup = WaterCup.ActiveCups[i];
            if (cup == null) continue;

            // Check cup rim position relative to spout (must be below spout and above/near drip tray)
            Vector3 rim = cup.RimCenterWorld;
            float dropDist = spoutWorldPos.y - rim.y;
            if (dropDist < -0.02f || dropDist > inHandFillMaxDropDistance) continue;

            // Cup must be roughly upright (local +Z pointing up)
            if (Vector3.Dot(cup.transform.forward, Vector3.up) < 0.55f) continue;

            float horizDist = Vector2.Distance(
                new Vector2(rim.x, rim.z),
                new Vector2(spoutWorldPos.x, spoutWorldPos.z));

            if (horizDist < bestHorizDist)
            {
                bestHorizDist = horizDist;
                closest = cup;
            }
        }

        return closest;
    }

    private void UpdateJugWaterVisual()
    {
        if (jugWaterTransform == null) return;

        bool visible = jugWaterNormalized > 0.005f;
        if (jugWaterTransform.gameObject.activeSelf != visible)
        {
            jugWaterTransform.gameObject.SetActive(visible);
        }

        if (visible)
        {
            Vector3 s = jugWaterBaseLocalScale;
            s.z = jugWaterBaseLocalScale.z * jugWaterNormalized;
            jugWaterTransform.localScale = s;
        }
    }

    private void AutoDiscoverReferences()
    {
        if (bodyTransform == null) bodyTransform = transform.Find("WaterDispenser_Body");
        if (cupTemplateTransform == null) cupTemplateTransform = transform.Find("WaterDispenser_Cup");
        if (cupDispenserPoint == null) cupDispenserPoint = transform.Find("Cup_DispenserPoint");
        if (cupFillPointCold == null) cupFillPointCold = transform.Find("Cup_FillPoint_Cold");
        if (cupFillPointHot == null) cupFillPointHot = transform.Find("Cup_FillPoint_Hot");
        if (steamSpawnPointHot == null) steamSpawnPointHot = transform.Find("Steam_SpawnPoint_Hot");
        if (tapColdTransform == null) tapColdTransform = transform.Find("WaterDispenser_Tap_Cold");
        if (tapHotTransform == null) tapHotTransform = transform.Find("WaterDispenser_Tap_Hot");
        if (streamColdTransform == null) streamColdTransform = transform.Find("WaterDispenser_Stream_Cold");
        if (streamHotTransform == null) streamHotTransform = transform.Find("WaterDispenser_Stream_Hot");
        if (jugTransform == null) jugTransform = transform.Find("WaterDispenser_Jug");
        if (jugWaterTransform == null) jugWaterTransform = transform.Find("WaterDispenser_JugWater");
    }

    private void SetupAudioSources()
    {
        if (pourAudioSource == null)
        {
            GameObject go = new GameObject("WaterDispenser_PourSFX");
            go.transform.SetParent(transform, false);
            if (cupFillPointCold != null && cupFillPointHot != null)
            {
                go.transform.position = (cupFillPointCold.position + cupFillPointHot.position) * 0.5f;
            }
            pourAudioSource = go.AddComponent<AudioSource>();
        }
        ConfigureSpatialAudio(pourAudioSource, minDist: 2.5f, maxDist: 18f, volume: 1.0f, spatialBlend: 0.85f);
        PrepareNormalizedPourClip();

        if (oneShotAudioSource == null)
        {
            GameObject go = new GameObject("WaterDispenser_OneShotSFX");
            go.transform.SetParent(transform, false);
            if (tapColdTransform != null && tapHotTransform != null)
            {
                go.transform.position = (tapColdTransform.position + tapHotTransform.position) * 0.5f;
            }
            oneShotAudioSource = go.AddComponent<AudioSource>();
        }
        ConfigureSpatialAudio(oneShotAudioSource, minDist: 1.2f, maxDist: 10f, volume: 0.9f, spatialBlend: 1.0f);
    }

    private void PrepareNormalizedPourClip()
    {
        if (waterPourClip == null) return;

        int ch = waterPourClip.channels;
        int freq = waterPourClip.frequency;
        int totalSamples = waterPourClip.samples;
        if (ch <= 0 || freq <= 0 || totalSamples <= 0) return;

        float[] raw = new float[totalSamples * ch];
        if (!waterPourClip.GetData(raw, 0))
        {
            runtimeWaterPourClip = waterPourClip;
            return;
        }

        int startSample = Mathf.Clamp(Mathf.FloorToInt(waterPourTrimStart * freq), 0, Mathf.Max(0, totalSamples - 1));
        int keptSamples = totalSamples - startSample;
        if (keptSamples <= freq / 10)
        {
            startSample = 0;
            keptSamples = totalSamples;
        }

        float[] trimmed = new float[keptSamples * ch];
        int offset = startSample * ch;
        float peak = 0f;
        for (int i = 0; i < trimmed.Length; i++)
        {
            float v = raw[offset + i];
            trimmed[i] = v;
            float a = Mathf.Abs(v);
            if (a > peak) peak = a;
        }

        if (peak > 0.0001f && peak < waterPourTargetPeak)
        {
            float gain = waterPourTargetPeak / peak;
            for (int i = 0; i < trimmed.Length; i++)
            {
                trimmed[i] = Mathf.Clamp(trimmed[i] * gain, -1f, 1f);
            }
        }

        runtimeWaterPourClip = AudioClip.Create(
            waterPourClip.name + "_Normalized",
            keptSamples,
            ch,
            freq,
            stream: false);
        runtimeWaterPourClip.SetData(trimmed, 0);
    }

    private void OnDestroy()
    {
        if (runtimeWaterPourClip != null && runtimeWaterPourClip != waterPourClip)
        {
            Destroy(runtimeWaterPourClip);
        }
    }

    private void ConfigureSpatialAudio(AudioSource src, float minDist, float maxDist, float volume = 1.0f, float spatialBlend = 1.0f)
    {
        if (src == null) return;
        src.playOnAwake = false;
        src.volume = volume;
        src.spatialBlend = spatialBlend;
        src.spatialize = true;
        src.minDistance = minDist;
        src.maxDistance = maxDist;
        src.rolloffMode = AudioRolloffMode.Linear;
        if (sfxMixerGroup != null)
        {
            src.outputAudioMixerGroup = sfxMixerGroup;
        }
    }

    private void SetupJugWater()
    {
        if (jugWaterTransform == null) return;
        jugWaterTransform.gameObject.isStatic = false;
        jugWaterBaseLocalScale = jugWaterTransform.localScale;
        jugWaterNormalized = 1f;
    }

    private void SetupStreams()
    {
        SetupSingleStream(streamColdTransform, coldStreamState);
        SetupSingleStream(streamHotTransform, hotStreamState);
    }

    private void SetupSingleStream(Transform streamTr, StreamAnimState st)
    {
        if (streamTr == null) return;

        streamTr.gameObject.isStatic = false;
        st.baseLocalPos = streamTr.localPosition;
        st.baseLocalScale = streamTr.localScale;
        st.phase = StreamPhase.Idle;

        MeshFilter mf = streamTr.GetComponent<MeshFilter>();
        if (mf != null && mf.sharedMesh != null)
        {
            float parentWorldScale = streamTr.parent != null ? Mathf.Abs(streamTr.parent.lossyScale.z) : 1f;
            float meshLocalZ = mf.sharedMesh.bounds.size.z;
            if (meshLocalZ > 0.00001f)
            {
                streamUnitWorldLength = meshLocalZ * parentWorldScale;
            }
        }

        streamTr.gameObject.SetActive(false);
    }

    private void SetupTaps()
    {
        tapCold = SetupSingleTap(tapColdTransform, isHot: false);
        tapHot = SetupSingleTap(tapHotTransform, isHot: true);
    }

    private WaterDispenserTap SetupSingleTap(Transform tapTr, bool isHot)
    {
        if (tapTr == null) return null;

        tapTr.gameObject.isStatic = false;

        // Generous collider covering the visible lever handle and spout button area
        if (tapTr.GetComponent<Collider>() == null)
        {
            BoxCollider bc = tapTr.gameObject.AddComponent<BoxCollider>();
            bc.center = new Vector3(0f, -0.00010f, -0.00018f);
            bc.size = new Vector3(0.00075f, 0.00080f, 0.00105f);
        }

        if (tapTr.GetComponent<XRSimpleInteractable>() == null)
        {
            tapTr.gameObject.AddComponent<XRSimpleInteractable>();
        }

        WaterDispenserTap tap = tapTr.GetComponent<WaterDispenserTap>();
        if (tap == null)
        {
            tap = tapTr.gameObject.AddComponent<WaterDispenserTap>();
        }
        tap.Bind(this, isHot);
        return tap;
    }

    private void SetupSlots()
    {
        slotCold = CreateOrSetupSlot(cupFillPointCold, "CupSlot_Cold", isHot: false);
        slotHot = CreateOrSetupSlot(cupFillPointHot, "CupSlot_Hot", isHot: true);
    }

    private WaterDispenserSlot CreateOrSetupSlot(Transform anchor, string slotName, bool isHot)
    {
        if (anchor == null) return null;

        Transform existing = anchor.Find(slotName);
        GameObject slotObj = existing != null ? existing.gameObject : new GameObject(slotName);
        if (existing == null)
        {
            slotObj.transform.SetParent(anchor, false);
            slotObj.transform.localPosition = Vector3.zero;
            slotObj.transform.localRotation = Quaternion.identity;
            slotObj.transform.localScale = Vector3.one;
        }
        // Always center the slot directly under the stream and flush with the drip tray grille
        slotObj.transform.position = GetSlotSnapWorldPosition(isHot);

        if (slotObj.GetComponent<Collider>() == null)
        {
            BoxCollider bc = slotObj.AddComponent<BoxCollider>();
            bc.center = new Vector3(0f, 0f, 0.00042f);
            bc.size = new Vector3(0.00105f, 0.00105f, 0.00090f);
        }

        // Subtle semi-transparent circular disc indicator shown when hovering a tray slot while holding a cup on Desktop
        if (slotObj.GetComponentInChildren<Renderer>(true) == null)
        {
            GameObject ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            ring.name = "SlotIndicator";
            Destroy(ring.GetComponent<Collider>());
            ring.transform.SetParent(slotObj.transform, false);
            ring.transform.localPosition = new Vector3(0f, 0f, 0.00003f);
            ring.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            ring.transform.localScale = new Vector3(0.00072f, 0.000015f, 0.00072f);

            Renderer rend = ring.GetComponent<Renderer>();
            if (rend != null)
            {
                Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                Material mat = new Material(urpLit);
                Color c = isHot ? new Color(0.95f, 0.30f, 0.22f, 0.50f) : new Color(0.22f, 0.62f, 1.0f, 0.50f);
                // Configure URP Transparent surface so indicator is cleanly semi-transparent
                mat.SetFloat("_Surface", 1f);
                mat.SetFloat("_Blend", 0f);
                mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                mat.SetFloat("_ZWrite", 0f);
                mat.renderQueue = (int)RenderQueue.Transparent;
                mat.color = c;
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", c);
                rend.sharedMaterial = mat;
                rend.shadowCastingMode = ShadowCastingMode.Off;
                rend.enabled = false;
            }
        }

        WaterDispenserSlot slot = slotObj.GetComponent<WaterDispenserSlot>();
        if (slot == null)
        {
            slot = slotObj.AddComponent<WaterDispenserSlot>();
        }
        slot.Bind(this, isHot);
        return slot;
    }

    private void SetupCupStack()
    {
        if (cupTemplateTransform == null) return;

        // Keep original cup inactive as clean spawn template
        cupTemplateTransform.gameObject.SetActive(false);

        remainingCups = Mathf.Max(1, initialCupCount);
        visualStackCups.Clear();

        Vector3 baseLocalPos = cupDispenserPoint != null
            ? cupDispenserPoint.localPosition
            : cupTemplateTransform.localPosition;
        Quaternion baseLocalRot = cupTemplateTransform.localRotation;
        Vector3 baseLocalScale = cupTemplateTransform.localScale;

        // Create interactable wrapper on the side cup stack
        GameObject stackRoot = new GameObject("WaterDispenser_CupStack");
        stackRoot.transform.SetParent(transform, false);
        stackRoot.transform.localPosition = baseLocalPos;
        stackRoot.transform.localRotation = baseLocalRot;
        stackRoot.transform.localScale = Vector3.one;

        // Populate visual stacked cups (bottom-most at index 0)
        for (int i = 0; i < remainingCups; i++)
        {
            GameObject visualCup = Instantiate(cupTemplateTransform.gameObject, transform);
            visualCup.name = $"StackedCup_{i + 1:00}";
            visualCup.transform.localPosition = baseLocalPos + new Vector3(0f, 0f, i * stackCupLocalZSpacing);
            visualCup.transform.localRotation = baseLocalRot;
            visualCup.transform.localScale = baseLocalScale;
            visualCup.SetActive(true);
            visualCup.isStatic = false;

            // Hide liquid inside empty stacked cups
            Transform liq = visualCup.transform.Find("WaterDispenser_CupLiquid");
            if (liq != null) liq.gameObject.SetActive(false);

            // Remove any colliders on individual visual cups so the stack root owns interaction cleanly
            foreach (Collider col in visualCup.GetComponentsInChildren<Collider>(true))
            {
                Destroy(col);
            }

            visualStackCups.Add(visualCup.transform);
        }

        // Generous collider covering the cup stack area so grabbing is easy in both Desktop & VR
        BoxCollider stackCol = stackRoot.AddComponent<BoxCollider>();
        float stackLocalHeight = 0.00088f + Mathf.Max(0, remainingCups - 1) * stackCupLocalZSpacing;
        stackCol.center = new Vector3(0f, 0f, stackLocalHeight * 0.5f);
        stackCol.size = new Vector3(0.00145f, 0.00145f, stackLocalHeight * 1.2f);

        stackRoot.AddComponent<XRSimpleInteractable>();
        cupStackInteractable = stackRoot.AddComponent<WaterDispenserCupStack>();
        cupStackInteractable.Bind(this);
        RefreshCupStackHighlightRenderers();
    }

    private void RefreshCupStackHighlightRenderers()
    {
        if (cupStackInteractable == null) return;

        var rends = new List<Renderer>();
        for (int i = 0; i < visualStackCups.Count; i++)
        {
            Transform cupTr = visualStackCups[i];
            if (cupTr == null) continue;
            Renderer r = cupTr.GetComponent<Renderer>();
            if (r != null) rends.Add(r);
        }
        cupStackInteractable.SetHighlightRenderers(rends.ToArray());
    }

    private void SetupParticles()
    {
        // Hot tap steam (lighter than the cup steam, using the same coffee-machine cube animation)
        Transform steamAnchor = steamSpawnPointHot != null ? steamSpawnPointHot : streamHotTransform;
        if (steamAnchor != null)
        {
            hotTapSteam = CreateSteamParticles(
                steamAnchor,
                "HotTap_Steam",
                worldOffset: Vector3.zero,
                rateOverTime: 3.2f,
                startSizeMin: 0.016f,
                startSizeMax: 0.028f,
                startSpeedMin: 0.04f,
                startSpeedMax: 0.085f,
                startLifetime: 1.0f,
                alpha: 0.55f);
            SetParticleEmission(hotTapSteam, false);
        }

        // Tray / Overflow splash droplets for Cold & Hot taps
        if (cupFillPointCold != null)
        {
            splashCold = CreateSplashParticles(cupFillPointCold, "OverflowSplash_Cold");
            SetParticleEmission(splashCold, false);
        }
        if (cupFillPointHot != null)
        {
            splashHot = CreateSplashParticles(cupFillPointHot, "OverflowSplash_Hot");
            SetParticleEmission(splashHot, false);
        }
    }

    private static void SetParticleEmission(ParticleSystem ps, bool active)
    {
        if (ps == null) return;
        var emission = ps.emission;
        if (emission.enabled != active)
        {
            emission.enabled = active;
        }
        if (active && !ps.isPlaying)
        {
            ps.Play();
        }
    }

    private static ParticleSystem CreateSteamParticles(
        Transform parent,
        string name,
        Vector3 worldOffset,
        float rateOverTime,
        float startSizeMin,
        float startSizeMax,
        float startSpeedMin,
        float startSpeedMax,
        float startLifetime,
        float alpha)
    {
        GameObject psObj = new GameObject(name);
        psObj.transform.position = parent.position + worldOffset;
        psObj.transform.rotation = Quaternion.Euler(-90f, 0f, 0f); // Emit straight up (+Y)
        psObj.transform.localScale = Vector3.one;
        psObj.transform.SetParent(parent, true);

        ParticleSystem ps = psObj.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.duration = 2f;
        main.loop = true;
        main.playOnAwake = false;
        // CRITICAL: water_dispenser has scale 137 so child localScale is tiny.
        // Hierarchy scaling uses lossyScale (1,1,1) instead of localScale.
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startLifetime = new ParticleSystem.MinMaxCurve(startLifetime * 0.75f, startLifetime);
        main.startSpeed = new ParticleSystem.MinMaxCurve(startSpeedMin, startSpeedMax);
        main.startSize = new ParticleSystem.MinMaxCurve(startSizeMin, startSizeMax);
        main.startRotation3D = true;
        main.startRotationX = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startRotationY = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startRotationZ = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startColor = new Color(1f, 1f, 1f, alpha);
        main.gravityModifier = -0.02f;
        main.maxParticles = 60;

        var emission = ps.emission;
        emission.enabled = false;
        emission.rateOverTime = rateOverTime;

        var shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 30f;
        shape.radius = 0.032f;

        var rotOverLifetime = ps.rotationOverLifetime;
        rotOverLifetime.enabled = true;
        rotOverLifetime.separateAxes = true;
        rotOverLifetime.x = new ParticleSystem.MinMaxCurve(-1.2f, 1.2f);
        rotOverLifetime.y = new ParticleSystem.MinMaxCurve(-1.5f, 1.5f);
        rotOverLifetime.z = new ParticleSystem.MinMaxCurve(-1.2f, 1.2f);

        var sizeOverLifetime = ps.sizeOverLifetime;
        sizeOverLifetime.enabled = true;
        AnimationCurve sizeCurve = new AnimationCurve(
            new Keyframe(0f, 0.25f),
            new Keyframe(0.25f, 1.0f),
            new Keyframe(0.75f, 0.85f),
            new Keyframe(1f, 0.0f));
        sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, sizeCurve);

        var colorOverLifetime = ps.colorOverLifetime;
        colorOverLifetime.enabled = true;
        Gradient grad = new Gradient();
        grad.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[]
            {
                new GradientAlphaKey(0f, 0f),
                new GradientAlphaKey(1f, 0.15f),
                new GradientAlphaKey(0.8f, 0.70f),
                new GradientAlphaKey(0f, 1f)
            });
        colorOverLifetime.color = new ParticleSystem.MinMaxGradient(grad);

        var noise = ps.noise;
        noise.enabled = true;
        noise.strength = 0.05f;
        noise.frequency = 0.9f;

        var renderer = ps.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Mesh;
        renderer.mesh = GetParticleCubeMesh();
        renderer.sharedMaterial = GetSteamMaterial();
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;

        return ps;
    }

    private static ParticleSystem CreateSplashParticles(Transform anchor, string name)
    {
        GameObject psObj = new GameObject(name);
        psObj.transform.position = anchor.position + Vector3.up * 0.12f;
        psObj.transform.rotation = Quaternion.Euler(-90f, 0f, 0f);
        psObj.transform.localScale = Vector3.one;
        psObj.transform.SetParent(anchor, true);

        ParticleSystem ps = psObj.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.loop = true;
        main.playOnAwake = false;
        // CRITICAL: water_dispenser has scale 137 so child localScale is tiny.
        // Hierarchy scaling keeps splash droplets at true world-space size.
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.35f, 0.65f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.45f, 0.85f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.012f, 0.022f);
        main.startColor = new Color(0.65f, 0.88f, 1.0f, 0.95f);
        main.gravityModifier = 0.95f;
        main.maxParticles = 80;

        var emission = ps.emission;
        emission.rateOverTime = 38f;
        emission.enabled = false;

        var shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 58f;
        shape.radius = 0.042f;

        var renderer = ps.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Mesh;
        renderer.mesh = GetParticleCubeMesh();
        renderer.sharedMaterial = GetWaterParticleMaterial();
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;

        return ps;
    }

    private static Mesh GetParticleCubeMesh()
    {
        if (cachedParticleCubeMesh != null) return cachedParticleCubeMesh;
        GameObject tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cachedParticleCubeMesh = tmp.GetComponent<MeshFilter>().sharedMesh;
        Destroy(tmp);
        return cachedParticleCubeMesh;
    }

    private static Material GetSteamMaterial()
    {
        if (cachedSteamMaterial != null) return cachedSteamMaterial;

        Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (shader == null) shader = Shader.Find("Particles/Standard Unlit");
        if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");

        cachedSteamMaterial = new Material(shader) { name = "WaterDispenser_SteamMat" };
        cachedSteamMaterial.SetColor("_BaseColor", Color.white);
        cachedSteamMaterial.SetColor("_Color", Color.white);
        if (cachedSteamMaterial.HasProperty("_Surface"))
        {
            cachedSteamMaterial.SetFloat("_Surface", 1f); // Transparent
            cachedSteamMaterial.SetFloat("_Blend", 0f);   // Alpha
            cachedSteamMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            cachedSteamMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            cachedSteamMaterial.SetInt("_ZWrite", 0);
            cachedSteamMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            cachedSteamMaterial.renderQueue = 3000;
        }
        return cachedSteamMaterial;
    }

    private static Material GetWaterParticleMaterial()
    {
        if (cachedWaterParticleMaterial != null) return cachedWaterParticleMaterial;

        Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (shader == null) shader = Shader.Find("Particles/Standard Unlit");
        if (shader == null) shader = Shader.Find("Universal Render Pipeline/Lit");

        cachedWaterParticleMaterial = new Material(shader) { name = "WaterDispenser_DropletMat" };
        Color col = new Color(0.68f, 0.90f, 1.0f, 0.95f);
        cachedWaterParticleMaterial.SetColor("_BaseColor", col);
        cachedWaterParticleMaterial.SetColor("_Color", col);
        if (cachedWaterParticleMaterial.HasProperty("_Surface"))
        {
            cachedWaterParticleMaterial.SetFloat("_Surface", 1f);
            cachedWaterParticleMaterial.SetFloat("_Blend", 0f);
            cachedWaterParticleMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            cachedWaterParticleMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            cachedWaterParticleMaterial.SetInt("_ZWrite", 0);
            cachedWaterParticleMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            cachedWaterParticleMaterial.renderQueue = 3000;
        }
        return cachedWaterParticleMaterial;
    }
}
