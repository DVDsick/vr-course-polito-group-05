using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Desktop fallback raycaster (parachute). Talks exclusively to the IInteractable contract:
/// Sense (center-screen raycast) -> Signal (hover + crosshair) -> Invoke (E / Left Click) -> React.
/// </summary>
public class DesktopRaycaster : MonoBehaviour
{
    [Header("Raycast Settings")]
    [SerializeField] private Camera desktopCamera;
    [SerializeField] private float interactDistance = 3.5f;
    [SerializeField] private LayerMask interactableLayers = ~0;

    [Header("Input")]
    [SerializeField] private Key interactKey = Key.E;
    [SerializeField] private bool allowLeftClick = true;

    [Header("Crosshair Feedback")]
    [SerializeField] private GameObject hoverBrackets;

    private IInteractable currentTarget;

    private void Awake()
    {
        if (desktopCamera == null)
        {
            desktopCamera = GetComponent<Camera>();
        }

        if (hoverBrackets != null)
        {
            hoverBrackets.SetActive(false);
        }
    }

    private void Update()
    {
        if (desktopCamera == null) return;

        UpdateRaycast();
        HandleInteractionInput();
    }

    private void OnDisable()
    {
        ClearCurrentTarget();
        UpdateCrosshairVisuals(false);
    }

    private void UpdateRaycast()
    {
        Ray ray = desktopCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
        IInteractable nextTarget = null;

        if (Physics.Raycast(ray, out RaycastHit hit, interactDistance, interactableLayers, QueryTriggerInteraction.Ignore))
        {
            IInteractable candidate = hit.collider.GetComponentInParent<IInteractable>();
            if (candidate != null && candidate.CanInteract)
            {
                nextTarget = candidate;
            }
        }

        if (!ReferenceEquals(nextTarget, currentTarget))
        {
            ClearCurrentTarget();
            currentTarget = nextTarget;
            currentTarget?.OnHoverEnter();
        }

        UpdateCrosshairVisuals(currentTarget != null);
    }

    private void ClearCurrentTarget()
    {
        if (currentTarget == null) return;

        currentTarget.OnHoverExit();
        currentTarget = null;
    }

    private void HandleInteractionInput()
    {
        if (currentTarget == null || !currentTarget.CanInteract) return;

        bool keyPressed = Keyboard.current != null && Keyboard.current[interactKey].wasPressedThisFrame;
        bool mouseClicked = allowLeftClick && Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame;

        if (keyPressed || mouseClicked)
        {
            currentTarget.Interact();
        }
    }

    private void UpdateCrosshairVisuals(bool isHovering)
    {
        if (hoverBrackets != null && hoverBrackets.activeSelf != isHovering)
        {
            hoverBrackets.SetActive(isHovering);
        }
    }

    private void OnDrawGizmos()
    {
        if (desktopCamera == null) return;
        Gizmos.color = currentTarget != null ? Color.green : Color.red;
        Vector3 origin = desktopCamera.transform.position;
        Gizmos.DrawLine(origin, origin + desktopCamera.transform.forward * interactDistance);
    }
}
