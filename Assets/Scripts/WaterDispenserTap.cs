using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Hold-to-open tap lever on the water dispenser (Cold or Hot).
/// - VR: hold grip/trigger (selectEntered -> open, selectExited -> close).
/// - Desktop: press and hold E / Left Click / Gamepad South or RightTrigger while aiming at the tap.
/// Smoothly tilts the lever while open and reports openness to WaterDispenserController.
/// </summary>
[RequireComponent(typeof(XRSimpleInteractable))]
public class WaterDispenserTap : InteractableBase
{
    [Header("Water Dispenser Link")]
    [SerializeField] private WaterDispenserController controller;
    [SerializeField] private bool isHotTap;

    [Header("Lever Animation")]
    [Tooltip("Tilt angle in degrees around local X when fully pressed/opened.")]
    [SerializeField] private float openTiltAngle = 28f;
    [SerializeField] private float leverAnimSpeed = 14f;

    [Header("Desktop Hold Input")]
    [SerializeField] private Key desktopInteractKey = Key.E;

    public static bool IsAnyHovered => hoveredCount > 0;
    private static int hoveredCount;

    private Quaternion restLocalRotation;
    private float currentOpenAmount;
    private bool isHeldVR;
    private bool isHeldDesktop;
    private bool wasOpen;
    private bool countAsHovered;
    private bool ignoreHoldUntilRelease;

    public bool IsHotTap => isHotTap;
    public bool IsOpen => isHeldVR || isHeldDesktop;
    public float OpenAmount => currentOpenAmount;

    // We handle XR selectEntered/selectExited directly for hold semantics
    protected override bool InvokeInteractOnXRSelect => false;

    protected override void Awake()
    {
        base.Awake();
        if (controller == null)
        {
            controller = GetComponentInParent<WaterDispenserController>();
        }
        restLocalRotation = transform.localRotation;
    }

    private void OnEnable()
    {
        if (XRInteractable != null)
        {
            XRInteractable.selectEntered.AddListener(OnXRSelectEnter);
            XRInteractable.selectExited.AddListener(OnXRSelectExit);
        }
    }

    protected override void OnDisable()
    {
        if (XRInteractable != null)
        {
            XRInteractable.selectEntered.RemoveListener(OnXRSelectEnter);
            XRInteractable.selectExited.RemoveListener(OnXRSelectExit);
        }
        if (countAsHovered)
        {
            countAsHovered = false;
            hoveredCount = Mathf.Max(0, hoveredCount - 1);
        }
        ignoreHoldUntilRelease = false;
        SetHeldStates(false, false);
        transform.localRotation = restLocalRotation;
        base.OnDisable();
    }

    public void Bind(WaterDispenserController owner, bool hot)
    {
        controller = owner;
        isHotTap = hot;
    }

    public override void OnHoverEnter()
    {
        base.OnHoverEnter();
        if (!countAsHovered && IsHovered)
        {
            countAsHovered = true;
            hoveredCount++;
        }
    }

    protected override void OnInteract()
    {
        // If holding a WaterCup on Desktop, clicking the tap places the cup neatly under it
        // without opening the tap until the next click/hold.
        WaterCup heldCup = WaterCup.ActiveDesktopHeldCup;
        if (heldCup != null)
        {
            ignoreHoldUntilRelease = true;
            if (controller != null)
            {
                controller.PlaceHeldCupUnderTap(heldCup, this);
            }
            return;
        }

        if (ignoreHoldUntilRelease) return;

        // Otherwise, start hold-to-open pouring
        SetHeldStates(isHeldVR, true);
    }

    public override void OnHoverExit()
    {
        base.OnHoverExit();
        if (countAsHovered)
        {
            countAsHovered = false;
            hoveredCount = Mathf.Max(0, hoveredCount - 1);
        }
        if (isHeldDesktop)
        {
            SetHeldStates(isHeldVR, false);
        }
    }

    private void OnXRSelectEnter(SelectEnterEventArgs args)
    {
        SetHeldStates(true, isHeldDesktop);
    }

    private void OnXRSelectExit(SelectExitEventArgs args)
    {
        SetHeldStates(false, isHeldDesktop);
    }

    private void SetHeldStates(bool vrHeld, bool desktopHeld)
    {
        isHeldVR = vrHeld;
        isHeldDesktop = desktopHeld;

        bool nowOpen = IsOpen;
        if (nowOpen != wasOpen)
        {
            wasOpen = nowOpen;
            if (controller != null)
            {
                controller.OnTapStateChanged(this, nowOpen);
            }
        }
    }

    private void Update()
    {
        bool anyButtonHeld =
            (Keyboard.current != null && Keyboard.current[desktopInteractKey].isPressed) ||
            (Mouse.current != null && Mouse.current.leftButton.isPressed) ||
            (Gamepad.current != null && (Gamepad.current.buttonSouth.isPressed || Gamepad.current.rightTrigger.isPressed));

        if (ignoreHoldUntilRelease && !anyButtonHeld)
        {
            ignoreHoldUntilRelease = false;
        }

        // Release Desktop hold as soon as all interact buttons are released
        if (isHeldDesktop)
        {
            if (!anyButtonHeld || !IsHovered)
            {
                SetHeldStates(isHeldVR, false);
            }
        }

        float targetOpen = IsOpen ? 1f : 0f;
        if (!Mathf.Approximately(currentOpenAmount, targetOpen))
        {
            currentOpenAmount = Mathf.MoveTowards(currentOpenAmount, targetOpen, Time.deltaTime * leverAnimSpeed);
            transform.localRotation = restLocalRotation * Quaternion.Euler(openTiltAngle * currentOpenAmount, 0f, 0f);
        }
    }
}
