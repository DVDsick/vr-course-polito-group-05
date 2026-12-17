using UnityEngine;

/// <summary>
/// Dynamically adjusts an AudioLowPassFilter's cutoff frequency based on whether a
/// dividing door is open or closed (and optionally whether the AudioListener is on
/// the same side of the wall). Simulates wall/door muffling without a raytraced plugin.
/// </summary>
[RequireComponent(typeof(AudioLowPassFilter))]
public class DoorLowPassOcclusion : MonoBehaviour
{
    [Header("Door & Filter")]
    [SerializeField] private HingedDoor targetDoor;
    [SerializeField] private AudioLowPassFilter lowPassFilter;

    [Header("Cutoff Frequencies (Hz)")]
    [Tooltip("Cutoff frequency when muffled behind the closed door/wall.")]
    [Range(200f, 10000f)]
    [SerializeField] private float closedCutoffHz = 1200f;

    [Tooltip("Cutoff frequency when the door is open or the listener is in the same room.")]
    [Range(5000f, 22000f)]
    [SerializeField] private float openCutoffHz = 22000f;

    [Tooltip("How quickly the cutoff frequency transitions (Hz/s factor).")]
    [Min(0.1f)]
    [SerializeField] private float blendSpeed = 6f;

    [Header("Optional Same-Room Bypass")]
    [Tooltip("If enabled, unmuffles automatically whenever the active camera/listener is on the same side of wallDividerX as this source.")]
    [SerializeField] private bool unmuffleWhenSameSideOfWall = true;
    [SerializeField] private float wallDividerX = 5.94f;

    private void Awake()
    {
        if (lowPassFilter == null)
        {
            lowPassFilter = GetComponent<AudioLowPassFilter>();
        }
        if (lowPassFilter != null)
        {
            lowPassFilter.cutoffFrequency = ShouldBeUnmuffled() ? openCutoffHz : closedCutoffHz;
        }
    }

    private void Update()
    {
        if (lowPassFilter == null) return;

        float targetHz = ShouldBeUnmuffled() ? openCutoffHz : closedCutoffHz;
        lowPassFilter.cutoffFrequency = Mathf.Lerp(
            lowPassFilter.cutoffFrequency,
            targetHz,
            1f - Mathf.Exp(-blendSpeed * Time.deltaTime)
        );
    }

    private bool ShouldBeUnmuffled()
    {
        if (targetDoor != null && targetDoor.IsOpen) return true;

        if (unmuffleWhenSameSideOfWall)
        {
            Camera cam = Camera.main;
            if (cam != null)
            {
                bool sourceIsBackOffice = transform.position.x < wallDividerX;
                bool listenerIsBackOffice = cam.transform.position.x < wallDividerX;
                if (sourceIsBackOffice == listenerIsBackOffice) return true;
            }
        }

        return false;
    }
}
