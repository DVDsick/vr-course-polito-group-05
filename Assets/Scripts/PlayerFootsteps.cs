using UnityEngine;

/// <summary>
/// Plays a continuous/looping footstep AudioClip while the attached CharacterController
/// (or Transform) is moving horizontally on the ground, and smoothly fades it out when stopped.
/// Works on both DesktopRig (PlayerCapsule) and XR Origin (XR Rig).
/// </summary>
[RequireComponent(typeof(AudioSource))]
public class PlayerFootsteps : MonoBehaviour
{
    [Header("Audio")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip footstepLoopClip;
    [Range(0f, 1f)]
    [SerializeField] private float maxVolume = 0.6f;

    [Header("Movement Detection")]
    [Tooltip("Minimum horizontal speed (m/s) before footsteps play.")]
    [SerializeField] private float minMoveSpeed = 0.15f;
    [Tooltip("How fast volume fades out when stopping.")]
    [SerializeField] private float fadeOutSpeed = 12f;
    [Tooltip("Start offset in seconds to skip leading silence on the first step.")]
    [Min(0f)]
    [SerializeField] private float startOffset = 0.05f;
    [Tooltip("Grace period (seconds) before stopping when direction changes or keys are tapped.")]
    [Min(0f)]
    [SerializeField] private float stopGraceTime = 0.15f;
    [Tooltip("Minimum time (seconds) between step restarts when rapidly tapping movement keys.")]
    [Min(0f)]
    [SerializeField] private float minRestartInterval = 0.45f;

    private CharacterController characterController;
    private Vector3 lastPosition;
    private bool hasLastPosition;
    private float notMovingTimer;
    private float lastStartTime = -10f;
    private AudioClip trimmedLoopClip;

    private void Awake()
    {
        characterController = GetComponent<CharacterController>();
        if (audioSource == null) audioSource = GetComponent<AudioSource>();

        if (audioSource != null)
        {
            audioSource.playOnAwake = false;
            audioSource.loop = true;
            audioSource.dopplerLevel = 0f;

            AudioClip sourceClip = footstepLoopClip != null ? footstepLoopClip : audioSource.clip;
            if (sourceClip != null)
            {
                trimmedLoopClip = CreateTrimmedLoopClip(sourceClip, startOffset);
                audioSource.clip = trimmedLoopClip != null ? trimmedLoopClip : sourceClip;
            }
            audioSource.volume = 0f;
        }
    }

    private void OnDestroy()
    {
        if (trimmedLoopClip != null)
        {
            Destroy(trimmedLoopClip);
            trimmedLoopClip = null;
        }
    }

    private static AudioClip CreateTrimmedLoopClip(AudioClip source, float offsetSeconds)
    {
        if (source == null || offsetSeconds <= 0.005f) return null;

        int channels = source.channels;
        int freq = source.frequency;
        int startSample = Mathf.Clamp(Mathf.RoundToInt(offsetSeconds * freq), 0, source.samples - 1);
        int remainingSamples = source.samples - startSample;
        if (remainingSamples <= freq / 20) return null;

        float[] data = new float[remainingSamples * channels];
        if (!source.GetData(data, startSample)) return null;

        // 5 ms micro-fade at both ends so the loop boundary never clicks
        int fadeSamples = Mathf.Min(Mathf.RoundToInt(0.005f * freq), remainingSamples / 4);
        for (int i = 0; i < fadeSamples; i++)
        {
            float gain = (float)i / fadeSamples;
            int tailIdx = remainingSamples - 1 - i;
            for (int c = 0; c < channels; c++)
            {
                data[i * channels + c] *= gain;
                data[tailIdx * channels + c] *= gain;
            }
        }

        AudioClip trimmed = AudioClip.Create(source.name + "_SeamlessLoop", remainingSamples, channels, freq, false);
        trimmed.SetData(data, 0);
        return trimmed;
    }

    private void OnEnable()
    {
        hasLastPosition = false;
        notMovingTimer = 0f;
    }

    private void OnDisable()
    {
        if (audioSource != null && audioSource.isPlaying)
        {
            audioSource.Stop();
            audioSource.volume = 0f;
        }
    }

    private void Update()
    {
        if (audioSource == null || audioSource.clip == null) return;

        float dt = Time.deltaTime;
        if (dt <= 0.0001f) return;

        Vector3 currentPos = transform.position;
        if (!hasLastPosition)
        {
            lastPosition = currentPos;
            hasLastPosition = true;
            return;
        }

        Vector3 horizontalDelta = currentPos - lastPosition;
        horizontalDelta.y = 0f;
        float horizontalSpeed = horizontalDelta.magnitude / dt;
        lastPosition = currentPos;

        bool grounded = characterController == null || !characterController.enabled || characterController.isGrounded;
        bool isMoving = grounded && horizontalSpeed >= minMoveSpeed;

        if (isMoving)
        {
            notMovingTimer = 0f;
            if (!audioSource.isPlaying)
            {
                if (Time.time - lastStartTime >= minRestartInterval)
                {
                    audioSource.time = trimmedLoopClip != null
                        ? 0f
                        : Mathf.Clamp(startOffset, 0f, Mathf.Max(0f, audioSource.clip.length - 0.01f));
                    audioSource.volume = maxVolume;
                    audioSource.Play();
                    lastStartTime = Time.time;
                }
            }
            else
            {
                audioSource.volume = maxVolume;
            }
        }
        else if (audioSource.isPlaying)
        {
            notMovingTimer += dt;
            if (notMovingTimer >= stopGraceTime)
            {
                audioSource.volume = Mathf.MoveTowards(audioSource.volume, 0f, fadeOutSpeed * dt);
                if (audioSource.volume <= 0.005f)
                {
                    audioSource.Stop();
                    audioSource.volume = 0f;
                }
            }
        }
    }
}
