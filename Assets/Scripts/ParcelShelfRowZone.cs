using UnityEngine;

/// <summary>
/// Zona di posizionamento per un intero ripiano dello scaffale (es. fascia 0-249, 250-499, 500-749, 750-999).
/// Rende il posizionamento dei pacchi immediato sia in VR sia su Desktop:
/// - Desktop: puntando qualsiasi punto del ripiano (a qualsiasi distanza valida) mentre si tiene un pacco,
///   sceglie automaticamente lo slot libero più vicino al punto mirato, mostra la sua sagoma HoverGhost
///   e al click (E / Click Sinistro) lo aggancia.
/// - VR: avvicinando o toccando qualsiasi punto del ripiano con un pacco in mano, evidenzia lo slot libero
///   più vicino e al rilascio lo aggancia automaticamente.
/// </summary>
public class ParcelShelfRowZone : InteractableBase
{
    [Header("Slot del Ripiano")]
    [Tooltip("I 4 ParcelShelfSocket appartenenti a questo ripiano.")]
    [SerializeField] private ParcelShelfSocket[] rowSockets;

    public static bool IsAnyHovered => desktopHoveredCount > 0;
    private static int desktopHoveredCount;

    private Collider desktopRaycastCollider;
    private ParcelShelfSocket previewedSocket;
    private ParcelData hoveringTriggerParcel;
    private bool countedAsDesktopHovered;

    public override bool CanInteract =>
        base.CanInteract &&
        ParcelData.ActiveDesktopHeldParcel != null &&
        HasFreeSlot();

    protected override bool InvokeInteractOnXRSelect => false;

    protected override void Awake()
    {
        foreach (Collider col in GetComponents<Collider>())
        {
            if (!col.isTrigger)
            {
                desktopRaycastCollider = col;
                break;
            }
        }

        base.Awake();
        UpdateDesktopColliderState();
    }

    protected override void OnDisable()
    {
        ClearDesktopHoverCount();
        ClearPreview();
        base.OnDisable();
    }

    private void Update()
    {
        UpdateDesktopColliderState();

        // Modalità Desktop: aggiorna dinamicamente lo slot libero più vicino al punto mirato sul ripiano
        if (IsHovered && ParcelData.ActiveDesktopHeldParcel != null)
        {
            Vector3 refPoint = DesktopRaycaster.HasValidHit ? DesktopRaycaster.LastHitPoint : transform.position;
            UpdatePreviewForPoint(refPoint, ParcelData.ActiveDesktopHeldParcel);
        }
        else if (hoveringTriggerParcel != null)
        {
            // Modalità VR: quando il pacco entra nella zona del ripiano e viene rilasciato, aggancia allo slot più vicino
            if (!hoveringTriggerParcel.IsHeld && !hoveringTriggerParcel.IsSnappedToSlot)
            {
                ParcelData candidate = hoveringTriggerParcel;
                hoveringTriggerParcel = null;
                ParcelShelfSocket target = FindNearestFreeSocket(candidate.transform.position);
                ClearPreview();
                if (target != null)
                {
                    target.TryAcceptParcel(candidate);
                }
            }
            else if (hoveringTriggerParcel.IsHeld)
            {
                UpdatePreviewForPoint(hoveringTriggerParcel.transform.position, hoveringTriggerParcel);
            }
            else
            {
                hoveringTriggerParcel = null;
                ClearPreview();
            }
        }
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
        if (held != null)
        {
            Vector3 refPoint = DesktopRaycaster.HasValidHit ? DesktopRaycaster.LastHitPoint : transform.position;
            UpdatePreviewForPoint(refPoint, held);
        }
    }

    public override void OnHoverExit()
    {
        base.OnHoverExit();
        ClearDesktopHoverCount();
        if (hoveringTriggerParcel == null)
        {
            ClearPreview();
        }
    }

    protected override void OnInteract()
    {
        ParcelData held = ParcelData.ActiveDesktopHeldParcel;
        if (held == null) return;

        Vector3 refPoint = DesktopRaycaster.HasValidHit ? DesktopRaycaster.LastHitPoint : transform.position;
        ParcelShelfSocket target = FindNearestFreeSocket(refPoint);
        ClearPreview();

        if (target != null)
        {
            target.TryAcceptParcel(held);
        }
    }

    private void OnTriggerEnter(Collider other)
    {
        ParcelData parcel = other.GetComponentInParent<ParcelData>();
        if (parcel == null || parcel.IsSnappedToSlot || !parcel.IsHeld) return;
        // Ignora se è tenuto su Desktop (su Desktop comanda il mirino)
        if (parcel.Grabbable != null && parcel.Grabbable.IsHeldDesktop) return;

        hoveringTriggerParcel = parcel;
        UpdatePreviewForPoint(parcel.transform.position, parcel);
    }

    private void OnTriggerStay(Collider other)
    {
        if (hoveringTriggerParcel != null) return;
        ParcelData parcel = other.GetComponentInParent<ParcelData>();
        if (parcel == null || parcel.IsSnappedToSlot || !parcel.IsHeld) return;
        if (parcel.Grabbable != null && parcel.Grabbable.IsHeldDesktop) return;

        hoveringTriggerParcel = parcel;
        UpdatePreviewForPoint(parcel.transform.position, parcel);
    }

    private void OnTriggerExit(Collider other)
    {
        if (hoveringTriggerParcel == null) return;
        ParcelData parcel = other.GetComponentInParent<ParcelData>();
        if (parcel == hoveringTriggerParcel)
        {
            hoveringTriggerParcel = null;
            if (!IsHovered)
            {
                ClearPreview();
            }
        }
    }

    private bool HasFreeSlot()
    {
        if (rowSockets == null) return false;
        for (int i = 0; i < rowSockets.Length; i++)
        {
            if (rowSockets[i] != null && !rowSockets[i].IsOccupied) return true;
        }
        return false;
    }

    private ParcelShelfSocket FindNearestFreeSocket(Vector3 worldPoint)
    {
        if (rowSockets == null) return null;

        ParcelShelfSocket best = null;
        float bestDistSq = float.MaxValue;
        for (int i = 0; i < rowSockets.Length; i++)
        {
            ParcelShelfSocket s = rowSockets[i];
            if (s == null || s.IsOccupied) continue;

            float dSq = (s.transform.position - worldPoint).sqrMagnitude;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                best = s;
            }
        }
        return best;
    }

    private void UpdatePreviewForPoint(Vector3 worldPoint, ParcelData parcel)
    {
        ParcelShelfSocket best = FindNearestFreeSocket(worldPoint);
        if (best != previewedSocket)
        {
            if (previewedSocket != null)
            {
                previewedSocket.ClearExternalHoverPreview();
            }
            previewedSocket = best;
        }

        if (previewedSocket != null)
        {
            previewedSocket.SetExternalHoverPreview(parcel);
        }
    }

    private void ClearPreview()
    {
        if (previewedSocket != null)
        {
            previewedSocket.ClearExternalHoverPreview();
            previewedSocket = null;
        }
    }

    private void UpdateDesktopColliderState()
    {
        if (desktopRaycastCollider == null) return;

        bool shouldEnable = ParcelData.ActiveDesktopHeldParcel != null && HasFreeSlot();
        if (desktopRaycastCollider.enabled != shouldEnable)
        {
            desktopRaycastCollider.enabled = shouldEnable;
            if (!shouldEnable)
            {
                ClearDesktopHoverCount();
                if (hoveringTriggerParcel == null)
                {
                    ClearPreview();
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
}
