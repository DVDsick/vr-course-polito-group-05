using System;
using TMPro;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// Dati e stato di un pacco numerato (0-999).
/// - Aggiorna automaticamente le etichette TextMeshPro sul pacco (es. "042").
/// - Espone lo stato di presa (isHeld) sincronizzato con VR (XRGrabInteractable)
///   e Desktop (GrabbablePhysicsObject o controller esterni).
/// - Traccia lo slot dello scaffale a cui il pacco è attualmente agganciato.
/// </summary>
public class ParcelData : MonoBehaviour
{
    [Header("Identificazione Pacco")]
    [Tooltip("Codice numerico fisso del pacco (0 - 999), corrispondente all'etichetta stampata sulla texture.")]
    [Range(0, 999)]
    [SerializeField] private int parcelCode = 0;

    [Tooltip("Fascia di scaffale corrispondente al codice (0-249, 250-499, 500-749, 750-999).")]
    [SerializeField] private int shelfMinCode = 0;
    [SerializeField] private int shelfMaxCode = 249;

    [Tooltip("Etichette TextMeshPro 3D opzionali (lasciare vuoto se il numero è già nella texture).")]
    [SerializeField] private TMP_Text[] labelTexts;

    [Tooltip("Se attivo, rinomina il GameObject includendo il codice (es. Parcel_042).")]
    [SerializeField] private bool updateGameObjectName = false;

    [Header("Stato (sola lettura a runtime)")]
    [Tooltip("Vero mentre il pacco è afferrato dal giocatore (VR o Desktop).")]
    [SerializeField] private bool isHeld;

    private GrabbablePhysicsObject grabbable;
    private XRGrabInteractable xrGrab;
    private ParcelShelfSocket currentSocket;
    private XRBaseInputInteractor lastVrInteractor;
    private bool externalHoldFlag;

    /// <summary>Pacco attualmente tenuto in mano in modalità Desktop (per lo snap al click sugli slot).</summary>
    public static ParcelData ActiveDesktopHeldParcel { get; private set; }

    /// <summary>Codice intero del pacco (0-999).</summary>
    public int ParcelCode => parcelCode;

    /// <summary>Estremo inferiore della fascia di scaffale del pacco.</summary>
    public int ShelfMinCode => shelfMinCode;

    /// <summary>Estremo superiore della fascia di scaffale del pacco.</summary>
    public int ShelfMaxCode => shelfMaxCode;

    /// <summary>Codice formattato a 3 cifre (es. "042").</summary>
    public string FormattedCode => parcelCode.ToString("D3");

    /// <summary>Indica se il pacco è attualmente afferrato (VR, Desktop o flag esterno).</summary>
    public bool IsHeld => isHeld;

    /// <summary>Proprietà readonly: vero se il pacco è attualmente agganciato a uno slot dello scaffale.</summary>
    public bool IsSnappedToSlot => currentSocket != null;

    /// <summary>Slot dello scaffale a cui il pacco è attualmente agganciato (null se libero).</summary>
    public ParcelShelfSocket CurrentSocket => currentSocket;

    /// <summary>Vero se il pacco è agganciato a uno slot il cui intervallo contiene il codice del pacco.</summary>
    public bool IsPlacedCorrectly => currentSocket != null && currentSocket.IsCodeValid(parcelCode);

    /// <summary>Riferimento opzionale al GrabbablePhysicsObject del progetto.</summary>
    public GrabbablePhysicsObject Grabbable => grabbable;

    /// <summary>Evento invocato quando cambia lo stato di presa del pacco.</summary>
    public event Action<ParcelData, bool> OnHeldStateChanged;

    private void Awake()
    {
        grabbable = GetComponent<GrabbablePhysicsObject>();
        xrGrab = GetComponent<XRGrabInteractable>();
        UpdateShelfBandFromCode();

        if (labelTexts != null && labelTexts.Length > 0)
        {
            RefreshLabelVisuals();
        }
    }

    /// <summary>
    /// Calcola automaticamente la fascia di scaffale (0-249, 250-499, 500-749, 750-999) dal parcelCode.
    /// </summary>
    public void UpdateShelfBandFromCode()
    {
        parcelCode = Mathf.Clamp(parcelCode, 0, 999);
        int band = Mathf.Clamp(parcelCode / 250, 0, 3);
        shelfMinCode = band * 250;
        shelfMaxCode = band == 3 ? 999 : shelfMinCode + 249;
    }

    private void OnEnable()
    {
        if (xrGrab != null)
        {
            xrGrab.selectEntered.AddListener(HandleXRSelectEntered);
            xrGrab.selectExited.AddListener(HandleXRSelectExited);
        }
    }

