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
    [SerializeField] private float minMoveSpeed = 0.2f;
    [Tooltip("How fast volume fades in/out when starting or stopping.")]
    [SerializeField] private float fadeSpeed = 10f;

    private CharacterController characterController;
    private Vector3 lastPosition;
    private bool hasLastPosition;

    private void Awake()
    {
        characterController = GetComponent<CharacterController>();
        if (audioSource == null) audioSource = GetComponent<AudioSource>();

        if (audioSource != null)
        {
            audioSource.playOnAwake = false;
            audioSource.loop = true;
            audioSource.dopplerLevel = 0f;
            if (footstepLoopClip != null) audioSource.clip = footstepLoopClip;
            audioSource.volume = 0f;
        }
    }

    private void OnEnable()
    {
        hasLastPosition = false;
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

        float targetVolume = isMoving ? maxVolume : 0f;
        audioSource.volume = Mathf.MoveTowards(audioSource.volume, targetVolume, fadeSpeed * dt);

        if (audioSource.volume > 0.005f)
        {
            if (!audioSource.isPlaying) audioSource.Play();
        }
        else if (audioSource.isPlaying)
        {
            audioSource.Pause();
        }
    }
}
