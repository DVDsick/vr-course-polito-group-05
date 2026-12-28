using System.Collections;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Interactive brew button on the coffee machine.
/// Inherits InteractableBase so it works seamlessly with both VR (XRSimpleInteractable)
/// and Desktop (DesktopRaycaster: E / Left Click), with a physical press-in animation.
/// </summary>
[RequireComponent(typeof(XRSimpleInteractable))]
public class CoffeeMachineButton : InteractableBase
{
    [Header("Coffee Machine Link")]
    [SerializeField] private CoffeeMachineController controller;

    [Header("Press Animation")]
    [Tooltip("Inward press travel in meters (world space).")]
    [SerializeField] private float pressDepthMeters = 0.012f;
    [SerializeField] private float pressInDuration = 0.07f;
    [SerializeField] private float releaseDuration = 0.12f;
    [SerializeField] private float debounceSeconds = 0.25f;

    private Vector3 restLocalPosition;
    private Vector3 localPressDirection = Vector3.up;
    private float lastPressTime = -10f;
    private Coroutine pressAnimCoroutine;

    protected override void Awake()
    {
        base.Awake();
        if (controller == null)
        {
            controller = GetComponentInParent<CoffeeMachineController>();
        }

        restLocalPosition = transform.localPosition;
        CacheLocalPressDirection();
    }

    public void BindController(CoffeeMachineController owner)
    {
        controller = owner;
        CacheLocalPressDirection();
    }

    protected override void OnInteract()
    {
        if (Time.unscaledTime - lastPressTime < debounceSeconds) return;
        lastPressTime = Time.unscaledTime;

        if (pressAnimCoroutine != null)
        {
            StopCoroutine(pressAnimCoroutine);
        }
        pressAnimCoroutine = StartCoroutine(AnimatePressRoutine());

        if (controller != null)
        {
            controller.PressButton();
        }
    }

    private void CacheLocalPressDirection()
    {
        // Press inward along the opposite of the machine's front direction (world -X on the default layout)
        Vector3 worldInward = controller != null ? -controller.MachineFrontWorld : -Vector3.right;
        if (transform.parent != null)
        {
            Vector3 localDir = transform.parent.InverseTransformVector(worldInward);
            if (localDir.sqrMagnitude > 1e-10f)
            {
                localPressDirection = localDir;
                return;
            }
        }
        localPressDirection = Vector3.up * 0.01f;
    }

    private IEnumerator AnimatePressRoutine()
    {
        CacheLocalPressDirection();
        Vector3 pressedLocalPosition = restLocalPosition + localPressDirection * pressDepthMeters;

        float elapsed = 0f;
        while (elapsed < pressInDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / Mathf.Max(0.01f, pressInDuration)));
            transform.localPosition = Vector3.Lerp(restLocalPosition, pressedLocalPosition, t);
            yield return null;
        }

        elapsed = 0f;
        while (elapsed < releaseDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / Mathf.Max(0.01f, releaseDuration)));
            transform.localPosition = Vector3.Lerp(pressedLocalPosition, restLocalPosition, t);
            yield return null;
        }

        transform.localPosition = restLocalPosition;
        pressAnimCoroutine = null;
    }
}
