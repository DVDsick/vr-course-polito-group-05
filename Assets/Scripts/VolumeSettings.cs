using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.UI;

/// <summary>
/// Drives an AudioMixer exposed volume parameter from a UI Slider (0.0001 to 1)
/// using logarithmic decibel conversion: Mathf.Log10(value) * 20f.
/// </summary>
public class VolumeSettings : MonoBehaviour
{
    private const float MinLinearVolume = 0.0001f;

    [Header("Audio Mixer")]
    [SerializeField] private AudioMixer mixer;
    [SerializeField] private string exposedParameterName = "MusicVolume";

    [Header("Optional UI")]
    [SerializeField] private Slider volumeSlider;

    private void OnEnable()
    {
        if (volumeSlider != null)
        {
            volumeSlider.minValue = MinLinearVolume;
            volumeSlider.maxValue = 1f;
        }
    }

    /// <summary>
    /// Called by the UI Slider's On Value Changed (0.0001 to 1).
    /// Converts linear slider value to decibels (-80 dB to 0 dB).
    /// </summary>
    public void SetMusicVolume(float value)
    {
        if (mixer == null) return;

        float clamped = Mathf.Clamp(value, MinLinearVolume, 1f);
        float dB = Mathf.Log10(clamped) * 20f;

        if (!mixer.SetFloat(exposedParameterName, dB))
        {
            Debug.LogWarning($"[VolumeSettings] No exposed parameter called '{exposedParameterName}' on '{mixer.name}'.", this);
        }
    }

    /// <summary>
    /// Releases code control of the parameter back to AudioMixer snapshots.
    /// </summary>
    public void ReleaseToSnapshots()
    {
        if (mixer != null)
        {
            mixer.ClearFloat(exposedParameterName);
        }
    }
}
