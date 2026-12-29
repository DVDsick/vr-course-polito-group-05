using UnityEngine;

/// <summary>
/// Dedicated placement slot on the drip tray under either the Cold or Hot tap.
/// - On Desktop: highlights and becomes clickable ONLY while the player holds a WaterCup and the slot is empty;
///   clicking snaps the held cup cleanly under that tap.
/// - In VR: releasing a WaterCup near the slot snaps it automatically (handled by WaterDispenserController).
/// </summary>
public class WaterDispenserSlot : InteractableBase
{
    [SerializeField] private WaterDispenserController controller;
    [SerializeField] private bool isHotSlot;

    public static bool IsAnyHovered => hoveredCount > 0;
    private static int hoveredCount;

    private Collider slotCollider;
    private Renderer indicatorRenderer;
    private WaterCup occupant;
    private bool countAsHovered;

    public bool IsHotSlot => isHotSlot;
    public WaterCup Occupant => occupant;
    public bool IsEmpty => occupant == null;

    public override bool CanInteract =>
        base.CanInteract &&
        occupant == null &&
        WaterCup.ActiveDesktopHeldCup != null;

    protected override bool InvokeInteractOnXRSelect => false;

    protected override void Awake()
    {
        slotCollider = GetComponent<Collider>();
        indicatorRenderer = GetComponentInChildren<Renderer>(true);
        base.Awake();
        if (controller == null)
        {
            controller = GetComponentInParent<WaterDispenserController>();
        }
        UpdateSlotVisibility();
    }

    protected override void OnDisable()
    {
        if (countAsHovered)
        {
            countAsHovered = false;
            hoveredCount = Mathf.Max(0, hoveredCount - 1);
        }
        base.OnDisable();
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

    public override void OnHoverExit()
    {
        base.OnHoverExit();
        if (countAsHovered)
        {
            countAsHovered = false;
            hoveredCount = Mathf.Max(0, hoveredCount - 1);
        }
    }

    public void Bind(WaterDispenserController owner, bool hot)
    {
        controller = owner;
        isHotSlot = hot;
    }

    public void SetOccupant(WaterCup cup)
    {
        occupant = cup;
        UpdateSlotVisibility();
    }

    public void ClearOccupant(WaterCup cup)
    {
        if (occupant == cup)
        {
            occupant = null;
            UpdateSlotVisibility();
        }
    }

    private void Update()
    {
        UpdateSlotVisibility();
    }

    private void UpdateSlotVisibility()
    {
        bool showForDesktopPlacement = occupant == null && WaterCup.ActiveDesktopHeldCup != null;

        // Only keep the collider enabled while holding a cup on Desktop so it never blocks taps or seated cups
        if (slotCollider != null && slotCollider.enabled != showForDesktopPlacement)
        {
            slotCollider.enabled = showForDesktopPlacement;
            if (!showForDesktopPlacement && countAsHovered)
            {
                countAsHovered = false;
                hoveredCount = Mathf.Max(0, hoveredCount - 1);
            }
        }

        if (indicatorRenderer != null && indicatorRenderer.enabled != (showForDesktopPlacement && IsHovered))
        {
            indicatorRenderer.enabled = showForDesktopPlacement && IsHovered;
        }
    }

    protected override void OnInteract()
    {
        WaterCup heldCup = WaterCup.ActiveDesktopHeldCup;
        if (heldCup == null || occupant != null) return;

        if (controller != null)
        {
            controller.SnapCupToSlot(heldCup, this);
        }
    }
}
