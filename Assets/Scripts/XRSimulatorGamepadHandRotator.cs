using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Simulation;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Movement;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Turning;

/// <summary>
/// Xbox / Gamepad controls for VR / XR Interaction Simulator:
/// - LT / RT: Left / Right hand Select (Grab & Interact), directly bridged into NearFarInteractor
///   so XRInteractionSimulator's simulated XRController state never cancels Gamepad trigger presses.
/// - LB / RB: Left / Right hand Activate & UI Press.
/// - Hold L3 (left stick click) + stick: rotate Left Hand (locomotion paused while held).
/// - Hold R3 (right stick click) + stick: rotate Right Hand (locomotion paused while held).
/// - Hold L3 + R3 + stick: rotate both hands (locomotion paused while held).
/// - D-Pad Up / Down (when not holding L3/R3): rotate (pitch) VR camera up / down.
/// </summary>
[DefaultExecutionOrder(-50)]
public class XRSimulatorGamepadHandRotator : MonoBehaviour, IXRInputValueReader<Vector2>
{
    [Header("References (auto-wired by RigSwitcher if left empty)")]
    [SerializeField] private XRInteractionSimulator simulator;
    [SerializeField] private GameObject vrRig;

    [Header("Rotation Settings")]
    [Tooltip("Hand rotation speed in degrees per second at full stick deflection.")]
    [SerializeField] private float handRotationDegreesPerSecond = 80f;
    [Tooltip("VR camera pitch speed in degrees per second using D-Pad Up/Down.")]
    [SerializeField] private float cameraPitchDegreesPerSecond = 45f;
    [Tooltip("Analog stick deadzone.")]
    [SerializeField] private float stickDeadzone = 0.15f;

    [Header("Trigger Thresholds")]
    [SerializeField] private float triggerPressThreshold = 0.25f;
    [SerializeField] private float triggerReleaseThreshold = 0.18f;

    private bool isRotatingHands;
    private TargetedDevices previousTargetedDevices = TargetedDevices.FPS;
    private Vector2 currentRotationDelta;
    private readonly List<Behaviour> pausedLocomotionProviders = new List<Behaviour>();

    private bool interactorsBound;
    private readonly List<GamepadCombinedButtonReader> boundButtonReaders = new List<GamepadCombinedButtonReader>();

    private sealed class GamepadCombinedButtonReader : IXRInputButtonReader
    {
        public readonly XRInputButtonReader Owner;
        public readonly bool IsLeftHand;
        public readonly bool IsTrigger; // true = LT/RT (Select), false = LB/RB (Activate / UI Press)

        private bool isPressed;
        private bool wasPerformedThisFrame;
        private bool wasCompletedThisFrame;
        private float currentValue;

        public GamepadCombinedButtonReader(XRInputButtonReader owner, bool isLeftHand, bool isTrigger)
        {
            Owner = owner;
            IsLeftHand = isLeftHand;
            IsTrigger = isTrigger;
        }

        public void UpdateState(Gamepad gamepad, float pressThreshold, float releaseThreshold)
        {
            bool prevPressed = isPressed;

            if (gamepad == null)
            {
                isPressed = false;
                currentValue = 0f;
            }
            else if (IsTrigger)
            {
                currentValue = IsLeftHand
                    ? gamepad.leftTrigger.ReadValue()
                    : gamepad.rightTrigger.ReadValue();
                isPressed = prevPressed
                    ? currentValue >= releaseThreshold
                    : currentValue >= pressThreshold;
            }
            else
            {
                isPressed = IsLeftHand
                    ? gamepad.leftShoulder.isPressed
                    : gamepad.rightShoulder.isPressed;
                currentValue = isPressed ? 1f : 0f;
            }

            wasPerformedThisFrame = isPressed && !prevPressed;
            wasCompletedThisFrame = !isPressed && prevPressed;
        }

        public void ResetState()
        {
            isPressed = false;
            wasPerformedThisFrame = false;
            wasCompletedThisFrame = false;
            currentValue = 0f;
        }

        public bool ReadIsPerformed()
        {
            return isPressed || Owner.ReadIsPerformed();
        }

        public bool ReadWasPerformedThisFrame()
        {
            return wasPerformedThisFrame || Owner.ReadWasPerformedThisFrame();
        }

        public bool ReadWasCompletedThisFrame()
        {
            return wasCompletedThisFrame || Owner.ReadWasCompletedThisFrame();
        }

