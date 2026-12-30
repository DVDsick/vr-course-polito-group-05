using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// Singolo slot di posizionamento su un ripiano dello scaffale ("scaffale_pacchi.fbx").
/// Supporta tre flussi in modo trasparente:
/// 1) VR con XRSocketInteractor (se presente sullo slot).
/// 2) VR senza XRSocketInteractor (BoxCollider Trigger + snap cinematico al rilascio).
/// 3) Desktop tramite InteractableBase + DesktopRaycaster (mirando lo slot mentre si tiene un pacco
///    e premendo E / Click Sinistro per agganciarlo).
/// </summary>
public class ParcelShelfSocket : InteractableBase
{
    [Header("Intervallo Ripiano (0 - 999)")]
    [Range(0, 999)]
    [SerializeField] private int minCode = 0;
    [Range(0, 999)]
    [SerializeField] private int maxCode = 249;

    [Header("Regole di Posizionamento")]
    [Tooltip("Se vero, permette di appoggiare anche un pacco col codice sbagliato (nessun blocco/respingimento).")]
    [SerializeField] private bool allowWrongPlacement = true;
    [Tooltip("Se vero, colora la sagoma in verde/rosso in base alla correttezza; se falso usa sempre il colore neutro/valido per non spoilerare.")]
    [SerializeField] private bool showValidationColorInHover = false;
    [Tooltip("Forza di respingimento usata solo quando allowWrongPlacement è false.")]
    [SerializeField] private float rejectImpulse = 1.8f;

    [Header("Feedback Visivo (Sagoma Hover)")]
    [Tooltip("Oggetto opzionale (es. cubo semitrasparente) mostrato quando un pacco è in hover sullo slot.")]
    [SerializeField] private GameObject hoverGhostObject;
    [SerializeField] private Color validColor = new Color(0.20f, 0.75f, 1.00f, 0.35f);
    [SerializeField] private Color invalidColor = new Color(0.95f, 0.20f, 0.20f, 0.40f);

    [Header("Audio (opzionale - collegabile in Inspector)")]
    [SerializeField] private AudioSource slotAudioSource;
    [SerializeField] private AudioClip snapClip;

    [Header("Aptica VR")]
    [SerializeField] private float hapticAmplitude = 0.25f;
    [SerializeField] private float hapticDuration = 0.08f;

    [Header("Eventi")]
    [SerializeField] private UnityEvent<ParcelData> onValidParcelPlaced;
    [SerializeField] private UnityEvent<ParcelData> onWrongParcelPlaced;
    [SerializeField] private UnityEvent<ParcelData> onParcelRemoved;

    public static bool IsAnyHovered => desktopHoveredCount > 0;
    private static int desktopHoveredCount;

    private XRSocketInteractor xrSocket;
    private Collider desktopRaycastCollider;
    private Renderer[] ghostRenderers;
    private MaterialPropertyBlock ghostPropBlock;

    private ParcelData currentParcel;
    private ParcelData hoveringTriggerParcel;
    private bool countedAsDesktopHovered;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int LegacyColorId = Shader.PropertyToID("_Color");

    public int MinCode => minCode;
    public int MaxCode => maxCode;
    public bool IsOccupied => currentParcel != null;
    public ParcelData CurrentParcel => currentParcel;
    public bool HasValidParcel => currentParcel != null && IsCodeValid(currentParcel.ParcelCode);

    public override bool CanInteract =>
        base.CanInteract &&
        !IsOccupied &&
        ParcelData.ActiveDesktopHeldParcel != null;

    protected override bool InvokeInteractOnXRSelect => false;

    /// <summary>Evento C# interno usato da ShelfManager per aggiornare il conteggio.</summary>
    public event Action<ParcelShelfSocket> OnOccupancyChanged;

    protected override void Awake()
    {
        xrSocket = GetComponent<XRSocketInteractor>();

        // Se esiste un collider non-trigger sullo slot (per DesktopRaycaster), lo abilitiamo solo mentre si tiene un pacco
        foreach (Collider col in GetComponents<Collider>())
        {
            if (!col.isTrigger)
            {
                desktopRaycastCollider = col;
                break;
            }
        }

        CacheGhostRenderers();
        SetGhostVisible(false, validColor);

        base.Awake();
        UpdateDesktopColliderState();
    }

