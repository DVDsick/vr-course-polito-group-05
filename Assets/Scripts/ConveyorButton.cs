using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Pulsante interattivo di accensione/spegnimento sul nastro trasportatore (Conveyor_Button).
/// Eredita da InteractableBase così funziona automaticamente sia in VR (XRSimpleInteractable)
/// sia su Desktop (DesktopRaycaster: E / Click Sinistro), con highlight in hover.
/// </summary>
[RequireComponent(typeof(XRSimpleInteractable))]
public class ConveyorButton : InteractableBase
{
    [Header("Collegamento Nastro")]
    [Tooltip("Controller del nastro trasportatore. Se vuoto, viene cercato nel parent.")]
    [SerializeField] private ConveyorController conveyorController;

    [Tooltip("Tempo minimo tra due pressioni consecutive (secondi).")]
    [SerializeField] private float debounceSeconds = 0.25f;

    private float lastPressTime = -10f;

    protected override void Awake()
    {
        base.Awake();
        if (conveyorController == null)
        {
            conveyorController = GetComponentInParent<ConveyorController>();
        }
    }

    public void BindController(ConveyorController controller)
    {
        conveyorController = controller;
    }

    protected override void OnInteract()
    {
        if (Time.unscaledTime - lastPressTime < debounceSeconds) return;
        lastPressTime = Time.unscaledTime;

        if (conveyorController != null)
        {
            conveyorController.TogglePower();
        }
    }
}
