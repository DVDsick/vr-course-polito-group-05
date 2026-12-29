using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Orchestrates the interactive Coffee Machine (distributore_caffe_v2):
/// - Press CoffeeMachine_Button (VR or Desktop)
/// - Plays brewing audio
/// - Drops a fresh cup into the open niche with a subtle bounce
/// - Pours coffee stream from CoffeeMachine_Nozzle while filling CoffeeMachine_Liquid
/// - Blinks CoffeeMachine_LED during brewing and holds solid green when ready
/// - Emits steam during pouring (+ gentle continuous steam on the hot cup)
/// - Updates a World-Space TMP status display in English on Display_TextAnchor
/// - Unlocks the cup as a grabbable, drinkable object (F on Desktop, bring to mouth in VR)
/// </summary>
public class CoffeeMachineController : MonoBehaviour
{
    public enum MachineState
    {
        Ready,
        DroppingCup,
        Brewing,
        CoffeeReady
    }

    [Header("Hierarchy References (Auto-discovered if empty)")]
    [SerializeField] private Transform bodyTransform;
    [SerializeField] private Transform buttonTransform;
    [SerializeField] private Transform cupTemplateTransform;
    [SerializeField] private Transform ledTransform;
    [SerializeField] private Transform nozzleTransform;
    [SerializeField] private Transform streamTransform;
    [SerializeField] private Transform cupSpawnPoint;
    [SerializeField] private Transform displayTextAnchor;
    [SerializeField] private Transform steamSpawnPoint;

    [Header("Timing (seconds)")]
    [SerializeField] private float cupDropDuration = 0.42f;
    [SerializeField] private float streamExtendDuration = 0.25f;
    [SerializeField] private float brewFillDuration = 4.2f;
    [SerializeField] private float streamRetractDuration = 0.2f;
    [SerializeField] private float enjoyMessageDuration = 1.6f;
    [SerializeField] private float takeCupFlashDuration = 1.4f;

    [Header("Display Status (English)")]
    [SerializeField] private TMP_FontAsset displayFont;
    [SerializeField] private string readyText = "READY";
    [SerializeField] private string brewingPrefix = "BREWING";
    [SerializeField] private string coffeeReadyText = "COFFEE READY";
    [SerializeField] private string takeCupText = "TAKE CUP";
    [SerializeField] private string enjoyText = "ENJOY!";

    [Header("LED Colors")]
    [SerializeField] private Color ledStandbyColor = new Color(0.10f, 0.45f, 0.16f, 1f);
    [SerializeField] private Color ledStandbyEmission = new Color(0.08f, 0.40f, 0.14f, 1f);
    [SerializeField] private Color ledBrewingColor = new Color(1.00f, 0.65f, 0.08f, 1f);
    [SerializeField] private Color ledBrewingEmission = new Color(1.80f, 1.00f, 0.10f, 1f);
    [SerializeField] private Color ledReadyColor = new Color(0.18f, 0.95f, 0.30f, 1f);
    [SerializeField] private Color ledReadyEmission = new Color(0.25f, 1.75f, 0.40f, 1f);
    [SerializeField] private Color ledAlertColor = new Color(0.95f, 0.20f, 0.15f, 1f);
    [SerializeField] private Color ledAlertEmission = new Color(1.60f, 0.25f, 0.15f, 1f);
    [SerializeField] private float ledBlinkFrequency = 4.5f;

    [Header("Display Screen Colors")]
    [SerializeField] private Color screenReadyColor = new Color(0.11f, 0.34f, 0.24f, 1f);
    [SerializeField] private Color screenBrewingColor = new Color(0.13f, 0.39f, 0.27f, 1f);
    [SerializeField] private Color screenDoneColor = new Color(0.15f, 0.44f, 0.30f, 1f);
    [SerializeField] private Color screenAlertColor = new Color(0.62f, 0.16f, 0.15f, 1f);
    [SerializeField] private Color screenTextColor = new Color(0.95f, 1.00f, 0.96f, 1f);

