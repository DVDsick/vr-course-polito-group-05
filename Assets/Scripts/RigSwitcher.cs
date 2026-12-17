using StarterAssets;
using Unity.Cinemachine;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;

public class RigSwitcher : MonoBehaviour
{
    [Header("Rigs")]
    [SerializeField] private GameObject vrRig;          // XR Origin (XR Rig)
    [SerializeField] private GameObject xrSimulator;    // Optional: XR Interaction Simulator
    [SerializeField] private GameObject desktopRig;     // Your PC First-Person rig + its camera

    [Header("Settings")]
    [SerializeField] private bool startInVR = true;
    [SerializeField] private Key toggleKey = Key.F1;

    private bool isVRActive;
    private FirstPersonController desktopController;
    private XROrigin xrOrigin;

    private void Awake()
    {
        isVRActive = startInVR;
        ApplyRigState();
    }

    private void Start()
    {
        if (desktopRig != null)
            desktopController = desktopRig.GetComponentInChildren<FirstPersonController>(true);

        if (vrRig != null)
            xrOrigin = vrRig.GetComponentInChildren<XROrigin>(true);

        var handRotator = GetComponent<XRSimulatorGamepadHandRotator>();
        if (handRotator == null)
            handRotator = gameObject.AddComponent<XRSimulatorGamepadHandRotator>();
        handRotator.Initialize(vrRig, xrSimulator);
    }

    private void Update()
    {
        bool keyPressed = Keyboard.current != null && Keyboard.current[toggleKey].wasPressedThisFrame;
        bool gamepadPressed = Gamepad.current != null && Gamepad.current.buttonWest.wasPressedThisFrame;

        if (keyPressed || gamepadPressed)
        {
            SwitchRig();
        }
    }

    public void SwitchRig()
    {
        if (desktopRig != null && desktopController == null)
            desktopController = desktopRig.GetComponentInChildren<FirstPersonController>(true);
        if (vrRig != null && xrOrigin == null)
            xrOrigin = vrRig.GetComponentInChildren<XROrigin>(true);

        // Capture exact world floor position, horizontal look direction, and pitch from the active rig
        Vector3 worldFloorPos;
        Vector3 flatForward;
        float pitch = 0f;

        if (isVRActive)
        {
            Transform vrCam = xrOrigin != null && xrOrigin.Camera != null
                ? xrOrigin.Camera.transform
                : vrRig.transform;

            worldFloorPos = new Vector3(vrCam.position.x, vrRig.transform.position.y, vrCam.position.z);
            flatForward = Vector3.ProjectOnPlane(vrCam.forward, Vector3.up);
            if (flatForward.sqrMagnitude < 0.0001f)
                flatForward = Vector3.ProjectOnPlane(vrRig.transform.forward, Vector3.up);
            pitch = NormalizePitch(vrCam.eulerAngles.x);
        }
        else
        {
            Transform playerTf = desktopController != null ? desktopController.transform : desktopRig.transform;
            Transform camTf = desktopController != null && desktopController.CinemachineCameraTarget != null
                ? desktopController.CinemachineCameraTarget.transform
                : playerTf;

            worldFloorPos = playerTf.position;
            flatForward = Vector3.ProjectOnPlane(camTf.forward, Vector3.up);
            if (flatForward.sqrMagnitude < 0.0001f)
                flatForward = Vector3.ProjectOnPlane(playerTf.forward, Vector3.up);
            pitch = NormalizePitch(camTf.eulerAngles.x);
        }

        if (flatForward.sqrMagnitude < 0.0001f)
            flatForward = Vector3.forward;
        flatForward.Normalize();

        isVRActive = !isVRActive;
        ApplyRigState();

        // Apply captured pose to the newly activated rig so player & camera stay at the exact same spot
        if (isVRActive)
        {
            SyncVRRigToPose(worldFloorPos, flatForward);
        }
        else
        {
            SyncDesktopRigToPose(worldFloorPos, flatForward, pitch);
        }
    }

    private void SyncVRRigToPose(Vector3 worldFloorPos, Vector3 flatForward)
    {
        if (vrRig == null) return;

        CharacterController vrCC = vrRig.GetComponent<CharacterController>();
        bool hadCC = vrCC != null && vrCC.enabled;
        if (hadCC) vrCC.enabled = false;

        vrRig.transform.position = worldFloorPos;

        if (xrOrigin != null)
        {
            xrOrigin.MatchOriginUpCameraForward(Vector3.up, flatForward);

            float camY = xrOrigin.Camera != null ? xrOrigin.Camera.transform.position.y : worldFloorPos.y;
            xrOrigin.MoveCameraToWorldLocation(new Vector3(worldFloorPos.x, camY, worldFloorPos.z));

            // Keep XR Origin grounded at the exact floor Y
            Vector3 p = vrRig.transform.position;
            p.y = worldFloorPos.y;
            vrRig.transform.position = p;
        }
        else
        {
            vrRig.transform.rotation = Quaternion.LookRotation(flatForward, Vector3.up);
        }

        if (hadCC) vrCC.enabled = true;
    }

    private void SyncDesktopRigToPose(Vector3 worldFloorPos, Vector3 flatForward, float pitch)
    {
        if (desktopRig == null) return;

        Transform playerTf = desktopController != null ? desktopController.transform : desktopRig.transform;
        CharacterController pcCC = playerTf.GetComponent<CharacterController>();
        bool hadCC = pcCC != null && pcCC.enabled;
        if (hadCC) pcCC.enabled = false;

        float yaw = Quaternion.LookRotation(flatForward, Vector3.up).eulerAngles.y;
        playerTf.position = worldFloorPos;
        playerTf.rotation = Quaternion.Euler(0f, yaw, 0f);

        if (hadCC) pcCC.enabled = true;

        if (desktopController != null)
        {
            desktopController.ResetCameraPitch(pitch);
        }

        // Snap Cinemachine camera immediately so there is no blend/lag from the old position
        CinemachineCamera vcam = desktopRig.GetComponentInChildren<CinemachineCamera>(true);
        if (vcam != null)
        {
            vcam.PreviousStateIsValid = false;
        }
    }

    private static float NormalizePitch(float eulerX)
    {
        while (eulerX > 180f) eulerX -= 360f;
        while (eulerX < -180f) eulerX += 360f;
        return eulerX;
    }

    private void ApplyRigState()
    {
        if (vrRig != null) vrRig.SetActive(isVRActive);
        if (xrSimulator != null) xrSimulator.SetActive(isVRActive);
        if (desktopRig != null) desktopRig.SetActive(!isVRActive);

        // Lock cursor for Desktop FPS mode, unlock for VR/Simulator
        Cursor.lockState = isVRActive ? CursorLockMode.None : CursorLockMode.Locked;
        Cursor.visible = isVRActive;
    }
}
