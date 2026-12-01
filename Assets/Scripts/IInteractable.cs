/// <summary>
/// Shared interaction contract implemented by all interactive objects in Sportello 3.
/// Decouples sensing (DesktopRaycaster / XR interactors) from concrete object reactions:
/// Sense -> Signal -> Invoke -> React.
/// </summary>
public interface IInteractable
{
    bool CanInteract { get; }
    string InteractionPrompt { get; }

    void OnHoverEnter();
    void OnHoverExit();
    void Interact();
}