        public float ReadValue()
        {
            return Mathf.Max(currentValue, Owner.ReadValue());
        }

        public bool TryReadValue(out float value)
        {
            float baseVal = 0f;
            bool baseOk = Owner.TryReadValue(out baseVal);
            if (isPressed || baseOk)
            {
                value = Mathf.Max(currentValue, baseVal);
                return true;
            }

            value = 0f;
            return false;
        }
    }

    public void Initialize(GameObject vrRigObject, GameObject simulatorObject)
    {
        if (vrRigObject != null)
            vrRig = vrRigObject;

        if (simulatorObject != null && simulator == null)
            simulator = simulatorObject.GetComponentInChildren<XRInteractionSimulator>(true);

        BindInteractorButtons();
    }

    private void BindInteractorButtons()
    {
        if (interactorsBound || vrRig == null)
            return;

        XRBaseInputInteractor[] interactors = vrRig.GetComponentsInChildren<XRBaseInputInteractor>(true);
        for (int i = 0; i < interactors.Length; i++)
        {
            XRBaseInputInteractor interactor = interactors[i];
            if (interactor == null)
                continue;

            bool isLeft = interactor.handedness == InteractorHandedness.Left;
            bool isRight = interactor.handedness == InteractorHandedness.Right;
            if (!isLeft && !isRight)
                continue;

            // LT / RT -> Select (Grab / Interact)
            if (interactor.selectInput != null)
            {
                var selectReader = new GamepadCombinedButtonReader(interactor.selectInput, isLeft, isTrigger: true);
                interactor.selectInput.bypass = selectReader;
                boundButtonReaders.Add(selectReader);
            }

            // LB / RB -> Activate
            if (interactor.activateInput != null)
            {
                var activateReader = new GamepadCombinedButtonReader(interactor.activateInput, isLeft, isTrigger: false);
                interactor.activateInput.bypass = activateReader;
                boundButtonReaders.Add(activateReader);
            }

            // LB / RB -> UI Press (for NearFarInteractor)
            if (interactor is NearFarInteractor nearFar && nearFar.uiPressInput != null)
            {
                var uiPressReader = new GamepadCombinedButtonReader(nearFar.uiPressInput, isLeft, isTrigger: false);
                nearFar.uiPressInput.bypass = uiPressReader;
                boundButtonReaders.Add(uiPressReader);
            }
        }

        interactorsBound = boundButtonReaders.Count > 0;
    }

    private void UnbindInteractorButtons()
    {
        for (int i = 0; i < boundButtonReaders.Count; i++)
        {
            var reader = boundButtonReaders[i];
            if (reader != null && reader.Owner != null && ReferenceEquals(reader.Owner.bypass, reader))
                reader.Owner.bypass = null;
        }
        boundButtonReaders.Clear();
        interactorsBound = false;
    }

