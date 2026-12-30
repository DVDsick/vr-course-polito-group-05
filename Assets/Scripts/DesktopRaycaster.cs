using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Desktop fallback raycaster (parachute). Talks exclusively to the Interactable contract:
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

    private Interactable currentTarget;

    /// <summary>Ultimo punto colpito dal raycast centrale (usato da ParcelShelfRowZone per scegliere lo slot più vicino).</summary>
    public static Vector3 LastHitPoint { get; private set; }
    public static bool HasValidHit { get; private set; }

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
        Interactable nextTarget = null;
        HasValidHit = false;

        RaycastHit[] hits = Physics.RaycastAll(ray, interactDistance, interactableLayers, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        for (int i = 0; i < hits.Length; i++)
        {
            Collider col = hits[i].collider;
            if (col == null) continue;

            // Ignora l'oggetto attualmente tenuto in mano su Desktop così non blocca il mirino sugli slot o pulsanti
            GrabbablePhysicsObject heldGrabbable = col.GetComponentInParent<GrabbablePhysicsObject>();
            if (heldGrabbable != null && heldGrabbable.IsHeldDesktop)
            {
                continue;
            }

            LastHitPoint = hits[i].point;
            HasValidHit = true;

            Interactable candidate = col.GetComponentInParent<Interactable>();
            if (candidate != null && candidate.CanInteract)
            {
                nextTarget = candidate;
            }
            break;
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
        bool gamepadPressed = Gamepad.current != null &&
            (Gamepad.current.buttonSouth.wasPressedThisFrame || Gamepad.current.rightTrigger.wasPressedThisFrame);

        if (keyPressed || mouseClicked || gamepadPressed)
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
