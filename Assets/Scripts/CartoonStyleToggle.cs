using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Toggles the full-screen Cartoon Outline URP Renderer Feature on/off
/// from the Inspector (Edit &amp; Play mode) or at runtime via a keyboard shortcut.
/// </summary>
[ExecuteAlways]
public class CartoonStyleToggle : MonoBehaviour
{
    [Header("State")]
    [Tooltip("Enable or disable the cartoon outline & light cel-shading pass.")]
    [SerializeField] private bool enableCartoonStyle = true;

    [Header("Runtime Shortcut (Desktop)")]
    [Tooltip("Press this key in Play Mode to toggle the cartoon style on/off.")]
    [SerializeField] private Key toggleKey = Key.O;

    [Header("URP Renderers")]
    [Tooltip("URP Renderer assets that contain the CartoonOutlinePass feature.")]
    [SerializeField] private ScriptableRendererData[] targetRenderers;

    [Tooltip("Exact name of the FullScreenPassRendererFeature to toggle.")]
    [SerializeField] private string featureName = "CartoonOutlinePass";

    public bool IsEnabled => enableCartoonStyle;

    private void OnEnable()
    {
        ApplyState(enableCartoonStyle);
    }

    private void OnValidate()
    {
        ApplyState(enableCartoonStyle);
    }

    private void Update()
    {
        if (!Application.isPlaying)
            return;

        if (Keyboard.current != null && toggleKey != Key.None && Keyboard.current[toggleKey].wasPressedThisFrame)
        {
            SetEnabled(!enableCartoonStyle);
        }
    }

    /// <summary>
    /// Programmatically enables or disables the cartoon outline pass.
    /// </summary>
    public void SetEnabled(bool enabled)
    {
        enableCartoonStyle = enabled;
        ApplyState(enableCartoonStyle);

        if (Application.isPlaying)
        {
            Debug.Log($"[CartoonStyleToggle] Cartoon outline {(enableCartoonStyle ? "ENABLED" : "DISABLED")}");
        }
    }

    private void ApplyState(bool active)
    {
        if (targetRenderers == null)
            return;

        for (int i = 0; i < targetRenderers.Length; i++)
        {
            ScriptableRendererData rendererData = targetRenderers[i];
            if (rendererData == null || rendererData.rendererFeatures == null)
                continue;

            bool changed = false;
            foreach (ScriptableRendererFeature feature in rendererData.rendererFeatures)
            {
                if (feature == null)
                    continue;

                if (string.Equals(feature.name, featureName, System.StringComparison.Ordinal))
                {
                    if (feature.isActive != active)
                    {
                        feature.SetActive(active);
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                rendererData.SetDirty();
            }
        }
    }
}
