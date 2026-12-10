using UnityEngine;

/// <summary>
/// Keeps a centered UI crosshair square at any screen aspect ratio or resolution
/// by snapping its size and position to exact integer screen pixels.
/// </summary>
[RequireComponent(typeof(RectTransform))]
public class SquareCrosshair : MonoBehaviour
{
    [Tooltip("Size of the square in reference canvas units (at 1920x1080).")]
    [SerializeField] private float referenceSize = 10f;
    [SerializeField] private int minPixelSize = 2;

    private RectTransform rectTransform;
    private Canvas rootCanvas;

    private float lastWidth = -1f;
    private float lastHeight = -1f;
    private float lastScaleFactor = -1f;

    private void Awake()
    {
        CacheReferences();
    }

    private void OnEnable()
    {
        CacheReferences();
        ForceRefresh();
    }

    private void LateUpdate()
    {
        if (rootCanvas == null)
        {
            CacheReferences();
            if (rootCanvas == null) return;
        }

        Rect pixelRect = rootCanvas.pixelRect;
        float scaleFactor = rootCanvas.scaleFactor;

        if (!Mathf.Approximately(pixelRect.width, lastWidth) ||
            !Mathf.Approximately(pixelRect.height, lastHeight) ||
            !Mathf.Approximately(scaleFactor, lastScaleFactor))
        {
            ApplySquarePixelSize(pixelRect, scaleFactor);
        }
    }

    private void CacheReferences()
    {
        if (rectTransform == null)
        {
            rectTransform = GetComponent<RectTransform>();
        }

        if (rootCanvas == null)
        {
            Canvas parentCanvas = GetComponentInParent<Canvas>();
            if (parentCanvas != null)
            {
                rootCanvas = parentCanvas.rootCanvas;
            }
        }
    }

    private void ForceRefresh()
    {
        lastWidth = -1f;
        lastHeight = -1f;
        lastScaleFactor = -1f;

        if (rootCanvas != null)
        {
            ApplySquarePixelSize(rootCanvas.pixelRect, rootCanvas.scaleFactor);
        }
    }

    private void ApplySquarePixelSize(Rect pixelRect, float scaleFactor)
    {
        if (rectTransform == null || scaleFactor <= 0f || pixelRect.width <= 0f || pixelRect.height <= 0f)
        {
            return;
        }

        lastWidth = pixelRect.width;
        lastHeight = pixelRect.height;
        lastScaleFactor = scaleFactor;

        // Enforce centered, non-stretched anchors and uniform scale.
        rectTransform.anchorMin = new Vector2(0.5f, 0.5f);
        rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
        rectTransform.pivot = new Vector2(0.5f, 0.5f);
        rectTransform.localScale = Vector3.one;

        // Compute an exact integer screen-pixel size so width == height in physical pixels.
        int pixelSize = Mathf.Max(minPixelSize, Mathf.RoundToInt(referenceSize * scaleFactor));

        // Snap edges to integer pixel boundaries around the screen center so sub-pixel rounding
        // never turns the square into an N x (N+1) rectangle on odd/even viewports.
        float halfW = pixelRect.width * 0.5f;
        float halfH = pixelRect.height * 0.5f;
        float left = Mathf.Round(halfW - pixelSize * 0.5f);
        float bottom = Mathf.Round(halfH - pixelSize * 0.5f);

        float offsetX = (left + pixelSize * 0.5f) - halfW;
        float offsetY = (bottom + pixelSize * 0.5f) - halfH;

        float canvasSize = pixelSize / scaleFactor;
        rectTransform.sizeDelta = new Vector2(canvasSize, canvasSize);
        rectTransform.anchoredPosition = new Vector2(offsetX / scaleFactor, offsetY / scaleFactor);
    }
}
