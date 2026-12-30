using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Gestisce uno o più scaffali di smistamento pacchi raccogliendo tutti i ParcelShelfSocket.
/// Espone il progresso corrente (pacchi riposti correttamente / totale lotto) e invoca
/// un evento quando l'intero lotto di pacchi è stato ordinato correttamente.
/// </summary>
public class ShelfManager : MonoBehaviour
{
    [Header("Scaffali e Nastro Collegati")]
    [Tooltip("Radici degli scaffali da monitorare. Se vuoto, cerca i ParcelShelfSocket nei figli di questo oggetto.")]
    [SerializeField] private Transform[] shelfRoots;
    [Tooltip("Opzionale: se assegnato, legge automaticamente la dimensione del lotto dal ConveyorController.")]
    [SerializeField] private ConveyorController conveyorController;
    [Tooltip("Numero di pacchi del lotto da ordinare (usato se conveyorController non è assegnato o in modalità continua).")]
    [SerializeField] private int fallbackTotalParcels = 8;

    [Header("Eventi")]
    [Tooltip("Invocato a ogni variazione: (pacchiCorretti, totaleLotto).")]
    [SerializeField] private UnityEvent<int, int> onProgressChanged;
    [Tooltip("Invocato una volta quando tutti i pacchi del lotto risultano riposti negli slot corretti.")]
    [SerializeField] private UnityEvent onBatchCompleted;

    private readonly List<ParcelShelfSocket> sockets = new List<ParcelShelfSocket>();
    private bool batchCompletedNotified;

    /// <summary>Elenco readonly di tutti gli slot monitorati.</summary>
    public IReadOnlyList<ParcelShelfSocket> Sockets => sockets;

    /// <summary>Numero di pacchi attualmente posizionati su uno slot con intervallo corretto.</summary>
    public int PlacedCorrectlyCount { get; private set; }

    /// <summary>Numero di pacchi attualmente posizionati su uno slot con intervallo errato.</summary>
    public int PlacedWronglyCount { get; private set; }

    /// <summary>Numero totale di pacchi attualmente appoggiati sugli scaffali.</summary>
    public int PlacedTotalCount => PlacedCorrectlyCount + PlacedWronglyCount;

    /// <summary>Obiettivo del lotto corrente.</summary>
    public int TotalParcelsTarget =>
        conveyorController != null && conveyorController.TotalBatchSize > 0
            ? conveyorController.TotalBatchSize
            : Mathf.Max(1, fallbackTotalParcels);

    /// <summary>Vero se tutti i pacchi del lotto sono stati riposti correttamente.</summary>
    public bool IsBatchCompleted => PlacedCorrectlyCount >= TotalParcelsTarget;

    private void Awake()
    {
        CollectSockets();
    }

    private void OnEnable()
    {
        SubscribeSockets(true);
        RecalculateProgress(notifyCompletion: false);
    }

    private void OnDisable()
    {
        SubscribeSockets(false);
    }

    /// <summary>
    /// Restituisce in modo rapido quanti pacchi sono stati riposti correttamente rispetto al totale del lotto.
    /// </summary>
    public void GetProgress(out int placedCorrectly, out int totalParcels)
    {
        placedCorrectly = PlacedCorrectlyCount;
        totalParcels = TotalParcelsTarget;
    }

    /// <summary>
    /// Reimposta lo stato di completamento del lotto (utile insieme a ConveyorController.ResetBatch()).
    /// </summary>
    public void ResetBatchProgress()
    {
        batchCompletedNotified = false;
        RecalculateProgress(notifyCompletion: false);
    }

    /// <summary>
    /// Raccoglie tutti i ParcelShelfSocket dai shelfRoots (o dai figli di questo GameObject).
    /// </summary>
    public void CollectSockets()
    {
        SubscribeSockets(false);
        sockets.Clear();

        if (shelfRoots != null && shelfRoots.Length > 0)
        {
            for (int i = 0; i < shelfRoots.Length; i++)
            {
                if (shelfRoots[i] == null) continue;
                sockets.AddRange(shelfRoots[i].GetComponentsInChildren<ParcelShelfSocket>(true));
            }
        }
        else
        {
            sockets.AddRange(GetComponentsInChildren<ParcelShelfSocket>(true));
        }

        if (isActiveAndEnabled)
        {
            SubscribeSockets(true);
        }
    }

    private void SubscribeSockets(bool subscribe)
    {
        for (int i = 0; i < sockets.Count; i++)
        {
            if (sockets[i] == null) continue;
            if (subscribe)
            {
                sockets[i].OnOccupancyChanged += HandleSocketOccupancyChanged;
            }
            else
            {
                sockets[i].OnOccupancyChanged -= HandleSocketOccupancyChanged;
            }
        }
    }

    private void HandleSocketOccupancyChanged(ParcelShelfSocket _)
    {
        RecalculateProgress(notifyCompletion: true);
    }

    private void RecalculateProgress(bool notifyCompletion)
    {
        int correct = 0;
        int wrong = 0;

        for (int i = 0; i < sockets.Count; i++)
        {
            ParcelShelfSocket socket = sockets[i];
            if (socket == null || !socket.IsOccupied) continue;

            if (socket.HasValidParcel) correct++;
            else wrong++;
        }

        PlacedCorrectlyCount = correct;
        PlacedWronglyCount = wrong;

        int target = TotalParcelsTarget;
        onProgressChanged?.Invoke(PlacedCorrectlyCount, target);

        if (notifyCompletion && !batchCompletedNotified && PlacedCorrectlyCount >= target)
        {
            batchCompletedNotified = true;
            onBatchCompleted?.Invoke();
        }
        else if (PlacedCorrectlyCount < target)
        {
            batchCompletedNotified = false;
        }
    }
}
