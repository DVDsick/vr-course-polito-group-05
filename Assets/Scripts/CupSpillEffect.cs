using System;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Shared impact-splash and tilt-spill behavior for both WaterCup and CoffeeCup:
/// - Matches droplet color automatically to the cup's liquid material (blue for water, brown for coffee)
/// - Emits a splash burst and loses liquid proportionally on medium/hard collisions
/// - Continuously spills excess liquid when tilted (40°-85°) and drains completely when tipped over (>85°),
///   while skipping intentional drinking animations
/// - Plays optional splash AudioClip with cooldown and intensity-scaled volume
/// </summary>
public class CupSpillEffect : MonoBehaviour
{
    [Header("Impact Splash")]
    [SerializeField] private float minImpactSpeed = 1.4f;
    [SerializeField] private float maxImpactSpeed = 7.0f;
    [SerializeField] private float minImpactSpill = 0.12f;
    [SerializeField] private float maxImpactSpill = 0.65f;
    [SerializeField] private float impactSplashCooldown = 0.22f;

    [Header("Tilt / Tip-Over Spill")]
    [Tooltip("Tilt angle (degrees from upright) where gentle spilling begins.")]
    [SerializeField] private float partialSpillStartAngle = 40f;
    [Tooltip("Tilt angle (degrees from upright) where the cup drains completely.")]
    [SerializeField] private float fullSpillAngle = 85f;
    [SerializeField] private float tiltSplashAudioCooldown = 0.50f;

    private Func<float> getFillAmount;
    private Action<float> setFillAmount;
    private Func<bool> isDrinking;
    private Func<bool> isHeldDesktop;
    private AudioSource audioSource;
    private AudioClip splashClip;
    private Color liquidColor = new Color(0.313f, 0.774f, 0.982f, 0.85f);
    private float rimLocalZ = 0.00088f;
    private float rimLocalRadius = 0.00032f;

    private ParticleSystem spillParticles;
    private float nextImpactSfxTime;
    private float nextTiltSfxTime;
    private float tiltEmitAccumulator;
    private bool initialized;

    private static Mesh cachedDropletMesh;
    private static Material cachedDropletMaterial;
    private static readonly System.Collections.Generic.Dictionary<AudioClip, AudioClip> cachedTrimmedSplashClips
        = new System.Collections.Generic.Dictionary<AudioClip, AudioClip>();

