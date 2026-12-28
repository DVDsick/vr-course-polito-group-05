using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Orchestrates the interactive Safe puzzle on the existing Post office.fbx hierarchy:
/// Safe_Wall_Body -> Safe_Door -> Safe_Numpad_Panel & Safe_Rotary_Handle.
/// - Builds 12 accurately aligned keypad button interactables (VR XRI + Desktop).
/// - Places a World Space TMP LCD display 1.5 mm in front of the keypad screen.
/// - Tints/flashes Mat_Safe_LCD_Emissive via MaterialPropertyBlock (no asset mutation).
/// - Unlocks Safe_Rotary_Handle on correct PIN, swings Safe_Door open on handle turn,
///   and allows closing Safe_Door by clicking the door then rotating the handle back to re-lock.
/// </summary>
public class SafeController : MonoBehaviour
{
    public enum SafeState
    {
        Locked,
        UnlockedClosed,
        DoorOpen,
        DoorClosing,
        AwaitingRelock
    }

    [Header("Safe Hierarchy (Auto-discovered if left empty)")]
    [SerializeField] private Transform safeWallBody;
    [SerializeField] private Transform safeDoor;
    [SerializeField] private Transform numpadPanel;
    [SerializeField] private Transform rotaryHandle;

    [Header("PIN Settings")]
    [SerializeField] private string correctPin = "1234";
    [SerializeField] private int maxPinLength = 4;
    [SerializeField] private float buttonDebounceSeconds = 0.2f;
    [SerializeField] private float feedbackDisplayDuration = 1.1f;

    [Header("Handle & Door Settings")]
    [Tooltip("Handle rotation angle (degrees) required to unlatch/open or re-lock the safe door.")]
    [Range(30f, 120f)]
    [SerializeField] private float unlockRotationThreshold = 75f;
    [Tooltip("Door swing angle (degrees) around its hinge pivot when opened.")]
    [Range(45f, 140f)]
    [SerializeField] private float doorOpenAngle = 105f;
    [Tooltip("Door swing speed in degrees per second.")]
    [SerializeField] private float doorSwingSpeed = 135f;

    [Header("LCD Visuals")]
    [SerializeField] private TMP_FontAsset lcdFont;
    [SerializeField] private string idlePlaceholder = "----";
    [SerializeField] private string unlockedText = "OPEN";
    [SerializeField] private string awaitingRelockText = "TURN";
    [SerializeField] private string errorText = "ERR";
    [SerializeField] private string lockedHandleText = "LOCK";
    [SerializeField] private Color lcdIdleBaseColor = new Color(0.18f, 0.78f, 0.48f, 1f);
    [SerializeField] private Color lcdIdleEmissionColor = new Color(0.10f, 0.55f, 0.32f, 1f);
    [SerializeField] private Color lcdUnlockedBaseColor = new Color(0.22f, 0.88f, 0.42f, 1f);
    [SerializeField] private Color lcdUnlockedEmissionColor = new Color(0.14f, 0.72f, 0.30f, 1f);
    [SerializeField] private Color lcdErrorBaseColor = new Color(0.90f, 0.18f, 0.16f, 1f);
    [SerializeField] private Color lcdErrorEmissionColor = new Color(0.75f, 0.10f, 0.08f, 1f);
    [SerializeField] private Color lcdTextColor = Color.black;

    [Header("Keypad Alignment")]
    [Tooltip("Flip left/right column order if the FBX axis import was mirrored differently.")]
    [SerializeField] private bool invertHorizontalColumns = false;