    private void OnEnable()
    {
        if (xrSocket != null)
        {
            xrSocket.hoverEntered.AddListener(HandleXRSocketHoverEntered);
            xrSocket.hoverExited.AddListener(HandleXRSocketHoverExited);
            xrSocket.selectEntered.AddListener(HandleXRSocketSelectEntered);
            xrSocket.selectExited.AddListener(HandleXRSocketSelectExited);
        }
    }

    protected override void OnDisable()
    {
        if (xrSocket != null)
        {
            xrSocket.hoverEntered.RemoveListener(HandleXRSocketHoverEntered);
            xrSocket.hoverExited.RemoveListener(HandleXRSocketHoverExited);
            xrSocket.selectEntered.RemoveListener(HandleXRSocketSelectEntered);
            xrSocket.selectExited.RemoveListener(HandleXRSocketSelectExited);
        }

        ClearDesktopHoverCount();
        SetGhostVisible(false, validColor);
        base.OnDisable();
    }

    private void Update()
    {
        UpdateDesktopColliderState();

        // Se usiamo il trigger manuale (senza XRSocketInteractor) e il pacco in hover viene rilasciato, fa snap.
        if (xrSocket == null && !IsOccupied && hoveringTriggerParcel != null)
        {
            if (!hoveringTriggerParcel.IsHeld && !hoveringTriggerParcel.IsSnappedToSlot)
            {
                ParcelData candidate = hoveringTriggerParcel;
                hoveringTriggerParcel = null;
                SetGhostVisible(false, validColor);
                TryAcceptParcel(candidate);
            }
            else
            {
                UpdateHoverPreviewForParcel(hoveringTriggerParcel);
            }
        }
    }

    /// <summary>Configura l'intervallo di codici accettato da questo slot.</summary>
    public void ConfigureRange(int min, int max)
    {
        minCode = Mathf.Clamp(min, 0, 999);
        maxCode = Mathf.Clamp(max, minCode, 999);
    }

    /// <summary>Mostra o nasconde la sagoma hover dall'esterno (usato da ParcelShelfRowZone).</summary>
    public void SetExternalHoverPreview(ParcelData parcel)
    {
        if (parcel == null || IsOccupied)
        {
            SetGhostVisible(false, validColor);
            return;
        }
        UpdateHoverPreviewForParcel(parcel);
    }

    /// <summary>Nasconde la sagoma hover di questo slot.</summary>
    public void ClearExternalHoverPreview()
    {
        if (!IsHovered && hoveringTriggerParcel == null)
        {
            SetGhostVisible(false, validColor);
        }
    }

    /// <summary>Verifica se il codice rientra nell'intervallo del ripiano.</summary>
    public bool IsCodeValid(int code)
    {
        return code >= minCode && code <= maxCode;
    }

    public override void OnHoverEnter()
    {
        base.OnHoverEnter();
        if (!countedAsDesktopHovered && IsHovered)
        {
            countedAsDesktopHovered = true;
            desktopHoveredCount++;
        }

        ParcelData held = ParcelData.ActiveDesktopHeldParcel;
        if (!IsOccupied && held != null)
        {
            UpdateHoverPreviewForParcel(held);
        }
    }

    public override void OnHoverExit()
    {
        base.OnHoverExit();
        ClearDesktopHoverCount();
        if (hoveringTriggerParcel == null)
        {
            SetGhostVisible(false, validColor);
        }
    }

    /// <summary>
    /// Invocato da DesktopRaycaster (E / Click Sinistro) mentre il giocatore tiene in mano un pacco.
    /// </summary>
    protected override void OnInteract()
    {
        if (IsOccupied) return;

        ParcelData held = ParcelData.ActiveDesktopHeldParcel;
        if (held == null) return;

        SetGhostVisible(false, validColor);
        TryAcceptParcel(held);
    }

    /// <summary>
    /// Prova ad agganciare un pacco allo slot rispettando allowWrongPlacement.
    /// </summary>
    public bool TryAcceptParcel(ParcelData parcel)
    {
        if (parcel == null || IsOccupied) return false;

        bool valid = IsCodeValid(parcel.ParcelCode);

        if (!valid && !allowWrongPlacement)
        {
            RejectParcel(parcel);
            return false;
        }

        SnapParcelKinematic(parcel, valid);
        return true;
    }

