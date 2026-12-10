using UnityEngine;

/// <summary>
/// Interactable component placed on Safe_Door so the player can click/select
/// the open safe door to swing it shut before rotating the handle to re-lock it.
/// Only active/signalable while the door is open.
/// </summary>
public class SafeDoorInteractable : InteractableBase
{
    private SafeController controller;

    public override bool CanInteract => base.CanInteract && controller != null && controller.CanCloseDoor;

    public void Configure(SafeController safeController)
    {
        controller = safeController;
        RefreshInteractableState();
    }

    public void RefreshInteractableState()
    {
        bool canClose = controller != null && controller.CanCloseDoor;
        if (XRInteractable != null)
        {
            XRInteractable.enabled = canClose;
        }

        if (!canClose && IsHovered)
        {
            OnHoverExit();
        }
    }

    public override void OnHoverEnter()
    {
        base.OnHoverEnter();
        controller?.RefreshLcdColor();
    }

    public override void OnHoverExit()
    {
        base.OnHoverExit();
        controller?.RefreshLcdColor();
    }

    protected override void OnInteract()
    {
        controller?.CloseDoor();
    }
}