    [Header("Optional Audio")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip keyPressClip;
    [Tooltip("Optional start offset in seconds to trim leading silence from keyPressClip.")]
    [Min(0f)]
    [SerializeField] private float keyPressTrimStart = 0.18f;
    [SerializeField] private AudioClip pinCorrectClip;
    [SerializeField] private AudioClip pinErrorClip;
    [SerializeField] private AudioClip handleLockedClip;
    [SerializeField] private AudioClip handleTurnClip;
    [SerializeField] private AudioClip doorOpenClip;
    [SerializeField] private AudioClip doorCloseClip;
    [SerializeField] private AudioClip relockClip;

    // Exact Safe_Numpad_Panel local-space dimensions from Post office.fbx (meters at scale 1.0)
    private const float ReferencePanelWidth = 0.121f;
    private static readonly float[] ColumnX = { 0.028f, 0.000f, -0.028f };
    private static readonly float[] RowZ = { 0.020f, -0.003f, -0.026f, -0.049f };
    private const float ButtonFrontY = -0.0210f;
    private const float ButtonWidth = 0.020f;
    private const float ButtonHeight = 0.015f;
    private const float ButtonColliderDepth = 0.009f;

    private const float LcdCenterZ = 0.052f;
    private const float LcdFrontY = -0.0175f;
    private const float LcdSurfaceOffset = 0.0015f; // 1.5 mm in front of LCD
    private const float LcdWidth = 0.080f;
    private const float LcdHeight = 0.022f;

    private static readonly int BaseColorPropId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorPropId = Shader.PropertyToID("_Color");
    private static readonly int EmissionColorPropId = Shader.PropertyToID("_EmissionColor");

    private string currentInput = string.Empty;
    private SafeState state = SafeState.Locked;
    private bool isShowingTempStatus;

    private TextMeshProUGUI lcdText;
    private Renderer numpadRenderer;
    private int lcdMaterialIndex = -1;
    private MaterialPropertyBlock lcdPropertyBlock;
    private Material buttonHighlightMaterial;

    private SafeRotaryHandle handleComponent;
    private SafeDoorInteractable doorInteractable;
    private Color currentLcdBaseColor;
    private Color currentLcdEmissionColor;
    private Quaternion doorClosedLocalRotation;
    private Quaternion doorOpenLocalRotation;
    private Coroutine feedbackCoroutine;
    private AudioClip runtimeKeyPressClip;

    public SafeState CurrentState => state;
    public bool IsUnlocked => state != SafeState.Locked;
    public bool CanCloseDoor => state == SafeState.DoorOpen;

    private void Awake()
    {
        ResolveSafeHierarchy();
        if (safeDoor == null || numpadPanel == null || rotaryHandle == null)
        {
            Debug.LogWarning("[SafeController] Could not find Safe_Door, Safe_Numpad_Panel, or Safe_Rotary_Handle in scene.", this);
            return;
        }

        float panelScale = ComputePanelLocalScale();
        // Moving safe parts must use Light Probes, not tiny baked lightmap texels
        // (which cause individual 2 cm keypad buttons to bake black).
        DisableBakedLightmapOnMovingPart(safeDoor);
        DisableBakedLightmapOnMovingPart(numpadPanel);
        DisableBakedLightmapOnMovingPart(rotaryHandle);

        SetupLcdDisplay(panelScale);
        SetupKeypadButtons(panelScale);
        SetupRotaryHandle();
        SetupDoorSwingRotation();
        SetupDoorInteractable();

        SetLcdScreenColor(lcdIdleBaseColor, lcdIdleEmissionColor);
        RefreshLcdText();
        PrepareTrimmedKeyPressClip();
    }

    private void PrepareTrimmedKeyPressClip()
    {
        if (keyPressClip == null || keyPressTrimStart <= 0f) return;

        int startSample = Mathf.Clamp(Mathf.RoundToInt(keyPressTrimStart * keyPressClip.frequency), 0, keyPressClip.samples - 1);
        int remainingSamples = keyPressClip.samples - startSample;
        if (remainingSamples <= 0) return;

        float[] data = new float[remainingSamples * keyPressClip.channels];
        if (!keyPressClip.GetData(data, startSample)) return;

        runtimeKeyPressClip = AudioClip.Create(
            keyPressClip.name + "_Trimmed",
            remainingSamples,
            keyPressClip.channels,
            keyPressClip.frequency,
            false);
        runtimeKeyPressClip.SetData(data, 0);
    }

    private void Update()
    {
        if (safeDoor == null) return;

        if (state == SafeState.DoorOpen)
        {
            safeDoor.localRotation = Quaternion.RotateTowards(
                safeDoor.localRotation,
                doorOpenLocalRotation,
                doorSwingSpeed * Time.deltaTime);
        }
        else if (state == SafeState.DoorClosing)
        {
            safeDoor.localRotation = Quaternion.RotateTowards(
                safeDoor.localRotation,
                doorClosedLocalRotation,
                doorSwingSpeed * Time.deltaTime);

            if (Quaternion.Angle(safeDoor.localRotation, doorClosedLocalRotation) <= 0.1f)
            {
                safeDoor.localRotation = doorClosedLocalRotation;
                EnterAwaitingRelockState();
            }
        }
    }

    private void OnDestroy()
    {
        if (buttonHighlightMaterial != null)
        {
            Destroy(buttonHighlightMaterial);
        }
        if (runtimeKeyPressClip != null)
        {
            Destroy(runtimeKeyPressClip);
            runtimeKeyPressClip = null;
        }
    }

    public void PressDigit(string digit)
    {
        if (state != SafeState.Locked || string.IsNullOrEmpty(digit)) return;

        if (isShowingTempStatus)
        {
            StopFeedbackCoroutine();
            isShowingTempStatus = false;
            SetLcdScreenColor(lcdIdleBaseColor, lcdIdleEmissionColor);
        }

        if (currentInput.Length >= maxPinLength) return;

        PlayClip(keyPressClip);
        currentInput += digit;
        RefreshLcdText();
    }

    public void PressClear()
    {
        if (state != SafeState.Locked) return;

        PlayClip(keyPressClip);
        StopFeedbackCoroutine();
        isShowingTempStatus = false;
        currentInput = string.Empty;
        SetLcdScreenColor(lcdIdleBaseColor, lcdIdleEmissionColor);
        RefreshLcdText();
    }

    public void PressConfirm()
    {
        if (state != SafeState.Locked) return;

        PlayClip(keyPressClip);
        StopFeedbackCoroutine();

        if (currentInput == correctPin)
        {
            UnlockSafe();
        }
        else
        {
            PlayClip(pinErrorClip);
            feedbackCoroutine = StartCoroutine(ShowTemporaryStatusRoutine(
                errorText,
                lcdErrorBaseColor,
                lcdErrorEmissionColor,
                clearInputAfter: true));
        }
    }

    public void NotifyHandleLockedAttempt()
    {
        if (state != SafeState.Locked) return;

        PlayClip(handleLockedClip);
        StopFeedbackCoroutine();
        feedbackCoroutine = StartCoroutine(ShowTemporaryStatusRoutine(
            lockedHandleText,
            lcdErrorBaseColor,
            lcdErrorEmissionColor,
            clearInputAfter: false));
    }

    public void NotifyHandleTurnStart()
    {
        PlayClip(handleTurnClip);
    }

    public void OpenDoor()
    {
        if (state != SafeState.UnlockedClosed) return;

        PlayClip(doorOpenClip);
        state = SafeState.DoorOpen;
        handleComponent?.SetMode(SafeRotaryHandle.HandleMode.DoorOpen);
        doorInteractable?.RefreshInteractableState();
    }

    public void CloseDoor()
    {
        if (state != SafeState.DoorOpen) return;

        PlayClip(doorCloseClip);
        state = SafeState.DoorClosing;
        doorInteractable?.RefreshInteractableState();
    }

    public void CompleteRelock()
    {
        if (state != SafeState.AwaitingRelock) return;

        PlayClip(relockClip);
        StopFeedbackCoroutine();
        isShowingTempStatus = false;
        currentInput = string.Empty;
        state = SafeState.Locked;

        handleComponent?.SetMode(SafeRotaryHandle.HandleMode.Locked);
        doorInteractable?.RefreshInteractableState();
        SetLcdScreenColor(lcdIdleBaseColor, lcdIdleEmissionColor);
        RefreshLcdText();
    }

    private void UnlockSafe()
    {
        PlayClip(pinCorrectClip);
        state = SafeState.UnlockedClosed;
        isShowingTempStatus = false;
        SetLcdScreenColor(lcdUnlockedBaseColor, lcdUnlockedEmissionColor);
        if (lcdText != null)
        {
            lcdText.text = unlockedText;
        }

        handleComponent?.SetMode(SafeRotaryHandle.HandleMode.ReadyToOpen);
        doorInteractable?.RefreshInteractableState();
    }

    private void EnterAwaitingRelockState()
    {
        state = SafeState.AwaitingRelock;
        handleComponent?.SetMode(SafeRotaryHandle.HandleMode.ReadyToRelock);
        doorInteractable?.RefreshInteractableState();

        SetLcdScreenColor(lcdUnlockedBaseColor, lcdUnlockedEmissionColor);
        if (lcdText != null)
        {
            lcdText.text = awaitingRelockText;
        }
    }

    private IEnumerator ShowTemporaryStatusRoutine(
        string message,
        Color baseColor,
        Color emissionColor,
        bool clearInputAfter)
    {
        isShowingTempStatus = true;
        SetLcdScreenColor(baseColor, emissionColor);
        if (lcdText != null)
        {
            lcdText.text = message;
        }

        yield return new WaitForSeconds(feedbackDisplayDuration);

        isShowingTempStatus = false;
        if (clearInputAfter)
        {
            currentInput = string.Empty;
        }

        if (state == SafeState.Locked)
        {
            SetLcdScreenColor(lcdIdleBaseColor, lcdIdleEmissionColor);
            RefreshLcdText();
        }

        feedbackCoroutine = null;
    }

    private void StopFeedbackCoroutine()
    {
        if (feedbackCoroutine != null)
        {
            StopCoroutine(feedbackCoroutine);
            feedbackCoroutine = null;
        }
    }

    private void RefreshLcdText()
    {
        if (lcdText == null) return;
        lcdText.text = string.IsNullOrEmpty(currentInput) ? idlePlaceholder : currentInput;
    }

    private void ResolveSafeHierarchy()
    {
        if (safeWallBody == null)
        {
            safeWallBody = FindTransformByName("Safe_Wall_Body");
        }

        Transform searchRoot = safeWallBody != null ? safeWallBody : transform;

        if (safeDoor == null)
        {
            safeDoor = FindChildByName(searchRoot, "Safe_Door") ?? FindTransformByName("Safe_Door");
        }

        Transform doorRoot = safeDoor != null ? safeDoor : searchRoot;

        if (numpadPanel == null)
        {
            numpadPanel = FindChildByName(doorRoot, "Safe_Numpad_Panel") ?? FindTransformByName("Safe_Numpad_Panel");
        }

        if (rotaryHandle == null)
        {
            rotaryHandle = FindChildByName(doorRoot, "Safe_Rotary_Handle") ?? FindTransformByName("Safe_Rotary_Handle");
        }
    }

    private float ComputePanelLocalScale()
    {
        MeshFilter mf = numpadPanel.GetComponent<MeshFilter>();
        if (mf != null && mf.sharedMesh != null)
        {
            float width = mf.sharedMesh.bounds.size.x;
            if (width > 0.0001f)
            {
                return width / ReferencePanelWidth;
            }
        }
        return 1f;
    }

    private void SetupLcdDisplay(float s)
    {
        numpadRenderer = numpadPanel.GetComponent<Renderer>();
        lcdPropertyBlock = new MaterialPropertyBlock();

        if (numpadRenderer != null)
        {
            Material[] sharedMats = numpadRenderer.sharedMaterials;
            for (int i = 0; i < sharedMats.Length; i++)
            {
                if (sharedMats[i] != null && sharedMats[i].name.IndexOf("LCD", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    lcdMaterialIndex = i;
                    break;
                }
            }
        }

        Transform existingCanvas = numpadPanel.Find("Safe_LCD_Canvas");
        if (existingCanvas != null)
        {
            lcdText = existingCanvas.GetComponentInChildren<TextMeshProUGUI>(true);
            if (lcdText != null)
            {
                if (lcdFont != null) lcdText.font = lcdFont;
                lcdText.color = lcdTextColor;
                return;
            }
        }

        GameObject canvasObj = new GameObject("Safe_LCD_Canvas");
        canvasObj.transform.SetParent(numpadPanel, false);
        canvasObj.transform.localPosition = new Vector3(0f, (LcdFrontY - LcdSurfaceOffset) * s, LcdCenterZ * s);
        // Face outward toward -Y with +Z up so text is right-side up and never mirrored.
        canvasObj.transform.localRotation = Quaternion.LookRotation(Vector3.up, Vector3.forward);

        Canvas canvas = canvasObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;

        CanvasScaler scaler = canvasObj.AddComponent<CanvasScaler>();
        scaler.dynamicPixelsPerUnit = 10f;

        RectTransform canvasRect = canvasObj.GetComponent<RectTransform>();
        const float canvasPixelHeight = 160f;
        float uniformScale = (LcdHeight * s) / canvasPixelHeight;
        canvasRect.sizeDelta = new Vector2((LcdWidth * s) / uniformScale, canvasPixelHeight);
        canvasRect.localScale = new Vector3(uniformScale, uniformScale, uniformScale);

        GameObject textObj = new GameObject("LCD_Text");
        textObj.transform.SetParent(canvasObj.transform, false);

        RectTransform textRect = textObj.AddComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(4f, -4f);
        textRect.offsetMax = new Vector2(-4f, 4f);

        lcdText = textObj.AddComponent<TextMeshProUGUI>();
        if (lcdFont != null) lcdText.font = lcdFont;
        lcdText.alignment = TextAlignmentOptions.Center;
        lcdText.enableAutoSizing = true;
        lcdText.fontSizeMin = 30f;
        lcdText.fontSizeMax = 160f;
        lcdText.fontStyle = FontStyles.Normal;
        lcdText.characterSpacing = 14f;
        lcdText.color = lcdTextColor;
        lcdText.faceColor = lcdTextColor;
        lcdText.raycastTarget = false;
        lcdText.text = idlePlaceholder;

        // Slight SDF face dilation improves readability while preserving sharp corners (no faux-bold rounding).
        if (lcdText.fontMaterial != null)
        {
            if (lcdText.fontMaterial.HasProperty(ShaderUtilities.ID_FaceDilate))
                lcdText.fontMaterial.SetFloat(ShaderUtilities.ID_FaceDilate, 0.08f);
            if (lcdText.fontMaterial.HasProperty(ShaderUtilities.ID_OutlineSoftness))
                lcdText.fontMaterial.SetFloat(ShaderUtilities.ID_OutlineSoftness, 0f);
        }
    }

    private void SetupKeypadButtons(float s)
    {
        buttonHighlightMaterial = CreateButtonHighlightMaterial();

        string[,] labels =
        {
            { "1", "2", "3" },
            { "4", "5", "6" },
            { "7", "8", "9" },
            { "Clear", "0", "Confirm" }
        };

        for (int row = 0; row < 4; row++)
        {
            for (int col = 0; col < 3; col++)
            {
                string label = labels[row, col];
                string btnName = $"Key_{label}";

                Transform existing = numpadPanel.Find(btnName);
                GameObject btnObj = existing != null ? existing.gameObject : new GameObject(btnName);
                btnObj.transform.SetParent(numpadPanel, false);

                float x = (invertHorizontalColumns ? -ColumnX[col] : ColumnX[col]) * s;
                float y = (ButtonFrontY + ButtonColliderDepth * 0.35f) * s;
                float z = RowZ[row] * s;
                btnObj.transform.localPosition = new Vector3(x, y, z);
                btnObj.transform.localRotation = Quaternion.identity;
                btnObj.transform.localScale = Vector3.one;

                BoxCollider box = btnObj.GetComponent<BoxCollider>();
                if (box == null)
                {
                    box = btnObj.AddComponent<BoxCollider>();
                }
                box.isTrigger = false;
                box.center = Vector3.zero;
                box.size = new Vector3(ButtonWidth * s, ButtonColliderDepth * s, ButtonHeight * s);

                XRSimpleInteractable xr = btnObj.GetComponent<XRSimpleInteractable>();
                if (xr == null)
                {
                    xr = btnObj.AddComponent<XRSimpleInteractable>();
                }
                if (!xr.colliders.Contains(box))
                {
                    xr.colliders.Add(box);
                }

                // Add SafeKeypadButton before creating the visual quad so InteractableBase
                // lets SafeKeypadButton manage the quad's hover/press flash directly.
                SafeKeypadButton button = btnObj.GetComponent<SafeKeypadButton>();
                if (button == null)
                {
                    button = btnObj.AddComponent<SafeKeypadButton>();
                }

                Renderer quadRenderer = CreateButtonHighlightQuad(btnObj.transform, s);

                SafeKeypadButton.ButtonAction action = SafeKeypadButton.ButtonAction.Digit;
                string digit = label;
                if (label == "Clear")
                {
                    action = SafeKeypadButton.ButtonAction.Clear;
                    digit = string.Empty;
                }
                else if (label == "Confirm")
                {
                    action = SafeKeypadButton.ButtonAction.Confirm;
                    digit = string.Empty;
                }

                button.Configure(this, action, digit, buttonDebounceSeconds, quadRenderer);
            }
        }
    }

    private Renderer CreateButtonHighlightQuad(Transform buttonParent, float s)
    {
        Transform existing = buttonParent.Find("HoverHighlight");
        if (existing != null)
        {
            return existing.GetComponent<Renderer>();
        }

        GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.name = "HoverHighlight";
        Destroy(quad.GetComponent<Collider>());
        quad.transform.SetParent(buttonParent, false);
        // Place 0.6 mm in front of the button front face, facing outward (-Y) with +Z up.
        float frontOffset = (-ButtonColliderDepth * 0.35f - 0.0006f) * s;
        quad.transform.localPosition = new Vector3(0f, frontOffset, 0f);
        quad.transform.localRotation = Quaternion.LookRotation(Vector3.up, Vector3.forward);
        quad.transform.localScale = new Vector3(ButtonWidth * 1.04f * s, ButtonHeight * 1.04f * s, 1f);

        Renderer rend = quad.GetComponent<Renderer>();
        if (rend != null)
        {
            rend.sharedMaterial = buttonHighlightMaterial;
            rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            rend.receiveShadows = false;
            rend.enabled = false;
        }
        return rend;
    }

    private Material CreateButtonHighlightMaterial()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
        {
            shader = Shader.Find("Sprites/Default");
        }

        Material mat = new Material(shader);
        mat.name = "SafeButtonHighlight_Runtime";
        mat.SetFloat("_Surface", 1f);
        mat.SetFloat("_Blend", 0f);
        mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        mat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        mat.SetFloat("_ZWrite", 0f);
        mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.SetColor(BaseColorPropId, new Color(1f, 0.94f, 0.45f, 0.35f));
        mat.SetColor(ColorPropId, new Color(1f, 0.94f, 0.45f, 0.35f));
        return mat;
    }

    private void SetupRotaryHandle()
    {
        Collider col = rotaryHandle.GetComponent<Collider>();
        if (col == null)
        {
            MeshCollider meshCol = rotaryHandle.gameObject.AddComponent<MeshCollider>();
            meshCol.convex = true;
            col = meshCol;
        }

        XRSimpleInteractable xr = rotaryHandle.GetComponent<XRSimpleInteractable>();
        if (xr == null)
        {
            xr = rotaryHandle.gameObject.AddComponent<XRSimpleInteractable>();
        }
        if (col != null && !xr.colliders.Contains(col))
        {
            xr.colliders.Add(col);
        }

        handleComponent = rotaryHandle.GetComponent<SafeRotaryHandle>();
        if (handleComponent == null)
        {
            handleComponent = rotaryHandle.gameObject.AddComponent<SafeRotaryHandle>();
        }
        handleComponent.Configure(this, unlockRotationThreshold, Vector3.up);
        handleComponent.SetMode(SafeRotaryHandle.HandleMode.Locked);
    }

    private void SetupDoorSwingRotation()
    {
        doorClosedLocalRotation = safeDoor.localRotation;

        // Safe_Door hinge pivot is on the right edge; its vertical hinge axis is local Z.
        // Pick the rotation sign that swings the door outward toward the front (-Y in Safe_Wall_Body space).
        Vector3 hingeAxis = Vector3.forward;
        Quaternion plusRot = doorClosedLocalRotation * Quaternion.AngleAxis(doorOpenAngle, hingeAxis);
        Quaternion minusRot = doorClosedLocalRotation * Quaternion.AngleAxis(-doorOpenAngle, hingeAxis);

        // Measure the door's actual mesh center in local space (handles FBX -X import automatically).
        Vector3 testLocalPoint = Vector3.right * 0.25f;
        MeshFilter doorMeshFilter = safeDoor.GetComponent<MeshFilter>();
        if (doorMeshFilter != null && doorMeshFilter.sharedMesh != null)
        {
            testLocalPoint = doorMeshFilter.sharedMesh.bounds.center;
            testLocalPoint.z = 0f;
        }
        Vector3 plusPos = plusRot * testLocalPoint;
        Vector3 minusPos = minusRot * testLocalPoint;

        // Front of safe is -Y in Safe_Wall_Body space, so choose whichever moves more negative in Y.
        doorOpenLocalRotation = plusPos.y < minusPos.y ? plusRot : minusRot;
    }

    private void SetupDoorInteractable()
    {
        Collider col = safeDoor.GetComponent<Collider>();
        if (col == null)
        {
            MeshCollider meshCol = safeDoor.gameObject.AddComponent<MeshCollider>();
            meshCol.convex = true;
            col = meshCol;
        }

        XRSimpleInteractable xr = safeDoor.GetComponent<XRSimpleInteractable>();
        if (xr == null)
        {
            // Temporarily deactivate so XRSimpleInteractable.OnEnable doesn't auto-register
            // child colliders (keypad buttons, rotary handle) before xr.colliders is populated.
            bool wasActive = safeDoor.gameObject.activeSelf;
            if (wasActive)
            {
                safeDoor.gameObject.SetActive(false);
            }

            xr = safeDoor.gameObject.AddComponent<XRSimpleInteractable>();
            if (col != null)
            {
                xr.colliders.Add(col);
            }
            xr.enabled = false;

            if (wasActive)
            {
                safeDoor.gameObject.SetActive(true);
            }
        }
        else if (col != null && !xr.colliders.Contains(col))
        {
            xr.colliders.Add(col);
        }

        doorInteractable = safeDoor.GetComponent<SafeDoorInteractable>();
        if (doorInteractable == null)
        {
            doorInteractable = safeDoor.gameObject.AddComponent<SafeDoorInteractable>();
        }
        doorInteractable.Configure(this);
    }

    public void RefreshLcdColor()
    {
        SetLcdScreenColor(currentLcdBaseColor, currentLcdEmissionColor);
    }

    private void SetLcdScreenColor(Color baseColor, Color emissionColor)
    {
        currentLcdBaseColor = baseColor;
        currentLcdEmissionColor = emissionColor;
        if (numpadRenderer == null || lcdMaterialIndex < 0 || lcdPropertyBlock == null) return;

        numpadRenderer.GetPropertyBlock(lcdPropertyBlock, lcdMaterialIndex);
        lcdPropertyBlock.SetColor(BaseColorPropId, baseColor);
        lcdPropertyBlock.SetColor(ColorPropId, baseColor);
        lcdPropertyBlock.SetColor(EmissionColorPropId, emissionColor);
        numpadRenderer.SetPropertyBlock(lcdPropertyBlock, lcdMaterialIndex);
    }

    private void PlayClip(AudioClip clip)
    {
        if (audioSource == null || clip == null) return;

        AudioClip clipToPlay = (clip == keyPressClip && runtimeKeyPressClip != null)
            ? runtimeKeyPressClip
            : clip;
        audioSource.PlayOneShot(clipToPlay);
    }

    private static void DisableBakedLightmapOnMovingPart(Transform target)
    {
        if (target == null) return;
        Renderer rend = target.GetComponent<Renderer>();
        if (rend == null) return;

        rend.lightmapIndex = -1;
        rend.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
    }

    private static Transform FindChildByName(Transform root, string targetName)
    {
        if (root == null) return null;
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == targetName) return t;
        }
        return null;
    }

    private static Transform FindTransformByName(string targetName)
    {
        GameObject go = GameObject.Find(targetName);
        return go != null ? go.transform : null;
    }
}
