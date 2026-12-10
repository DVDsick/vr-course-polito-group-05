using UnityEngine;

/// <summary>
/// Individual button on the safe keypad (0-9, Clear, Confirm).
/// Inherits InteractableBase so it works seamlessly with both XR Interaction Toolkit
/// (ray/direct/poke) and DesktopRaycaster (E / Left Click) via the shared Interactable contract.
/// </summary>
public class SafeKeypadButton : InteractableBase
{
    public enum ButtonAction
    {
        Digit,
        Clear,
        Confirm
    }

    [Header("Keypad Button")]
    [SerializeField] private ButtonAction action = ButtonAction.Digit;
    [SerializeField] private string digitValue = "1";
    [SerializeField] private float debounceSeconds = 0.2f;

    [Header("Button Press Visual")]
    [SerializeField] private Renderer highlightQuad;
    [SerializeField] private Color hoverColor = new Color(1f, 0.94f, 0.45f, 0.35f);
    [SerializeField] private Color pressColor = new Color(0.4f, 1f, 0.65f, 0.55f);
    [SerializeField] private float pressFlashDuration = 0.12f;

    private SafeController controller;
    private float lastPressTime = -10f;
    private float pressFlashEndTime = -1f;
    private MaterialPropertyBlock quadPropertyBlock;

    private static readonly int BaseColorPropId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorPropId = Shader.PropertyToID("_Color");

    public void Configure(
        SafeController safeController,
        ButtonAction buttonAction,
        string digit,
        float debounce,
        Renderer visualQuad)
    {
        controller = safeController;
        action = buttonAction;
        digitValue = digit;
        debounceSeconds = Mathf.Max(0.05f, debounce);
        highlightQuad = visualQuad;

        if (quadPropertyBlock == null)
        {
            quadPropertyBlock = new MaterialPropertyBlock();
        }

        UpdateQuadVisual();
    }

    public override void OnHoverEnter()
    {
        base.OnHoverEnter();
        UpdateQuadVisual();
    }

    public override void OnHoverExit()
    {
        base.OnHoverExit();
        UpdateQuadVisual();
    }

    private void Update()
    {
        if (pressFlashEndTime > 0f && Time.unscaledTime >= pressFlashEndTime)
        {
            pressFlashEndTime = -1f;
            UpdateQuadVisual();
        }
    }

    protected override void OnInteract()
    {
        if (controller == null) return;
        if (Time.unscaledTime - lastPressTime < debounceSeconds) return;

        lastPressTime = Time.unscaledTime;
        pressFlashEndTime = Time.unscaledTime + pressFlashDuration;
        UpdateQuadVisual();

        switch (action)
        {
            case ButtonAction.Digit:
                controller.PressDigit(digitValue);
                break;
            case ButtonAction.Clear:
                controller.PressClear();
                break;
            case ButtonAction.Confirm:
                controller.PressConfirm();
                break;
        }
    }

    private void UpdateQuadVisual()
    {
        if (highlightQuad == null) return;

        bool flashing = pressFlashEndTime > 0f && Time.unscaledTime < pressFlashEndTime;
        bool visible = flashing || IsHovered;
        highlightQuad.enabled = visible;
        if (!visible) return;

        if (quadPropertyBlock == null)
        {
            quadPropertyBlock = new MaterialPropertyBlock();
        }

        Color targetColor = flashing ? pressColor : hoverColor;
        highlightQuad.GetPropertyBlock(quadPropertyBlock);
        quadPropertyBlock.SetColor(BaseColorPropId, targetColor);
        quadPropertyBlock.SetColor(ColorPropId, targetColor);
        highlightQuad.SetPropertyBlock(quadPropertyBlock);
    }
}