    /// <summary>
    /// Extracts only the first splash burst (default 0.20s -> 0.80s) from a longer spill recording,
    /// applies a short fade-out, and normalizes its peak so it plays crisply and instantaneously.
    /// Cached per source clip so all cups share one runtime AudioClip.
    /// </summary>
    public static AudioClip GetOrCreateFirstSplashClip(
        AudioClip sourceClip,
        float trimStartSeconds = 0.20f,
        float trimEndSeconds = 0.80f,
        float targetPeak = 0.85f)
    {
        if (sourceClip == null) return null;
        if (cachedTrimmedSplashClips.TryGetValue(sourceClip, out AudioClip cached) && cached != null)
        {
            return cached;
        }

        // Only trim if the source clip is longer than trimEndSeconds + 0.15s
        if (sourceClip.length <= trimEndSeconds + 0.15f)
        {
            cachedTrimmedSplashClips[sourceClip] = sourceClip;
            return sourceClip;
        }

        int ch = sourceClip.channels;
        int freq = sourceClip.frequency;
        int totalSamples = sourceClip.samples;
        if (ch <= 0 || freq <= 0 || totalSamples <= 0) return sourceClip;

        float[] raw = new float[totalSamples * ch];
        if (!sourceClip.GetData(raw, 0))
        {
            cachedTrimmedSplashClips[sourceClip] = sourceClip;
            return sourceClip;
        }

        int startSample = Mathf.Clamp(Mathf.FloorToInt(trimStartSeconds * freq), 0, totalSamples - 1);
        int endSample = Mathf.Clamp(Mathf.FloorToInt(trimEndSeconds * freq), startSample + 1, totalSamples);
        int keptSamples = endSample - startSample;
        if (keptSamples <= freq / 20)
        {
            cachedTrimmedSplashClips[sourceClip] = sourceClip;
            return sourceClip;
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

        if (peak > 0.0001f && peak < targetPeak)
        {
            float gain = targetPeak / peak;
            for (int i = 0; i < trimmed.Length; i++)
            {
                trimmed[i] = Mathf.Clamp(trimmed[i] * gain, -1f, 1f);
            }
        }

        // Soft 40ms fade-out at the end to prevent any click
        int fadeSamples = Mathf.Min(Mathf.FloorToInt(0.04f * freq), keptSamples / 3);
        for (int s = 0; s < fadeSamples; s++)
        {
            float fade = 1f - (s / (float)fadeSamples);
            int sampleIdx = keptSamples - fadeSamples + s;
            for (int c = 0; c < ch; c++)
            {
                trimmed[sampleIdx * ch + c] *= fade;
            }
        }

        AudioClip runtimeClip = AudioClip.Create(
            sourceClip.name + "_FirstSplash",
            keptSamples,
            ch,
            freq,
            stream: false);
        runtimeClip.SetData(trimmed, 0);
        cachedTrimmedSplashClips[sourceClip] = runtimeClip;
        return runtimeClip;
    }

    public void Initialize(
        Func<float> fillGetter,
        Action<float> fillSetter,
        Func<bool> drinkingCheck,
        Func<bool> desktopHeldCheck,
        Transform liquidTransform,
        Color fallbackColor,
        AudioSource cupAudio,
        AudioClip splashAudioClip)
    {
        getFillAmount = fillGetter;
        setFillAmount = fillSetter;
        isDrinking = drinkingCheck;
        isHeldDesktop = desktopHeldCheck;
        audioSource = cupAudio;
        splashClip = GetOrCreateFirstSplashClip(splashAudioClip);
        liquidColor = ReadLiquidColor(liquidTransform, fallbackColor);

        if (TryGetComponent(out MeshFilter mf) && mf.sharedMesh != null)
        {
            Bounds b = mf.sharedMesh.bounds;
            rimLocalZ = b.max.z;
            rimLocalRadius = Mathf.Max(b.extents.x, b.extents.y) * 0.85f;
        }

        EnsureSpillParticleSystem();
        initialized = true;
    }

    private void Update()
    {
        if (!initialized || getFillAmount == null || setFillAmount == null) return;

        float fill = getFillAmount();
        if (fill <= 0.005f) return;
        if (isDrinking != null && isDrinking()) return;
        if (isHeldDesktop != null && isHeldDesktop()) return;

        // In both water_dispenser.fbx and distributore_caffe_v2.fbx, cup local +Z points UP (transform.forward)
        Vector3 cupUp = transform.forward;
        float tiltAngle = Vector3.Angle(cupUp, Vector3.up);
        if (tiltAngle < partialSpillStartAngle) return;

        float spilledDelta = 0f;
        bool isFullTipOver = tiltAngle >= fullSpillAngle;

        if (!isFullTipOver)
        {
            // Slightly/moderately tilted: only spill liquid above what the tilted rim can hold
            float maxRetainedFill = Mathf.InverseLerp(fullSpillAngle, partialSpillStartAngle, tiltAngle);
            if (fill > maxRetainedFill + 0.002f)
            {
                float tiltT = Mathf.InverseLerp(partialSpillStartAngle, fullSpillAngle, tiltAngle);
                float drainRate = Mathf.Lerp(0.28f, 0.95f, tiltT);
                float nextFill = Mathf.Max(maxRetainedFill, fill - drainRate * Time.deltaTime);
                spilledDelta = fill - nextFill;
                setFillAmount(nextFill);
            }
        }
        else
        {
            // Tipped on its side or upside down: drain completely to 0
            float overT = Mathf.InverseLerp(fullSpillAngle, 145f, tiltAngle);
            float drainRate = Mathf.Lerp(1.1f, 2.2f, overT);
            float nextFill = Mathf.Max(0f, fill - drainRate * Time.deltaTime);
            spilledDelta = fill - nextFill;
            setFillAmount(nextFill);
        }

        if (spilledDelta > 0.0001f)
        {
            EmitTiltDroplets(cupUp, isFullTipOver, spilledDelta);

            if (splashClip != null && audioSource != null && Time.time >= nextTiltSfxTime)
            {
                float vol = isFullTipOver ? 0.65f : 0.35f;
                audioSource.PlayOneShot(splashClip, vol);
                nextTiltSfxTime = Time.time + tiltSplashAudioCooldown;
            }
        }
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (!initialized || getFillAmount == null || setFillAmount == null) return;
        if (isHeldDesktop != null && isHeldDesktop()) return;

        float fill = getFillAmount();
        if (fill <= 0.02f) return;

        float impactSpeed = collision.relativeVelocity.magnitude;
        if (impactSpeed < minImpactSpeed) return;

        float t = Mathf.InverseLerp(minImpactSpeed, maxImpactSpeed, impactSpeed);
        float spillFraction = Mathf.Lerp(minImpactSpill, maxImpactSpill, t);
        float nextFill = Mathf.Max(0f, fill - spillFraction);
        setFillAmount(nextFill);

        Vector3 splashOrigin = transform.TransformPoint(new Vector3(0f, 0f, rimLocalZ));
        Vector3 splashNormal = collision.contactCount > 0 ? collision.GetContact(0).normal : Vector3.up;
        EmitImpactBurst(splashOrigin, splashNormal, t, fill);

        if (splashClip != null && audioSource != null && Time.time >= nextImpactSfxTime)
        {
            audioSource.PlayOneShot(splashClip, Mathf.Lerp(0.45f, 1.0f, t));
            nextImpactSfxTime = Time.time + impactSplashCooldown;
        }
    }

    private void EmitImpactBurst(Vector3 origin, Vector3 contactNormal, float intensity, float fillBeforeImpact)
    {
        EnsureSpillParticleSystem();
        if (spillParticles == null) return;

        int count = Mathf.RoundToInt(Mathf.Lerp(10f, 34f, intensity) * Mathf.Lerp(0.45f, 1f, fillBeforeImpact));
        Vector3 baseDir = (contactNormal + Vector3.up * 0.65f).normalized;

        for (int i = 0; i < count; i++)
        {
            Vector3 dir = (baseDir + UnityEngine.Random.insideUnitSphere * 0.85f).normalized;
            float speed = UnityEngine.Random.Range(0.55f, 1.45f) * Mathf.Lerp(0.65f, 1.25f, intensity);
            float size = UnityEngine.Random.Range(0.009f, 0.020f);

            var emitParams = new ParticleSystem.EmitParams
            {
                position = origin + UnityEngine.Random.insideUnitSphere * 0.025f,
                velocity = dir * speed,
                startSize = size,
                startLifetime = UnityEngine.Random.Range(0.32f, 0.68f),
                startColor = liquidColor
            };
            spillParticles.Emit(emitParams, 1);
        }
    }

    private void EmitTiltDroplets(Vector3 cupUp, bool isFullTipOver, float spilledDelta)
    {
        EnsureSpillParticleSystem();
        if (spillParticles == null) return;

        float rate = isFullTipOver ? 42f : 18f;
        tiltEmitAccumulator += rate * Time.deltaTime;
        int emitCount = Mathf.FloorToInt(tiltEmitAccumulator);
        if (emitCount <= 0) return;
        tiltEmitAccumulator -= emitCount;

        // Find the lowest point on the cup rim along the tilt direction
        Vector3 rimCenter = transform.TransformPoint(new Vector3(0f, 0f, rimLocalZ));
        Vector3 downAlongRimPlane = Vector3.ProjectOnPlane(Vector3.down, cupUp);
        if (downAlongRimPlane.sqrMagnitude > 0.0001f)
        {
            downAlongRimPlane.Normalize();
        }
        else
        {
            downAlongRimPlane = transform.right;
        }

        float worldRimRadius = rimLocalRadius * Mathf.Abs(transform.lossyScale.x);
        Vector3 pourEdge = rimCenter + downAlongRimPlane * worldRimRadius;

        for (int i = 0; i < emitCount; i++)
        {
            Vector3 vel = downAlongRimPlane * UnityEngine.Random.Range(0.18f, 0.45f)
                        + Vector3.down * UnityEngine.Random.Range(0.08f, 0.25f)
                        + UnityEngine.Random.insideUnitSphere * 0.12f;

            var emitParams = new ParticleSystem.EmitParams
            {
                position = pourEdge + UnityEngine.Random.insideUnitSphere * 0.012f,
                velocity = vel,
                startSize = UnityEngine.Random.Range(0.008f, 0.016f),
                startLifetime = UnityEngine.Random.Range(0.30f, 0.60f),
                startColor = liquidColor
            };
            spillParticles.Emit(emitParams, 1);
        }
    }

    private void EnsureSpillParticleSystem()
    {
        if (spillParticles != null) return;

        GameObject psObj = new GameObject("Cup_SpillParticles");
        psObj.transform.position = transform.position;
        psObj.transform.rotation = Quaternion.identity;
        psObj.transform.localScale = Vector3.one;
        psObj.transform.SetParent(transform, true);

        spillParticles = psObj.AddComponent<ParticleSystem>();
        spillParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = spillParticles.main;
        main.loop = false;
        main.playOnAwake = false;
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.gravityModifier = 1.0f;
        main.startColor = liquidColor;
        main.maxParticles = 120;

        var emission = spillParticles.emission;
        emission.enabled = false; // Emitted explicitly via Emit()

        var sizeOverLifetime = spillParticles.sizeOverLifetime;
        sizeOverLifetime.enabled = true;
        AnimationCurve curve = new AnimationCurve(
            new Keyframe(0f, 1f),
            new Keyframe(0.75f, 0.85f),
            new Keyframe(1f, 0.15f));
        sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, curve);

        var renderer = spillParticles.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Mesh;
        renderer.mesh = GetDropletMesh();
        renderer.sharedMaterial = GetDropletMaterial();
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
    }