    private void Update()
    {
        if (!interactorsBound && vrRig != null)
            BindInteractorButtons();

        Gamepad gamepad = Gamepad.current;
        bool vrActive = vrRig != null && vrRig.activeInHierarchy;

        // Always update Select/Activate/UI Press gamepad readers while VR rig is active
        for (int i = 0; i < boundButtonReaders.Count; i++)
        {
            if (vrActive)
                boundButtonReaders[i].UpdateState(gamepad, triggerPressThreshold, triggerReleaseThreshold);
            else
                boundButtonReaders[i].ResetState();
        }

        if (simulator == null)
            simulator = FindFirstObjectByType<XRInteractionSimulator>(FindObjectsInactive.Include);

        if (simulator == null || !simulator.isActiveAndEnabled)
        {
            ClearAllOverrides();
            return;
        }

        if (gamepad == null)
        {
            ClearAllOverrides();
            return;
        }

        float sensX = Mathf.Max(0.001f, simulator.rotateXSensitivity);
        float sensY = Mathf.Max(0.001f, simulator.rotateYSensitivity);

        // 1. L3 / R3 -> rotate Left / Right hand(s) with stick
        bool leftHeld = gamepad.leftStickButton.isPressed;
        bool rightHeld = gamepad.rightStickButton.isPressed;

        if (leftHeld || rightHeld)
        {
            if (!isRotatingHands)
                BeginHandRotation();

            if (leftHeld && rightHeld)
                simulator.targetedDeviceInput = TargetedDevices.LeftDevice | TargetedDevices.RightDevice;
            else if (leftHeld)
                simulator.targetedDeviceInput = TargetedDevices.LeftDevice;
            else
                simulator.targetedDeviceInput = TargetedDevices.RightDevice;

            Vector2 leftStick = ApplyDeadzone(gamepad.leftStick.ReadValue());
            Vector2 rightStick = ApplyDeadzone(gamepad.rightStick.ReadValue());

            Vector2 activeStick;
            if (leftHeld && rightHeld)
                activeStick = leftStick.sqrMagnitude >= rightStick.sqrMagnitude ? leftStick : rightStick;
            else if (leftHeld)
                activeStick = leftStick.sqrMagnitude > 0f ? leftStick : rightStick;
            else
                activeStick = rightStick.sqrMagnitude > 0f ? rightStick : leftStick;

            float degDelta = handRotationDegreesPerSecond * Time.deltaTime;
            currentRotationDelta = new Vector2(
                (activeStick.x * degDelta) / sensX,
                (activeStick.y * degDelta) / sensY);
            simulator.keyboardRotationDeltaInput.bypass = this;
            return;
        }

        if (isRotatingHands)
            EndHandRotation();

        // 2. D-Pad Up / Down -> rotate (pitch) VR camera up / down
        float dpadY = gamepad.dpad.ReadValue().y;
        if (simulator.targetedDeviceInput == TargetedDevices.FPS && Mathf.Abs(dpadY) > 0.1f)
        {
            float pitchDelta = (dpadY * cameraPitchDegreesPerSecond * Time.deltaTime) / sensY;
            currentRotationDelta = new Vector2(0f, pitchDelta);
            simulator.keyboardRotationDeltaInput.bypass = this;
        }
        else
        {
            ClearRotationOverride();
        }
    }

    private void BeginHandRotation()
    {
        isRotatingHands = true;
        currentRotationDelta = Vector2.zero;
        previousTargetedDevices = simulator.targetedDeviceInput;
        simulator.keyboardRotationDeltaInput.bypass = this;

        PauseLocomotionProviders();
    }

    private void EndHandRotation()
    {
        isRotatingHands = false;
        ClearRotationOverride();

        if (simulator != null)
            simulator.targetedDeviceInput = previousTargetedDevices;

        ResumeLocomotionProviders();
    }

    private void ClearRotationOverride()
    {
        currentRotationDelta = Vector2.zero;
        if (simulator != null && ReferenceEquals(simulator.keyboardRotationDeltaInput.bypass, this))
            simulator.keyboardRotationDeltaInput.bypass = null;
    }

    private void ClearAllOverrides()
    {
        if (isRotatingHands)
            EndHandRotation();
        else
            ClearRotationOverride();
    }

    private void PauseLocomotionProviders()
    {
        pausedLocomotionProviders.Clear();
        if (vrRig == null)
            return;

        PauseAllOfType<ContinuousMoveProvider>();
        PauseAllOfType<ContinuousTurnProvider>();
        PauseAllOfType<SnapTurnProvider>();
    }

    private void PauseAllOfType<T>() where T : Behaviour
    {
        T[] providers = vrRig.GetComponentsInChildren<T>(true);
        for (int i = 0; i < providers.Length; i++)
        {
            if (providers[i] != null && providers[i].enabled)
            {
                providers[i].enabled = false;
                pausedLocomotionProviders.Add(providers[i]);
            }
        }
    }

    private void ResumeLocomotionProviders()
    {
        for (int i = 0; i < pausedLocomotionProviders.Count; i++)
        {
            if (pausedLocomotionProviders[i] != null)
                pausedLocomotionProviders[i].enabled = true;
        }
        pausedLocomotionProviders.Clear();
    }

    private Vector2 ApplyDeadzone(Vector2 input)
    {
        float mag = input.magnitude;
        if (mag <= stickDeadzone)
            return Vector2.zero;

        float normalized = Mathf.Clamp01((mag - stickDeadzone) / (1f - stickDeadzone));
        return (input / mag) * normalized;
    }

    public Vector2 ReadValue()
    {
        return currentRotationDelta;
    }

    public bool TryReadValue(out Vector2 value)
    {
        if (currentRotationDelta.sqrMagnitude > 0f)
        {
            value = currentRotationDelta;
            return true;
        }

        value = Vector2.zero;
        return false;
    }

    private void OnDisable()
    {
        ClearAllOverrides();
    }

    private void OnDestroy()
    {
        ClearAllOverrides();
        UnbindInteractorButtons();
    }
}