    private void OnDisable()
    {
        if (xrGrab != null)
        {
            xrGrab.selectEntered.RemoveListener(HandleXRSelectEntered);
            xrGrab.selectExited.RemoveListener(HandleXRSelectExited);
        }

        if (ActiveDesktopHeldParcel == this)
        {
            ActiveDesktopHeldParcel = null;
        }
    }

    private void Update()
    {
        bool desktopHeld = grabbable != null && grabbable.IsHeldDesktop;
        bool vrHeld = xrGrab != null && xrGrab.isSelected && !(xrGrab.firstInteractorSelecting is XRSocketInteractor);
        bool combinedHeld = externalHoldFlag || desktopHeld || vrHeld;

        if (desktopHeld)
        {
            ActiveDesktopHeldParcel = this;
        }
        else if (ActiveDesktopHeldParcel == this)
        {
            ActiveDesktopHeldParcel = null;
        }

        if (combinedHeld != isHeld)
        {
            ApplyHeldState(combinedHeld);
        }
    }

    /// <summary>
    /// Imposta il codice del pacco (0-999) e aggiorna le etichette TMP.
    /// </summary>
    public void SetCode(int newCode)
    {
        parcelCode = Mathf.Clamp(newCode, 0, 999);
        UpdateShelfBandFromCode();
        RefreshLabelVisuals();

        if (updateGameObjectName)
        {
            gameObject.name = $"Parcel_{FormattedCode}";
        }
    }

    /// <summary>
    /// Aggiorna manualmente il flag isHeld (utile per controller Desktop personalizzati).
    /// </summary>
    public void SetHeld(bool held)
    {
        externalHoldFlag = held;
        bool desktopHeld = grabbable != null && grabbable.IsHeldDesktop;
        bool vrHeld = xrGrab != null && xrGrab.isSelected && !(xrGrab.firstInteractorSelecting is XRSocketInteractor);
        bool combinedHeld = externalHoldFlag || desktopHeld || vrHeld;

        if (combinedHeld != isHeld)
        {
            ApplyHeldState(combinedHeld);
        }
    }

    /// <summary>
    /// Aggiorna tutte le etichette TextMeshPro collegate al pacco con il codice a 3 cifre.
    /// </summary>
    public void RefreshLabelVisuals()
    {
        if (labelTexts == null) return;
        string text = FormattedCode;
        for (int i = 0; i < labelTexts.Length; i++)
        {
            if (labelTexts[i] != null)
            {
                labelTexts[i].text = text;
            }
        }
    }

    /// <summary>
    /// Invia un breve impulso aptico all'ultimo controller VR che ha afferrato il pacco (se disponibile).
    /// </summary>
    public void TrySendHapticImpulse(float amplitude = 0.25f, float duration = 0.08f)
    {
        if (lastVrInteractor != null)
        {
            lastVrInteractor.SendHapticImpulse(Mathf.Clamp01(amplitude), Mathf.Max(0.01f, duration));
        }
    }

    internal void NotifyAttachedToSocket(ParcelShelfSocket socket)
    {
        currentSocket = socket;
    }

    internal void NotifyDetachedFromSocket(ParcelShelfSocket socket)
    {
        if (currentSocket == socket)
        {
            currentSocket = null;
        }
    }

    private void ApplyHeldState(bool held)
    {
        isHeld = held;

        // Se il giocatore riafferra un pacco agganciato a uno slot, libera subito lo slot.
        if (isHeld && currentSocket != null)
        {
            currentSocket.DetachParcel(this, restorePhysics: false);
        }

        OnHeldStateChanged?.Invoke(this, isHeld);
    }

    private void HandleXRSelectEntered(SelectEnterEventArgs args)
    {
        if (args.interactorObject is XRSocketInteractor) return;

        if (args.interactorObject is XRBaseInputInteractor inputInteractor)
        {
            lastVrInteractor = inputInteractor;
        }

        if (!isHeld)
        {
            ApplyHeldState(true);
        }
    }

    private void HandleXRSelectExited(SelectExitEventArgs args)
    {
        if (args.interactorObject is XRSocketInteractor) return;

        bool stillDesktop = grabbable != null && grabbable.IsHeldDesktop;
        bool stillVr = xrGrab != null && xrGrab.isSelected && !(xrGrab.firstInteractorSelecting is XRSocketInteractor);
        bool combined = externalHoldFlag || stillDesktop || stillVr;
        if (combined != isHeld)
        {
            ApplyHeldState(combined);
        }
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        UpdateShelfBandFromCode();
        if (labelTexts != null && labelTexts.Length > 0)
        {
            RefreshLabelVisuals();
        }
    }
#endif
}
