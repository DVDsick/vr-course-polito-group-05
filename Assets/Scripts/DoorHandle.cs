using UnityEngine;

/// <summary>
/// Attach this to a door handle (along with a Collider and optional XRSimpleInteractable)
/// so only interacting with the handle opens/closes the target HingedDoor.
/// </summary>
public class DoorHandle : InteractableBase
{
    [Tooltip("Target HingedDoor to toggle. Auto-finds in parent if left empty.")]
    [SerializeField] private HingedDoor targetDoor;

    protected override void Awake()
    {
        base.Awake();

        if (targetDoor == null)
        {
            targetDoor = GetComponentInParent<HingedDoor>();
        }
    }

    protected override void OnInteract()
    {
        if (targetDoor != null)
        {
            targetDoor.Toggle();
        }
    }
}
