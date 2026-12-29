using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Interactive side cup stack dispenser on water_dispenser.
/// Spawns a fresh empty WaterCup from the finite stack on click (Desktop) or grab (VR).
/// Silent and non-interactive when empty.
/// </summary>
[RequireComponent(typeof(XRSimpleInteractable))]
public class WaterDispenserCupStack : InteractableBase
{
    [SerializeField] private WaterDispenserController controller;

    public override bool CanInteract =>
        base.CanInteract &&
        controller != null &&
        controller.HasRemainingCups &&
        !WaterCup.IsAnyHeldDesktop;

    // Handle VR selectEntered directly so we can hand the spawned cup straight to the grabbing hand
    protected override bool InvokeInteractOnXRSelect => false;

    protected override void Awake()
    {
        base.Awake();
        if (controller == null)
        {
            controller = GetComponentInParent<WaterDispenserController>();
        }
    }

    private void OnEnable()
    {
        if (XRInteractable != null)
        {
            XRInteractable.selectEntered.AddListener(OnXRSelectEntered);
        }
    }

    protected override void OnDisable()
    {
        if (XRInteractable != null)
        {
            XRInteractable.selectEntered.RemoveListener(OnXRSelectEntered);
        }
        base.OnDisable();
    }

    public void Bind(WaterDispenserController owner)
    {
        controller = owner;
    }

    protected override void OnInteract()
    {
        if (controller == null || !controller.HasRemainingCups) return;
        controller.DispenseCupForDesktop();
    }

    private void OnXRSelectEntered(SelectEnterEventArgs args)
    {
        if (controller == null || !controller.HasRemainingCups) return;
        controller.DispenseCupForVR(args.interactorObject, args.manager);
    }
}
