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

    private void Start()
    {
        isVRActive = startInVR;
        ApplyRigState();
    }

    private void Update()
    {
        if (Keyboard.current != null && Keyboard.current[toggleKey].wasPressedThisFrame)
        {
            SwitchRig();
        }
    }

    public void SwitchRig()
    {
        // Copy position from the active rig to the next rig before switching
        Transform fromRig = isVRActive ? vrRig.transform : desktopRig.transform;
        Transform toRig = isVRActive ? desktopRig.transform : vrRig.transform;

        if (fromRig != null && toRig != null)
        {
            toRig.position = fromRig.position;
            toRig.rotation = Quaternion.Euler(0f, fromRig.eulerAngles.y, 0f);
        }

        isVRActive = !isVRActive;
        ApplyRigState();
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