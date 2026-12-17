using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;

/// <summary>
/// Trigger zone that transitions between two AudioMixerSnapshots when the player
/// (VR XR Origin or Desktop First-Person Rig) enters or exits the area.
/// </summary>
[RequireComponent(typeof(Collider))]
public class AudioZoneTrigger : MonoBehaviour
{
    [Header("Audio Mixer Snapshots")]
    [Tooltip("Snapshot blended in when the player enters this zone (e.g. BackOffice).")]
    [SerializeField] private AudioMixerSnapshot enterSnapshot;

    [Tooltip("Snapshot blended in when the player leaves this zone (e.g. MainHall).")]
    [SerializeField] private AudioMixerSnapshot exitSnapshot;

    [Tooltip("Blend duration in seconds for TransitionTo.")]
    [Min(0f)]
    [SerializeField] private float transitionSeconds = 1.5f;

    private readonly HashSet<Collider> activePlayerColliders = new HashSet<Collider>();

    private void Reset()
    {
        Collider col = GetComponent<Collider>();
        if (col != null) col.isTrigger = true;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (!IsPlayerCollider(other)) return;

        bool wasEmpty = activePlayerColliders.Count == 0;
        activePlayerColliders.Add(other);

        if (wasEmpty && enterSnapshot != null)
        {
            enterSnapshot.TransitionTo(transitionSeconds);
        }
    }

    private void OnTriggerExit(Collider other)
    {
        if (!activePlayerColliders.Remove(other)) return;

        if (activePlayerColliders.Count == 0 && exitSnapshot != null)
        {
            exitSnapshot.TransitionTo(transitionSeconds);
        }
    }

    private static bool IsPlayerCollider(Collider other)
    {
        if (other == null) return false;
        if (other.CompareTag("Player")) return true;
        if (other.GetComponent<CharacterController>() != null) return true;
        if (other.GetComponentInParent<Unity.XR.CoreUtils.XROrigin>() != null) return true;
        return false;
    }
}