    [Header("Audio (Dedicated SFX Source)")]
    [SerializeField] private AudioSource sfxAudioSource;
    [SerializeField] private AudioMixerGroup sfxMixerGroup;
    [SerializeField] private AudioClip buttonPressClip;
    [Tooltip("Trim leading silence from buttonPressClip (e.g. 0.18s for tastiero_cassaforte.mp3).")]
    [Min(0f)]
    [SerializeField] private float buttonPressTrimStart = 0.18f;
    [SerializeField] private AudioClip cupDropClip;
    [SerializeField] private AudioClip brewingClip;
    [SerializeField] private AudioClip readyChimeClip;
    [SerializeField] private AudioClip errorBeepClip;
    [SerializeField] private AudioClip cupDrinkClip;
    [Tooltip("Optional splash SFX when a coffee cup collides or spills.")]
    [SerializeField] private AudioClip cupSplashClip;

    [Header("Cup Management")]
    [SerializeField] private int maxActiveCups = 4;

    private MachineState state = MachineState.Ready;
    private Renderer ledRenderer;
    private MaterialPropertyBlock ledPropertyBlock;
    private TextMeshProUGUI displayTmp;
    private Image displayBgImage;
    private ParticleSystem machineSteam;
    private AudioSource buttonAudioSource;
    private Vector3 streamBaseLocalPosition = Vector3.zero;
    private Vector3 streamBaseLocalScale = Vector3.one;
    private float streamUnitWorldLength = 0.2225f;
    private float cupBottomToLiquidMinY = 0.005f;
    private float cupBottomToLiquidMaxY = 0.0986f;
    private CoffeeCup activeNicheCup;
    private readonly List<CoffeeCup> spawnedCups = new List<CoffeeCup>();
    private Coroutine brewCoroutine;
    private Coroutine tempBannerCoroutine;
    private bool isAlertFlashing;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
    private static Mesh cachedSteamCubeMesh;
    private static Material cachedSteamMaterial;

    public MachineState CurrentState => state;
    public Vector3 MachineFrontWorld
    {
        get
        {
            if (displayTextAnchor != null && bodyTransform != null)
            {
                Renderer bodyRend = bodyTransform.GetComponent<Renderer>();
                if (bodyRend != null)
                {
                    Vector3 dir = displayTextAnchor.position - bodyRend.bounds.center;
                    dir.y = 0f;
                    if (dir.sqrMagnitude > 0.001f)
                    {
                        // Snap to dominant horizontal axis (e.g., +X)
                        return Mathf.Abs(dir.x) >= Mathf.Abs(dir.z)
                            ? new Vector3(Mathf.Sign(dir.x), 0f, 0f)
                            : new Vector3(0f, 0f, Mathf.Sign(dir.z));
                    }
                }
            }
            return Vector3.right;
        }
    }

    private void Awake()
    {
        AutoDiscoverReferences();
        SetupAudioSource();
        SetupButton();
        SetupLed();
        SetupStream();
        SetupCupTemplate();
        SetupDisplayUI();
        SetupMachineSteam();

        SetState(MachineState.Ready);
    }

    private void Update()
    {
        UpdateLedVisuals();
    }

    public void PressButton()
    {
        PlayButtonClickInstant();

        if (state == MachineState.DroppingCup || state == MachineState.Brewing)
        {
            return;
        }

        if (state == MachineState.CoffeeReady)
        {
            PlayOneShot(errorBeepClip, 0.75f);
            ShowTemporaryBanner(takeCupText, screenAlertColor, takeCupFlashDuration, flashLedAlert: true);
            return;
        }

        if (brewCoroutine != null)
        {
            StopCoroutine(brewCoroutine);
        }
        brewCoroutine = StartCoroutine(BrewSequenceRoutine());
    }

    private IEnumerator BrewSequenceRoutine()
    {
        StopTempBanner();
        SetState(MachineState.DroppingCup);

        // 1. Spawn and drop a fresh cup from nozzle height down onto Cup_SpawnPoint
        CoffeeCup cup = SpawnFreshCup();
        activeNicheCup = cup;
        PlayOneShot(cupDropClip, 0.9f);

        Vector3 targetPos = cupSpawnPoint != null ? cupSpawnPoint.position : cupTemplateTransform.position;
        Vector3 dropStartPos = targetPos + Vector3.up * 0.22f;
        cup.transform.position = dropStartPos;

        float elapsed = 0f;
        while (elapsed < cupDropDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / Mathf.Max(0.05f, cupDropDuration));
            // Gravity fall + small plastic bounce at the end
            float heightFactor = EvaluateBounceFall(t);
            cup.transform.position = Vector3.Lerp(targetPos, dropStartPos, heightFactor);
            yield return null;
        }
        cup.transform.position = targetPos;