    private static Color ReadLiquidColor(Transform liquidTr, Color fallback)
    {
        if (liquidTr != null && liquidTr.TryGetComponent(out Renderer rend) && rend.sharedMaterial != null)
        {
            Material mat = rend.sharedMaterial;
            Color c = mat.HasProperty("_BaseColor")
                ? mat.GetColor("_BaseColor")
                : (mat.HasProperty("_Color") ? mat.GetColor("_Color") : fallback);
            c.a = Mathf.Clamp(c.a, 0.85f, 1f);
            return c;
        }
        return fallback;
    }

    private static Mesh GetDropletMesh()
    {
        if (cachedDropletMesh != null) return cachedDropletMesh;
        GameObject tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cachedDropletMesh = tmp.GetComponent<MeshFilter>().sharedMesh;
        Destroy(tmp);
        return cachedDropletMesh;
    }

    private static Material GetDropletMaterial()
    {
        if (cachedDropletMaterial != null) return cachedDropletMaterial;

        Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (shader == null) shader = Shader.Find("Particles/Standard Unlit");
        if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");

        cachedDropletMaterial = new Material(shader) { name = "Runtime_CupSpillDroplet_Mat" };
        cachedDropletMaterial.SetColor("_BaseColor", Color.white);
        cachedDropletMaterial.SetColor("_Color", Color.white);
        if (cachedDropletMaterial.HasProperty("_Surface"))
        {
            cachedDropletMaterial.SetFloat("_Surface", 1f);
            cachedDropletMaterial.SetFloat("_Blend", 0f);
            cachedDropletMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            cachedDropletMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            cachedDropletMaterial.SetInt("_ZWrite", 0);
            cachedDropletMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            cachedDropletMaterial.renderQueue = 3000;
        }
        return cachedDropletMaterial;
    }
}