    /// <summary>
    /// Sgancia il pacco corrente dallo slot (es. quando il giocatore lo riafferra).
    /// </summary>
    public void DetachParcel(ParcelData parcel, bool restorePhysics = true)
    {
        if (parcel == null || currentParcel != parcel) return;

        currentParcel = null;
        parcel.NotifyDetachedFromSocket(this);

        if (restorePhysics && parcel.TryGetComponent(out Rigidbody rb))
        {
            rb.isKinematic = false;
            rb.useGravity = true;
        }

        onParcelRemoved?.Invoke(parcel);
        OnOccupancyChanged?.Invoke(this);
    }

    private void SnapParcelKinematic(ParcelData parcel, bool valid)
    {
        // Se era tenuto in mano su Desktop, rilascia la presa mantenendo il Rigidbody kinematic
        if (parcel.Grabbable != null && parcel.Grabbable.IsHeldDesktop)
        {
            parcel.Grabbable.ReleaseDesktopHold(keepKinematic: true);
        }

        if (parcel.TryGetComponent(out Rigidbody rb))
        {
            if (!rb.isKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            rb.isKinematic = true;
            rb.useGravity = false;
        }

        Transform attachTf = xrSocket != null && xrSocket.attachTransform != null
            ? xrSocket.attachTransform
            : transform;

        parcel.transform.SetPositionAndRotation(attachTf.position, attachTf.rotation);

        // Garantisce che la base inferiore del pacco poggi esattamente sul piano dello slot (anche per forme di altezza diversa)
        Physics.SyncTransforms();
        Renderer[] rends = parcel.GetComponentsInChildren<Renderer>(true);
        if (rends != null && rends.Length > 0)
        {
            float minY = rends[0].bounds.min.y;
            for (int i = 1; i < rends.Length; i++)
            {
                if (rends[i].bounds.min.y < minY) minY = rends[i].bounds.min.y;
            }
            float deltaY = attachTf.position.y - minY;
            if (Mathf.Abs(deltaY) > 0.0005f)
            {
                parcel.transform.position += Vector3.up * deltaY;
            }
        }

        currentParcel = parcel;
        parcel.NotifyAttachedToSocket(this);

        if (valid)
        {
            PlaySlotClip(snapClip);
            parcel.TrySendHapticImpulse(hapticAmplitude, hapticDuration);
            onValidParcelPlaced?.Invoke(parcel);
        }
        else
        {
            PlaySlotClip(snapClip);
            onWrongParcelPlaced?.Invoke(parcel);
        }

        OnOccupancyChanged?.Invoke(this);
    }

    private void RejectParcel(ParcelData parcel)
    {
        if (parcel.Grabbable != null && parcel.Grabbable.IsHeldDesktop)
        {
            parcel.Grabbable.ReleaseDesktopHold(keepKinematic: false);
        }

        if (parcel.TryGetComponent(out Rigidbody rb))
        {
            rb.isKinematic = false;
            rb.useGravity = true;
            Vector3 pushDir = (transform.forward + Vector3.up * 0.35f).normalized;
            rb.AddForce(pushDir * rejectImpulse, ForceMode.Impulse);
        }

        onWrongParcelPlaced?.Invoke(parcel);
    }

    private void OnTriggerEnter(Collider other)
    {
        if (xrSocket != null || IsOccupied) return;

        ParcelData parcel = other.GetComponentInParent<ParcelData>();
        if (parcel == null || parcel.IsSnappedToSlot) return;

        if (parcel.IsHeld)
        {
            hoveringTriggerParcel = parcel;
            UpdateHoverPreviewForParcel(parcel);
        }
    }

    private void OnTriggerExit(Collider other)
    {
        if (xrSocket != null || hoveringTriggerParcel == null) return;

        ParcelData parcel = other.GetComponentInParent<ParcelData>();
        if (parcel == hoveringTriggerParcel)
        {
            hoveringTriggerParcel = null;
            if (!IsHovered)
            {
                SetGhostVisible(false, validColor);
            }
        }
    }

    private void HandleXRSocketHoverEntered(HoverEnterEventArgs args)
    {
        if (IsOccupied) return;
        ParcelData parcel = args.interactableObject.transform.GetComponentInParent<ParcelData>();
        if (parcel != null)
        {
            UpdateHoverPreviewForParcel(parcel);
        }
    }

    private void HandleXRSocketHoverExited(HoverExitEventArgs _)
    {
        SetGhostVisible(false, validColor);
    }

    private void HandleXRSocketSelectEntered(SelectEnterEventArgs args)
    {
        SetGhostVisible(false, validColor);
        ParcelData parcel = args.interactableObject.transform.GetComponentInParent<ParcelData>();
        if (parcel == null) return;

        bool valid = IsCodeValid(parcel.ParcelCode);
        if (!valid && !allowWrongPlacement)
        {
            if (xrSocket.interactionManager != null)
            {
                xrSocket.interactionManager.SelectExit(xrSocket, args.interactableObject);
            }
            RejectParcel(parcel);
            return;
        }

        currentParcel = parcel;
        parcel.NotifyAttachedToSocket(this);

        if (valid)
        {
            PlaySlotClip(snapClip);
            parcel.TrySendHapticImpulse(hapticAmplitude, hapticDuration);
            onValidParcelPlaced?.Invoke(parcel);
        }
        else
        {
            PlaySlotClip(snapClip);
            onWrongParcelPlaced?.Invoke(parcel);
        }

        OnOccupancyChanged?.Invoke(this);
    }

    private void HandleXRSocketSelectExited(SelectExitEventArgs args)
    {
        ParcelData parcel = args.interactableObject.transform.GetComponentInParent<ParcelData>();
        if (parcel != null && currentParcel == parcel)
        {
            currentParcel = null;
            parcel.NotifyDetachedFromSocket(this);
            onParcelRemoved?.Invoke(parcel);
            OnOccupancyChanged?.Invoke(this);
        }
    }

    private void UpdateHoverPreviewForParcel(ParcelData parcel)
    {
        if (parcel == null || IsOccupied)
        {
            SetGhostVisible(false, validColor);
            return;
        }

        bool valid = IsCodeValid(parcel.ParcelCode);
        if (!showValidationColorInHover)
        {
            SetGhostVisible(true, validColor);
            return;
        }

        if (valid)
        {
            SetGhostVisible(true, validColor);
        }
        else
        {
            SetGhostVisible(true, invalidColor);
        }
    }

    private void UpdateDesktopColliderState()
    {
        if (desktopRaycastCollider == null) return;

        bool enableForDesktop = !IsOccupied && ParcelData.ActiveDesktopHeldParcel != null;
        if (desktopRaycastCollider.enabled != enableForDesktop)
        {
            desktopRaycastCollider.enabled = enableForDesktop;
            if (!enableForDesktop)
            {
                ClearDesktopHoverCount();
                if (hoveringTriggerParcel == null)
                {
                    SetGhostVisible(false, validColor);
                }
            }
        }
    }

    private void ClearDesktopHoverCount()
    {
        if (countedAsDesktopHovered)
        {
            countedAsDesktopHovered = false;
            desktopHoveredCount = Mathf.Max(0, desktopHoveredCount - 1);
        }
    }

    private void CacheGhostRenderers()
    {
        if (hoverGhostObject == null) return;
        ghostRenderers = hoverGhostObject.GetComponentsInChildren<Renderer>(true);
        ghostPropBlock = new MaterialPropertyBlock();
    }

    private void SetGhostVisible(bool visible, Color color)
    {
        if (hoverGhostObject == null) return;

        if (hoverGhostObject.activeSelf != visible)
        {
            hoverGhostObject.SetActive(visible);
        }

        if (!visible || ghostRenderers == null || ghostPropBlock == null) return;

        for (int i = 0; i < ghostRenderers.Length; i++)
        {
            Renderer rend = ghostRenderers[i];
            if (rend == null) continue;
            rend.GetPropertyBlock(ghostPropBlock);
            ghostPropBlock.SetColor(BaseColorId, color);
            ghostPropBlock.SetColor(LegacyColorId, color);
            rend.SetPropertyBlock(ghostPropBlock);
        }
    }

    private void PlaySlotClip(AudioClip clip)
    {
        if (clip == null) return;
        if (slotAudioSource != null)
        {
            slotAudioSource.PlayOneShot(clip);
        }
        else
        {
            PlayClip(clip);
        }
    }
}