        // 2. Start brewing audio, steam, and extend coffee stream all the way down to the cup bottom
        SetState(MachineState.Brewing);
        StartBrewingLoopAudio();
        SetMachineSteamActive(true);

        float nozzleStreamTopY = streamTransform != null ? streamTransform.position.y : targetPos.y + 0.24f;
        float liquidMinY = targetPos.y + cupBottomToLiquidMinY;
        float liquidMaxY = targetPos.y + cupBottomToLiquidMaxY;
        float maxStreamLen = Mathf.Max(0.05f, nozzleStreamTopY - liquidMinY);

        if (streamTransform != null)
        {
            streamTransform.localPosition = streamBaseLocalPosition;
            streamTransform.gameObject.SetActive(true);
            elapsed = 0f;
            while (elapsed < streamExtendDuration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / Mathf.Max(0.05f, streamExtendDuration));
                SetStreamWorldLength(maxStreamLen * t, 1f);
                yield return null;
            }
        }

        // 3. Fill cup liquid smoothly while updating animated dots on the green display and shortening stream to meet rising surface
        elapsed = 0f;
        int lastDotCount = -1;
        while (elapsed < brewFillDuration)
        {
            elapsed += Time.deltaTime;
            float progress = Mathf.Clamp01(elapsed / Mathf.Max(0.2f, brewFillDuration));

            cup.SetFillAmount(progress);

            if (streamTransform != null)
            {
                float currentSurfaceY = Mathf.Lerp(liquidMinY, liquidMaxY, progress);
                float currentLen = Mathf.Max(0.04f, nozzleStreamTopY - currentSurfaceY);
                // Taper stream thickness during the final 25% of pouring (1.0 -> 0.45)
                float taper = progress > 0.75f
                    ? Mathf.Lerp(1f, 0.45f, Mathf.SmoothStep(0f, 1f, (progress - 0.75f) / 0.25f))
                    : 1f;
                float shimmer = 0.88f + 0.16f * Mathf.Sin(Time.time * 28f);
                SetStreamWorldLength(currentLen, shimmer * taper);
            }

            int dotCount = (Mathf.FloorToInt(elapsed * 2.5f) % 3) + 1;
            if (dotCount != lastDotCount)
            {
                lastDotCount = dotCount;
                SetDisplayContent(brewingPrefix + new string('.', dotCount), screenBrewingColor);
            }
            yield return null;
        }

        cup.SetFillAmount(1f);

        // 4. Detach stream from nozzle and fall downward into the cup
        if (streamTransform != null)
        {
            float endLen = Mathf.Max(0.04f, nozzleStreamTopY - liquidMaxY);
            Vector3 startWorldPos = streamTransform.position;
            elapsed = 0f;
            while (elapsed < streamRetractDuration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / Mathf.Max(0.05f, streamRetractDuration));
                // Move top of stream down toward liquid surface while shrinking length and tapering 0.45 -> 0.20
                float fallDist = endLen * t;
                streamTransform.position = startWorldPos - Vector3.up * fallDist;
                SetStreamWorldLength(endLen * (1f - t), Mathf.Lerp(0.45f, 0.20f, t));
                yield return null;
            }
            streamTransform.gameObject.SetActive(false);
            streamTransform.localPosition = streamBaseLocalPosition;
        }

        StopBrewingLoopAudio();
        SetMachineSteamActive(false);

        // 5. Coffee is ready: solid green LED, chime, enable cup grab & drink
        SetState(MachineState.CoffeeReady);
        PlayOneShot(readyChimeClip, 0.9f);
        cup.SetGrabbable(true);

        brewCoroutine = null;
    }

    private void OnCupRemovedFromNiche(CoffeeCup cup)
    {
        if (activeNicheCup != cup) return;
        activeNicheCup = null;

        if (state == MachineState.CoffeeReady)
        {
            SetState(MachineState.Ready);
            ShowTemporaryBanner(enjoyText, screenDoneColor, enjoyMessageDuration, flashLedAlert: false);
        }
    }

    private CoffeeCup SpawnFreshCup()
    {
        // Clean up oldest cup if we exceed maxActiveCups
        spawnedCups.RemoveAll(c => c == null);
        while (spawnedCups.Count >= Mathf.Max(1, maxActiveCups))
        {
            CoffeeCup oldest = spawnedCups[0];
            spawnedCups.RemoveAt(0);
            if (oldest != null)
            {
                if (activeNicheCup == oldest) activeNicheCup = null;
                Destroy(oldest.gameObject);
            }
        }

        GameObject cupObj = Instantiate(
            cupTemplateTransform.gameObject,
            cupSpawnPoint != null ? cupSpawnPoint.position : cupTemplateTransform.position,
            cupTemplateTransform.rotation);

        cupObj.name = "CoffeeCup_Instance";
        cupObj.transform.SetParent(null, true);
        cupObj.transform.localScale = cupTemplateTransform.lossyScale;
        cupObj.SetActive(true);

        // Gentle 3D white cube steam attached to the cup mouth
        ParticleSystem cupSteam = CreateSteamParticles(
            cupObj.transform,
            "Cup_Steam",
            worldOffset: Vector3.up * 0.105f,
            rateOverTime: 3.5f,
            startSizeMin: 0.014f,
            startSizeMax: 0.026f,
            startSpeedMin: 0.045f,
            startSpeedMax: 0.09f,
            startLifetime: 1.15f,
            alpha: 0.88f);

        CoffeeCup cupComp = cupObj.GetComponent<CoffeeCup>();
        if (cupComp == null)
        {
            cupComp = cupObj.AddComponent<CoffeeCup>();
        }

        Vector3 nichePos = cupSpawnPoint != null ? cupSpawnPoint.position : cupTemplateTransform.position;
        cupComp.Initialize(nichePos, cupSteam, cupDrinkClip, cupDropClip, cupSplashClip, sfxMixerGroup, OnCupRemovedFromNiche);

        spawnedCups.Add(cupComp);
        return cupComp;
    }

    private void SetState(MachineState nextState)
    {
        state = nextState;

        switch (state)
        {
            case MachineState.Ready:
                SetDisplayContent(readyText, screenReadyColor);
                ApplyLedColor(ledStandbyColor, ledStandbyEmission);
                break;
            case MachineState.DroppingCup:
            case MachineState.Brewing:
                SetDisplayContent($"{brewingPrefix}.", screenBrewingColor);
                break;
            case MachineState.CoffeeReady:
                SetDisplayContent(coffeeReadyText, screenDoneColor);
                ApplyLedColor(ledReadyColor, ledReadyEmission);
                break;
        }
    }

    private void UpdateLedVisuals()
    {
        if (ledRenderer == null) return;

        if (isAlertFlashing)
        {
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 18f);
            ApplyLedColor(
                Color.Lerp(Color.black, ledAlertColor, pulse),
                ledAlertEmission * pulse);
            return;
        }

        if (state == MachineState.DroppingCup || state == MachineState.Brewing)
        {
            float blink = 0.5f + 0.5f * Mathf.Sin(Time.time * ledBlinkFrequency * Mathf.PI * 2f);
            float intensity = Mathf.Lerp(0.12f, 1f, blink);
            ApplyLedColor(
                Color.Lerp(ledBrewingColor * 0.25f, ledBrewingColor, intensity),
                ledBrewingEmission * intensity);
        }
        else if (state == MachineState.CoffeeReady)
        {
            ApplyLedColor(ledReadyColor, ledReadyEmission);
        }
        else
        {
            ApplyLedColor(ledStandbyColor, ledStandbyEmission);
        }
    }

    private void ApplyLedColor(Color baseCol, Color emissionCol)
    {
        if (ledRenderer == null) return;
        if (ledPropertyBlock == null) ledPropertyBlock = new MaterialPropertyBlock();

        ledRenderer.GetPropertyBlock(ledPropertyBlock);
        ledPropertyBlock.SetColor(BaseColorId, baseCol);
        ledPropertyBlock.SetColor(ColorId, baseCol);
        ledPropertyBlock.SetColor(EmissionColorId, emissionCol);
        ledRenderer.SetPropertyBlock(ledPropertyBlock);
    }

    private void SetStreamWorldLength(float worldLengthMeters, float radiusScale)
    {
        if (streamTransform == null) return;
        float zScale = Mathf.Max(0f, worldLengthMeters / Mathf.Max(0.001f, streamUnitWorldLength));
        Vector3 s = streamBaseLocalScale;
        s.x = streamBaseLocalScale.x * radiusScale;
        s.y = streamBaseLocalScale.y * radiusScale;
        s.z = zScale;
        streamTransform.localScale = s;
    }

    private void ShowTemporaryBanner(string message, Color bgColor, float duration, bool flashLedAlert)
    {
        StopTempBanner();
        tempBannerCoroutine = StartCoroutine(TempBannerRoutine(message, bgColor, duration, flashLedAlert));
    }

    private void StopTempBanner()
    {
        if (tempBannerCoroutine != null)
        {
            StopCoroutine(tempBannerCoroutine);
            tempBannerCoroutine = null;
        }
        isAlertFlashing = false;
    }

    private IEnumerator TempBannerRoutine(string message, Color bgColor, float duration, bool flashLedAlert)
    {
        isAlertFlashing = flashLedAlert;
        SetDisplayContent(message, bgColor);
        yield return new WaitForSeconds(duration);
        isAlertFlashing = false;
        tempBannerCoroutine = null;
        SetState(state);
    }

    private void SetDisplayContent(string text, Color bgColor)
    {
        if (displayTmp != null) displayTmp.text = text;
        if (displayBgImage != null) displayBgImage.color = bgColor;
    }

    private void StartBrewingLoopAudio()
    {
        if (sfxAudioSource == null || brewingClip == null) return;
        sfxAudioSource.clip = brewingClip;
        sfxAudioSource.loop = true;
        sfxAudioSource.volume = 0.9f;
        sfxAudioSource.Play();
    }

    private void StopBrewingLoopAudio()
    {
        if (sfxAudioSource == null) return;
        if (sfxAudioSource.isPlaying && sfxAudioSource.clip == brewingClip)
        {
            sfxAudioSource.Stop();
            sfxAudioSource.loop = false;
            sfxAudioSource.clip = null;
        }
    }

    private void PlayButtonClickInstant()
    {
        if (buttonPressClip == null) return;
        if (buttonAudioSource == null)
        {
            PlayOneShot(buttonPressClip, 0.85f);
            return;
        }

        buttonAudioSource.Stop();
        buttonAudioSource.clip = buttonPressClip;
        buttonAudioSource.loop = false;
        buttonAudioSource.volume = 0.85f;
        float startOffset = Mathf.Clamp(buttonPressTrimStart, 0f, Mathf.Max(0f, buttonPressClip.length - 0.02f));
        buttonAudioSource.time = startOffset;
        buttonAudioSource.Play();
    }

    private void PlayOneShot(AudioClip clip, float volume)
    {
        if (sfxAudioSource != null && clip != null)
        {
            sfxAudioSource.PlayOneShot(clip, Mathf.Clamp01(volume));
        }
    }

    private void AutoDiscoverReferences()
    {
        if (bodyTransform == null) bodyTransform = transform.Find("CoffeeMachine_Body");
        if (buttonTransform == null) buttonTransform = transform.Find("CoffeeMachine_Button");
        if (cupTemplateTransform == null) cupTemplateTransform = transform.Find("CoffeeMachine_Cup");
        if (ledTransform == null) ledTransform = transform.Find("CoffeeMachine_LED");
        if (nozzleTransform == null) nozzleTransform = transform.Find("CoffeeMachine_Nozzle");
        if (streamTransform == null) streamTransform = transform.Find("CoffeeMachine_Stream");
        if (cupSpawnPoint == null) cupSpawnPoint = transform.Find("Cup_SpawnPoint");
        if (displayTextAnchor == null) displayTextAnchor = transform.Find("Display_TextAnchor");
        if (steamSpawnPoint == null) steamSpawnPoint = transform.Find("Steam_SpawnPoint");
    }

    private void SetupAudioSource()
    {
        if (sfxAudioSource == null)
        {
            Transform existing = transform.Find("CoffeeMachine_SFX");
            GameObject sfxGo = existing != null ? existing.gameObject : new GameObject("CoffeeMachine_SFX");
            if (existing == null)
            {
                sfxGo.transform.SetParent(transform, false);
                if (nozzleTransform != null)
                {
                    sfxGo.transform.position = nozzleTransform.position;
                }
            }

            sfxAudioSource = sfxGo.GetComponent<AudioSource>();
            if (sfxAudioSource == null)
            {
                sfxAudioSource = sfxGo.AddComponent<AudioSource>();
            }
        }

        sfxAudioSource.playOnAwake = false;
        sfxAudioSource.spatialBlend = 1f;
        sfxAudioSource.spatialize = true;
        sfxAudioSource.minDistance = 1.0f;
        sfxAudioSource.maxDistance = 10f;
        sfxAudioSource.rolloffMode = AudioRolloffMode.Linear;
        if (sfxMixerGroup != null)
        {
            sfxAudioSource.outputAudioMixerGroup = sfxMixerGroup;
        }

        // Dedicated AudioSource for instant trimmed button click (no leading silence)
        if (buttonAudioSource == null)
        {
            Transform existingBtnSfx = transform.Find("CoffeeMachine_ButtonSFX");
            GameObject btnSfxGo = existingBtnSfx != null ? existingBtnSfx.gameObject : new GameObject("CoffeeMachine_ButtonSFX");
            if (existingBtnSfx == null)
            {
                btnSfxGo.transform.SetParent(transform, false);
                if (buttonTransform != null) btnSfxGo.transform.position = buttonTransform.position;
            }
            buttonAudioSource = btnSfxGo.GetComponent<AudioSource>();
            if (buttonAudioSource == null) buttonAudioSource = btnSfxGo.AddComponent<AudioSource>();
            buttonAudioSource.playOnAwake = false;
            buttonAudioSource.spatialBlend = 1f;
            buttonAudioSource.spatialize = true;
            buttonAudioSource.minDistance = 1.0f;
            buttonAudioSource.maxDistance = 8f;
            buttonAudioSource.rolloffMode = AudioRolloffMode.Linear;
            if (sfxMixerGroup != null) buttonAudioSource.outputAudioMixerGroup = sfxMixerGroup;
        }
    }

    private void SetupButton()
    {
        if (buttonTransform == null) return;

        if (buttonTransform.GetComponent<Collider>() == null)
        {
            BoxCollider bc = buttonTransform.gameObject.AddComponent<BoxCollider>();
            MeshFilter mf = buttonTransform.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
            {
                bc.center = mf.sharedMesh.bounds.center;
                bc.size = mf.sharedMesh.bounds.size;
            }
        }

        if (buttonTransform.GetComponent<XRSimpleInteractable>() == null)
        {
            buttonTransform.gameObject.AddComponent<XRSimpleInteractable>();
        }

        CoffeeMachineButton btn = buttonTransform.GetComponent<CoffeeMachineButton>();
        if (btn == null)
        {
            btn = buttonTransform.gameObject.AddComponent<CoffeeMachineButton>();
        }
        btn.BindController(this);
    }

    private void SetupLed()
    {
        if (ledTransform == null) return;
        ledRenderer = ledTransform.GetComponent<Renderer>();
        if (ledRenderer != null)
        {
            // Ensure emission keyword is enabled on an instance material so MaterialPropertyBlock emission renders in URP
            Material mat = ledRenderer.material;
            mat.EnableKeyword("_EMISSION");
            ledPropertyBlock = new MaterialPropertyBlock();
        }
    }

    private void SetupStream()
    {
        if (streamTransform == null) return;
        streamBaseLocalPosition = streamTransform.localPosition;
        streamBaseLocalScale = streamTransform.localScale;
        MeshFilter mf = streamTransform.GetComponent<MeshFilter>();
        if (mf != null && mf.sharedMesh != null)
        {
            float parentWorldScale = streamTransform.parent != null ? Mathf.Abs(streamTransform.parent.lossyScale.z) : 1f;
            float meshLocalZ = mf.sharedMesh.bounds.size.z;
            if (meshLocalZ > 0.0001f)
            {
                streamUnitWorldLength = meshLocalZ * parentWorldScale;
            }
        }
        streamTransform.gameObject.SetActive(false);
    }

    private void SetupCupTemplate()
    {
        if (cupTemplateTransform == null) return;
        // Keep the original cup as an inactive template so the niche starts empty until the button is pressed
        cupTemplateTransform.gameObject.SetActive(false);
    }

    private void SetupDisplayUI()
    {
        if (displayTextAnchor == null && bodyTransform == null) return;

        // Avoid duplicate canvases if already created
        Transform canvasParent = displayTextAnchor != null ? displayTextAnchor : transform;
        Transform existing = canvasParent.Find("CoffeeDisplay_Canvas");
        if (existing != null)
        {
            displayTmp = existing.GetComponentInChildren<TextMeshProUGUI>(true);
            displayBgImage = existing.GetComponentInChildren<Image>(true);
            return;
        }

        Vector3 frontDir = MachineFrontWorld;
        Vector3 screenCenter = displayTextAnchor != null ? displayTextAnchor.position : transform.position;
        float screenWidth = 0.284f;
        float screenHeight = 0.0637f;

        // Snap exactly to the Mat_CoffeeMachine_Display submesh bounds on CoffeeMachine_Body
        if (bodyTransform != null)
        {
            MeshFilter bodyMf = bodyTransform.GetComponent<MeshFilter>();
            MeshRenderer bodyMr = bodyTransform.GetComponent<MeshRenderer>();
            if (bodyMf != null && bodyMf.sharedMesh != null && bodyMr != null)
            {
                Mesh mesh = bodyMf.sharedMesh;
                Material[] mats = bodyMr.sharedMaterials;
                Vector3[] verts = mesh.vertices;

                for (int s = 0; s < mesh.subMeshCount && s < mats.Length; s++)
                {
                    if (mats[s] == null || !mats[s].name.Contains("CoffeeMachine_Display")) continue;
                    int[] tris = mesh.GetTriangles(s);
                    if (tris.Length == 0) continue;

                    Vector3 minW = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                    Vector3 maxW = new Vector3(float.MinValue, float.MinValue, float.MinValue);
                    for (int i = 0; i < tris.Length; i++)
                    {
                        Vector3 wp = bodyTransform.TransformPoint(verts[tris[i]]);
                        minW = Vector3.Min(minW, wp);
                        maxW = Vector3.Max(maxW, wp);
                    }

                    screenCenter = (minW + maxW) * 0.5f;
                    Vector3 sizeW = maxW - minW;
                    screenHeight = Mathf.Max(0.02f, sizeW.y);
                    screenWidth = Mathf.Max(0.04f, Mathf.Abs(frontDir.x) >= Mathf.Abs(frontDir.z) ? sizeW.z : sizeW.x);
                    break;
                }
            }
        }

        GameObject canvasObj = new GameObject("CoffeeDisplay_Canvas");
        canvasObj.transform.SetParent(null, false);
        // Place 2 mm in front of the display quad to prevent Z-fighting while staying perfectly flush
        canvasObj.transform.position = screenCenter + frontDir * 0.002f;
        canvasObj.transform.rotation = Quaternion.LookRotation(-frontDir, Vector3.up);
        canvasObj.transform.localScale = Vector3.one * 0.001f; // 1 px = 1 mm
        canvasObj.transform.SetParent(canvasParent, true);

        Canvas canvas = canvasObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;

        RectTransform canvasRect = canvasObj.GetComponent<RectTransform>();
        canvasRect.sizeDelta = new Vector2(screenWidth * 1000f, screenHeight * 1000f);

        // Background panel
        GameObject bgObj = new GameObject("ScreenBackground");
        bgObj.transform.SetParent(canvasObj.transform, false);
        RectTransform bgRect = bgObj.AddComponent<RectTransform>();
        bgRect.anchorMin = Vector2.zero;
        bgRect.anchorMax = Vector2.one;
        bgRect.offsetMin = Vector2.zero;
        bgRect.offsetMax = Vector2.zero;
        displayBgImage = bgObj.AddComponent<Image>();
        displayBgImage.color = screenReadyColor;

        // Status text
        GameObject textObj = new GameObject("StatusText");
        textObj.transform.SetParent(canvasObj.transform, false);
        RectTransform textRect = textObj.AddComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(12f, 6f);
        textRect.offsetMax = new Vector2(-12f, -6f);

        displayTmp = textObj.AddComponent<TextMeshProUGUI>();
        if (displayFont != null)
        {
            displayTmp.font = displayFont;
        }
        displayTmp.text = readyText;
        displayTmp.fontSize = 60f;
        displayTmp.enableAutoSizing = true;
        displayTmp.fontSizeMin = 24f;
        displayTmp.fontSizeMax = 72f;
        displayTmp.fontStyle = FontStyles.UpperCase;
        displayTmp.characterSpacing = 5f;
        displayTmp.alignment = TextAlignmentOptions.Center;
        displayTmp.color = screenTextColor;
        displayTmp.textWrappingMode = TextWrappingModes.NoWrap;
    }

    private void SetupMachineSteam()
    {
        Transform anchor = steamSpawnPoint != null ? steamSpawnPoint : nozzleTransform;
        if (anchor == null) return;

        machineSteam = CreateSteamParticles(
            anchor,
            "Brewing_Steam",
            worldOffset: Vector3.zero,
            rateOverTime: 5f,
            startSizeMin: 0.035f,
            startSizeMax: 0.055f,
            startSpeedMin: 0.05f,
            startSpeedMax: 0.10f,
            startLifetime: 1.35f,
            alpha: 0.92f);

        SetMachineSteamActive(false);
    }

    private void SetMachineSteamActive(bool active)
    {
        if (machineSteam == null) return;
        var emission = machineSteam.emission;
        emission.enabled = active;
        if (active && !machineSteam.isPlaying)
        {
            machineSteam.Play();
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
        // CRITICAL: distributore_caffe_v2 has scale 100 so child psObj.localScale is 0.01.
        // Hierarchy scaling uses lossyScale (1,1,1) instead of localScale (0.01,0.01,0.01).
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
        emission.enabled = true;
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

        ParticleSystemRenderer psr = psObj.GetComponent<ParticleSystemRenderer>();
        psr.renderMode = ParticleSystemRenderMode.Mesh;
        psr.mesh = GetOrCreateSteamCubeMesh();
        psr.sharedMaterial = GetOrCreateSteamMaterial();
        psr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        psr.receiveShadows = false;

        return ps;
    }

    private static Material GetOrCreateSteamMaterial()
    {
        if (cachedSteamMaterial != null) return cachedSteamMaterial;

        // Unlit prevents ambient skybox lighting from tinting the white cubes light blue
        Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (shader == null) shader = Shader.Find("Particles/Standard Unlit");
        if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");

        cachedSteamMaterial = new Material(shader) { name = "Runtime_CoffeeSteamCube_Mat" };
        cachedSteamMaterial.SetColor("_BaseColor", Color.white);
        cachedSteamMaterial.SetColor("_Color", Color.white);
        // Configure URP Transparent surface
        if (cachedSteamMaterial.HasProperty("_Surface"))
        {
            cachedSteamMaterial.SetFloat("_Surface", 1f); // Transparent
            cachedSteamMaterial.SetFloat("_Blend", 0f);   // Alpha
            cachedSteamMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            cachedSteamMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            cachedSteamMaterial.SetInt("_ZWrite", 0);
            cachedSteamMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            cachedSteamMaterial.renderQueue = 3000;
        }
        return cachedSteamMaterial;
    }

    private static Mesh GetOrCreateSteamCubeMesh()
    {
        if (cachedSteamCubeMesh != null) return cachedSteamCubeMesh;

        GameObject tempCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cachedSteamCubeMesh = tempCube.GetComponent<MeshFilter>().sharedMesh;
        Destroy(tempCube);
        return cachedSteamCubeMesh;
    }

    private static float EvaluateBounceFall(float t)
    {
        // 0..0.72: fall from 1 -> 0 with gravity (t^2)
        // 0.72..1.0: subtle bounce up to 0.08 then settle at 0
        if (t < 0.72f)
        {
            float n = t / 0.72f;
            return 1f - n * n;
        }
        float b = (t - 0.72f) / 0.28f;
        return Mathf.Sin(b * Mathf.PI) * 0.08f;
    }
}
