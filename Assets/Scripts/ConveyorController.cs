using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Controlla il nastro trasportatore ("nastro_trasportatore.fbx"):
/// - Accensione/spegnimento tramite TogglePower() (collegato a ConveyorButton o eventi esterni).
/// - Animazione fisica del pulsante Conveyor_Button lungo -X locale (andata/ritorno).
/// - Indicatore LED emissivo (verde = acceso, rosso = spento) via MaterialPropertyBlock.
/// - Rotazione dei 15 rulli (figli di Conveyor_Rollers) attorno all'asse locale X.
/// - Trasporto fluido dei Rigidbody presenti nella zona trigger verso Parcel_EndPoint,
///   con frenata dolce vicino al fine corsa e stop immediato se il pacco è afferrato (isHeld).
/// - Spawner opzionale su Parcel_SpawnPoint (modalità Lotto Finito bilanciato o Spawn Continuo).
/// </summary>
public class ConveyorController : MonoBehaviour
{
    public enum SpawnMode
    {
        FiniteBatch,
        ContinuousRandom
    }

    [Header("Stato Nastro")]
    [Tooltip("Se vero, il nastro parte già acceso all'avvio della scena.")]
    [SerializeField] private bool startRunning = false;

    [Header("Riferimenti Gerarchia (auto-risolti se vuoti)")]
    [SerializeField] private Transform buttonTransform;
    [SerializeField] private Renderer ledRenderer;
    [SerializeField] private Transform rollersContainer;
    [SerializeField] private Transform parcelSpawnPoint;
    [SerializeField] private Transform parcelEndPoint;
    [Tooltip("Oggetto Conveyor_Curtain usato per far partire i pacchi interamente nascosti dietro la tendina.")]
    [SerializeField] private Transform curtainTransform;
    [Tooltip("Se vero, i pacchi spawnano interamente dietro la tendina in scorrimento guidato finché non superano il muro/telaio posteriore.")]
    [SerializeField] private bool emergeFromBehindCurtain = true;
    [Tooltip("Margine di sicurezza (m) tra la faccia anteriore del pacco allo spawn e la tendina.")]
    [SerializeField] private float curtainSpawnGap = 0.015f;
    [Tooltip("BoxCollider Trigger posizionato sopra i rulli. Può stare su questo oggetto o su un figlio.")]
    [SerializeField] private BoxCollider beltTriggerZone;

    [Header("Animazione Pulsante (+X locale)")]
    [Tooltip("Corsa del pulsante in metri lungo l'asse locale X positivo.")]
    [SerializeField] private float buttonPressDepthMeters = 0.012f;
    [SerializeField] private float buttonPressInDuration = 0.07f;
    [SerializeField] private float buttonReleaseDuration = 0.12f;

    [Header("LED Emissivo")]
    [SerializeField] private Color ledOnColor = new Color(0.10f, 0.90f, 0.25f, 1f);
    [SerializeField] private Color ledOffColor = new Color(0.90f, 0.12f, 0.12f, 1f);
    [SerializeField] private float ledEmissionIntensity = 2.0f;

    [Header("Movimento Rulli e Trasporto Pacchi")]
    [Tooltip("Velocità angolare dei rulli (gradi al secondo attorno all'asse locale X).")]
    [SerializeField] private float rollerSpeedDegPerSec = 540f;
    [Tooltip("Spunta se i rulli ruotano nel verso opposto rispetto al movimento dei pacchi.")]
    [SerializeField] private bool invertRollerRotation = false;
    [Tooltip("Se vero, la velocità lineare dei pacchi è calcolata automaticamente da ω · r (raggio del rullo).")]
    [SerializeField] private bool syncSpeedWithRollers = true;
    [Tooltip("Raggio del rullo in metri (auto-calcolato dai bounds del primo rullo se 0).")]
    [SerializeField] private float rollerRadius = 0.035f;
    [Tooltip("Velocità lineare manuale dei pacchi sul nastro (m/s), usata solo se syncSpeedWithRollers è disattivato.")]
    [SerializeField] private float beltLinearSpeed = 0.33f;
    [Tooltip("Distanza dal Parcel_EndPoint a cui il pacco inizia a rallentare dolcemente (m).")]
    [SerializeField] private float endStopSlowdownDistance = 0.35f;
    [Tooltip("Distanza dal Parcel_EndPoint a cui il pacco si ferma davanti alla barra (m).")]
    [SerializeField] private float endStopDistance = 0.12f;
    [Tooltip("Fattore di smoothing per l'accelerazione/decelerazione sul nastro.")]
    [SerializeField] private float velocitySmoothing = 10f;

    [Header("Spawner Automatico Pacchi")]
    [SerializeField] private bool enableAutoSpawn = true;
    [Tooltip("Lista dei prefab dei pacchi con codice fisso già stampato sulla texture.")]
    [SerializeField] private List<GameObject> parcelPrefabs = new List<GameObject>();
    [SerializeField] private SpawnMode spawnMode = SpawnMode.FiniteBatch;
    [Tooltip("Numero totale di pacchi nel lotto (usato in FiniteBatch; 0 = 1 per ogni prefab in lista).")]
    [SerializeField] private int batchParcelCount = 10;
    [Tooltip("Secondi tra uno spawn e il successivo.")]
    [SerializeField] private float spawnInterval = 3.5f;
    [Tooltip("Numero massimo di pacchi attivi contemporaneamente non ancora posizionati sugli scaffali (0 = illimitato).")]
    [SerializeField] private int maxActiveParcels = 0;
    [Tooltip("Raggio libero richiesto attorno a Parcel_SpawnPoint prima di generare un nuovo pacco (m).")]
    [SerializeField] private float spawnClearanceRadius = 0.22f;
    [Tooltip("Se vero, ruota casualmente ogni pacco attorno all'asse verticale Y al momento dello spawn.")]
    [SerializeField] private bool randomizeYawOnSpawn = true;
    [Tooltip("Se vero (con randomizeYawOnSpawn attivo), limita la rotazione casuale a multipli di 90°.")]
    [SerializeField] private bool snapYawTo90Degrees = false;

    [Header("Audio (opzionale - collegabile in Inspector)")]
    [SerializeField] private AudioSource rollerLoopAudioSource;
    [SerializeField] private AudioClip rollerLoopClip;
    [SerializeField] private AudioSource buttonAudioSource;
    [SerializeField] private AudioClip buttonClickClip;
    [Tooltip("Pitch minimo del suono rulli durante il rallentamento.")]
    [SerializeField] private float rollerLoopMinPitch = 0.65f;

    [Header("Rampa Avvio / Arresto")]
    [Tooltip("Secondi necessari per raggiungere la velocità massima all'accensione.")]
    [SerializeField] private float spinUpDuration = 0.8f;
    [Tooltip("Secondi necessari per fermarsi completamente allo spegnimento.")]
    [SerializeField] private float spinDownDuration = 1.4f;

    [Header("Eventi")]
    [SerializeField] private UnityEvent<bool> onPowerChanged;
    [SerializeField] private UnityEvent onButtonPressed;
    [SerializeField] private UnityEvent<ParcelData> onParcelSpawned;
    [SerializeField] private UnityEvent onBatchSpawnCompleted;

    private bool isRunning;
    private Vector3 buttonRestLocalPos;
    private Coroutine buttonAnimCoroutine;
    private MaterialPropertyBlock ledPropBlock;
    private Transform[] rollers = new Transform[0];

    private struct EmergingParcel
    {
        public ParcelData parcel;
        public Rigidbody rb;
        public Vector3 currentPos;
        public Vector3 beltDir;
        public float releaseProj;
    }

    private readonly HashSet<Rigidbody> bodiesOnBelt = new HashSet<Rigidbody>();
    private readonly List<Rigidbody> bodyRemovalBuffer = new List<Rigidbody>();
    private readonly List<EmergingParcel> emergingParcels = new List<EmergingParcel>();
    private readonly List<ParcelData> spawnedParcels = new List<ParcelData>();
    private readonly Queue<GameObject> pendingBatchPrefabs = new Queue<GameObject>();
    private readonly Collider[] spawnOverlapBuffer = new Collider[12];
    private readonly Collider[] beltOverlapBuffer = new Collider[24];

    private float spawnTimer;
    private bool batchSpawnNotified;
    private int totalBatchSize;
    private float currentSpeedFactor;
    private float rollerLoopBaseVolume = 0.4f;
    private float rollerLoopBasePitch = 1f;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int LegacyColorId = Shader.PropertyToID("_Color");
    private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

    public bool IsRunning => isRunning;
    public int TotalBatchSize => totalBatchSize;
    public int SpawnedCount => spawnedParcels.Count;

    private void Awake()
    {
        AutoResolveReferences();

        if (buttonTransform != null)
        {
            buttonRestLocalPos = buttonTransform.localPosition;
        }

        CacheRollers();
        InitLedPropertyBlock();
        SetupBeltTriggerRelay();
        PrepareBatchQueue();

        if (rollerLoopAudioSource != null)
        {
            rollerLoopBaseVolume = rollerLoopAudioSource.volume;
            rollerLoopBasePitch = rollerLoopAudioSource.pitch;
        }
    }

    private void Start()
    {
        currentSpeedFactor = startRunning ? 1f : 0f;
        SetRunning(startRunning, animateButton: false, playClickSound: false);
    }

    private void Update()
    {
        float targetFactor = isRunning ? 1f : 0f;
        float duration = isRunning ? Mathf.Max(0.05f, spinUpDuration) : Mathf.Max(0.05f, spinDownDuration);
        currentSpeedFactor = Mathf.MoveTowards(currentSpeedFactor, targetFactor, Time.deltaTime / duration);

        if (currentSpeedFactor > 0.001f)
        {
            RotateRollers(Time.deltaTime);
        }

        UpdateRollerLoopAudio();

        if (isRunning && enableAutoSpawn && parcelPrefabs != null && parcelPrefabs.Count > 0 && parcelSpawnPoint != null)
        {
            UpdateSpawner(Time.deltaTime);
        }
    }

    private void FixedUpdate()
    {
        if (currentSpeedFactor > 0.001f)
        {
            UpdateEmergingParcels(Time.fixedDeltaTime);
        }

        // OverlapBox garantisce di rilevare anche i pacchi spawnati già dentro la zona trigger o appena svegliati.
        if (beltTriggerZone != null)
        {
            Transform tz = beltTriggerZone.transform;
            Vector3 worldCenter = tz.TransformPoint(beltTriggerZone.center);
            Vector3 halfExtents = Vector3.Scale(beltTriggerZone.size * 0.5f, new Vector3(
                Mathf.Abs(tz.lossyScale.x),
                Mathf.Abs(tz.lossyScale.y),
                Mathf.Abs(tz.lossyScale.z)
            ));
            int count = Physics.OverlapBoxNonAlloc(worldCenter, halfExtents, beltOverlapBuffer, tz.rotation, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider col = beltOverlapBuffer[i];
                if (col == null) continue;
                Rigidbody rb = col.attachedRigidbody;
                if (rb != null && !rb.isKinematic)
                {
                    bodiesOnBelt.Add(rb);
                }
            }
        }

        if (bodiesOnBelt.Count == 0) return;

        if (currentSpeedFactor > 0.001f)
        {
            MoveBodiesOnBelt(Time.fixedDeltaTime);
        }
        else
        {
            StopBodiesOnBelt(Time.fixedDeltaTime);
        }
    }

    /// <summary>
    /// Accende o spegne il nastro trasportatore, animando il pulsante fisico e aggiornando LED e audio.
    /// </summary>
    public void TogglePower()
    {
        SetRunning(!isRunning, animateButton: true, playClickSound: true);
    }

    /// <summary>
    /// Imposta esplicitamente lo stato acceso/spento del nastro.
    /// </summary>
    public void SetRunning(bool running, bool animateButton = true, bool playClickSound = false)
    {
        isRunning = running;

        if (animateButton && buttonTransform != null && isActiveAndEnabled)
        {
            if (buttonAnimCoroutine != null)
            {
                StopCoroutine(buttonAnimCoroutine);
            }
            buttonAnimCoroutine = StartCoroutine(AnimateButtonPressRoutine());
        }

        if (playClickSound)
        {
            PlayButtonClick();
        }

        UpdateLedVisuals();
        UpdateRollerLoopAudio();

        if (animateButton)
        {
            onButtonPressed?.Invoke();
        }
        onPowerChanged?.Invoke(isRunning);
    }

    /// <summary>
    /// Ripristina la coda del lotto di pacchi per avviare una nuova sessione di smistamento.
    /// </summary>
    public void ResetBatch()
    {
        spawnedParcels.RemoveAll(p => p == null);
        PrepareBatchQueue();
        spawnTimer = 0f;
        batchSpawnNotified = false;
    }

    /// <summary>
    /// Genera immediatamente un pacco casuale dalla lista parcelPrefabs su Parcel_SpawnPoint,
    /// mantenendo il codice fisso già impostato sul prefab.
    /// </summary>
    public ParcelData SpawnRandomParcel()
    {
        GameObject prefab = PickRandomValidPrefab();
        return prefab != null ? SpawnParcelPrefab(prefab) : null;
    }

    /// <summary>
    /// Genera immediatamente un'istanza del prefab pacco specificato su Parcel_SpawnPoint,
    /// preservandone il codice fisso e facendolo uscire da dietro la tendina.
    /// </summary>
    public ParcelData SpawnParcelPrefab(GameObject prefabToSpawn)
    {
        if (prefabToSpawn == null || parcelSpawnPoint == null) return null;

        Quaternion spawnRotation = parcelSpawnPoint.rotation;
        if (randomizeYawOnSpawn)
        {
            float randomYaw = snapYawTo90Degrees ? Random.Range(0, 4) * 90f : Random.Range(0f, 360f);
            spawnRotation = Quaternion.Euler(0f, randomYaw, 0f) * spawnRotation;
        }

        Vector3 beltDir = ComputeBeltForwardDirection();
        Vector3 initialPos = parcelSpawnPoint.position;
        bool useGuidedEmergence = false;
        float releaseProj = Vector3.Dot(parcelSpawnPoint.position, beltDir);

        GameObject instance = Instantiate(prefabToSpawn, initialPos, spawnRotation);
        ParcelData parcel = instance.GetComponent<ParcelData>();
        if (parcel == null)
        {
            parcel = instance.AddComponent<ParcelData>();
        }

        if (emergeFromBehindCurtain && curtainTransform != null)
        {
            Renderer curtainRend = curtainTransform.GetComponent<Renderer>();
            if (curtainRend != null)
            {
                Bounds cb = curtainRend.bounds;
                Vector3 absDir = new Vector3(Mathf.Abs(beltDir.x), 0f, Mathf.Abs(beltDir.z));
                float curtainBackProj = Vector3.Dot(cb.center, beltDir) - Vector3.Dot(cb.extents, absDir);

                float parcelHalfFwd = ComputeParcelForwardHalfExtent(instance, beltDir);
                float startProj = curtainBackProj - curtainSpawnGap - parcelHalfFwd;
                float spawnPointProj = Vector3.Dot(parcelSpawnPoint.position, beltDir);
                initialPos = parcelSpawnPoint.position + beltDir * (startProj - spawnPointProj);
                instance.transform.position = initialPos;
                Physics.SyncTransforms();

                releaseProj = Mathf.Max(spawnPointProj, curtainBackProj + 0.06f + parcelHalfFwd * 0.25f);
                useGuidedEmergence = true;
            }
        }

        spawnedParcels.Add(parcel);

        if (instance.TryGetComponent(out Rigidbody rb))
        {
            if (useGuidedEmergence)
            {
                if (!rb.isKinematic)
                {
                    rb.linearVelocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
                rb.isKinematic = true;
                emergingParcels.Add(new EmergingParcel
                {
                    parcel = parcel,
                    rb = rb,
                    currentPos = initialPos,
                    beltDir = beltDir,
                    releaseProj = releaseProj
                });
            }
            else if (isRunning && !rb.isKinematic)
            {
                // Spinta iniziale sincronizzata coi rulli
                float speed = GetEffectiveBeltSpeed();
                rb.WakeUp();
                rb.linearVelocity = new Vector3(beltDir.x * speed, 0f, beltDir.z * speed);
                bodiesOnBelt.Add(rb);
            }
        }

        onParcelSpawned?.Invoke(parcel);
        return parcel;
    }

    internal void RegisterBeltTriggerEnter(Collider other)
    {
        if (other == null || other.isTrigger) return;
        Rigidbody rb = other.attachedRigidbody;
        if (rb != null && !rb.isKinematic)
        {
            bodiesOnBelt.Add(rb);
        }
    }

    internal void RegisterBeltTriggerExit(Collider other)
    {
        if (other == null) return;
        Rigidbody rb = other.attachedRigidbody;
        if (rb != null)
        {
            bodiesOnBelt.Remove(rb);
        }
    }

    private void OnTriggerEnter(Collider other)
    {
        if (beltTriggerZone != null && beltTriggerZone.gameObject == gameObject)
        {
            RegisterBeltTriggerEnter(other);
        }
    }

    private void OnTriggerExit(Collider other)
    {
        if (beltTriggerZone != null && beltTriggerZone.gameObject == gameObject)
        {
            RegisterBeltTriggerExit(other);
        }
    }

    private void AutoResolveReferences()
    {
        if (buttonTransform == null) buttonTransform = transform.Find("Conveyor_Button");
        if (ledRenderer == null)
        {
            Transform ledTf = transform.Find("Conveyor_LED");
            if (ledTf != null) ledRenderer = ledTf.GetComponent<Renderer>();
        }
        if (rollersContainer == null) rollersContainer = transform.Find("Conveyor_Rollers");
        if (parcelSpawnPoint == null) parcelSpawnPoint = transform.Find("Parcel_SpawnPoint");
        if (parcelEndPoint == null) parcelEndPoint = transform.Find("Parcel_EndPoint");
        if (curtainTransform == null) curtainTransform = transform.Find("Conveyor_Curtain");

        if (beltTriggerZone == null)
        {
            foreach (BoxCollider bc in GetComponentsInChildren<BoxCollider>(true))
            {
                if (bc.isTrigger)
                {
                    beltTriggerZone = bc;
                    break;
                }
            }
        }
    }

    private void CacheRollers()
    {
        if (rollersContainer == null)
        {
            rollers = new Transform[0];
            return;
        }

        int count = rollersContainer.childCount;
        rollers = new Transform[count];
        for (int i = 0; i < count; i++)
        {
            rollers[i] = rollersContainer.GetChild(i);
        }

        // Auto-misura il raggio del primo rullo se non impostato manualmente
        if (rollerRadius <= 0.001f && rollers.Length > 0 && rollers[0] != null)
        {
            Renderer firstRend = rollers[0].GetComponent<Renderer>();
            if (firstRend != null)
            {
                rollerRadius = Mathf.Max(0.005f, firstRend.bounds.size.y * 0.5f);
            }
        }
    }

    private float GetEffectiveBeltSpeed()
    {
        if (syncSpeedWithRollers && rollerRadius > 0.001f)
        {
            return Mathf.Abs(rollerSpeedDegPerSec) * Mathf.Deg2Rad * rollerRadius;
        }
        return Mathf.Max(0f, beltLinearSpeed);
    }

    private void SetupBeltTriggerRelay()
    {
        if (beltTriggerZone == null) return;
        beltTriggerZone.isTrigger = true;

        if (beltTriggerZone.gameObject != gameObject)
        {
            ConveyorBeltTriggerRelay relay = beltTriggerZone.GetComponent<ConveyorBeltTriggerRelay>();
            if (relay == null)
            {
                relay = beltTriggerZone.gameObject.AddComponent<ConveyorBeltTriggerRelay>();
            }
            relay.Bind(this);
        }
    }

    private void InitLedPropertyBlock()
    {
        ledPropBlock = new MaterialPropertyBlock();
        if (ledRenderer != null && ledRenderer.sharedMaterial != null)
        {
            // Abilita la keyword _EMISSION sull'istanza del materiale così _EmissionColor è visibile in URP
            ledRenderer.material.EnableKeyword("_EMISSION");
        }
    }

    private void UpdateLedVisuals()
    {
        if (ledRenderer == null || ledPropBlock == null) return;

        Color baseCol = isRunning ? ledOnColor : ledOffColor;
        Color emissionCol = baseCol * ledEmissionIntensity;

        ledRenderer.GetPropertyBlock(ledPropBlock);
        ledPropBlock.SetColor(BaseColorId, baseCol);
        ledPropBlock.SetColor(LegacyColorId, baseCol);
        ledPropBlock.SetColor(EmissionColorId, emissionCol);
        ledRenderer.SetPropertyBlock(ledPropBlock);
    }

    private void RotateRollers(float deltaTime)
    {
        float sign = invertRollerRotation ? -1f : 1f;
        float angle = sign * rollerSpeedDegPerSec * currentSpeedFactor * deltaTime;
        for (int i = 0; i < rollers.Length; i++)
        {
            if (rollers[i] != null)
            {
                rollers[i].Rotate(Vector3.right, angle, Space.Self);
            }
        }
    }

    private void UpdateEmergingParcels(float fixedDeltaTime)
    {
        if (emergingParcels.Count == 0) return;

        float speed = GetEffectiveBeltSpeed() * currentSpeedFactor;
        for (int i = emergingParcels.Count - 1; i >= 0; i--)
        {
            EmergingParcel ep = emergingParcels[i];
            if (ep.parcel == null || ep.rb == null || !ep.parcel.gameObject.activeInHierarchy)
            {
                emergingParcels.RemoveAt(i);
                continue;
            }

            // Se l'utente afferra o posiziona il pacco mentre sta uscendo, rilascia il controllo guidato
            if (ep.parcel.IsHeld || ep.parcel.IsSnappedToSlot)
            {
                emergingParcels.RemoveAt(i);
                continue;
            }

            ep.currentPos += ep.beltDir * (speed * fixedDeltaTime);
            ep.rb.MovePosition(ep.currentPos);

            float curProj = Vector3.Dot(ep.currentPos, ep.beltDir);
            if (curProj >= ep.releaseProj)
            {
                ep.rb.isKinematic = false;
                ep.rb.WakeUp();
                ep.rb.linearVelocity = new Vector3(ep.beltDir.x * speed, 0f, ep.beltDir.z * speed);
                bodiesOnBelt.Add(ep.rb);
                emergingParcels.RemoveAt(i);
            }
            else
            {
                emergingParcels[i] = ep;
            }
        }
    }

    private void StopBodiesOnBelt(float fixedDeltaTime, bool immediate = false)
    {
        bodyRemovalBuffer.Clear();
        float damp = immediate ? 1f : (1f - Mathf.Exp(-velocitySmoothing * fixedDeltaTime));

        foreach (Rigidbody rb in bodiesOnBelt)
        {
            if (rb == null || !rb.gameObject.activeInHierarchy)
            {
                bodyRemovalBuffer.Add(rb);
                continue;
            }

            if (rb.isKinematic) continue;

            ParcelData parcel = rb.GetComponent<ParcelData>();
            if (parcel != null && (parcel.IsHeld || parcel.IsSnappedToSlot))
            {
                continue;
            }

            Vector3 currentVel = rb.linearVelocity;
            float nextX = Mathf.Lerp(currentVel.x, 0f, damp);
            float nextZ = Mathf.Lerp(currentVel.z, 0f, damp);
            rb.linearVelocity = new Vector3(nextX, currentVel.y, nextZ);
            rb.angularVelocity = Vector3.Lerp(rb.angularVelocity, Vector3.zero, damp);
        }

        for (int i = 0; i < bodyRemovalBuffer.Count; i++)
        {
            bodiesOnBelt.Remove(bodyRemovalBuffer[i]);
        }
    }

    private void MoveBodiesOnBelt(float fixedDeltaTime)
    {
        Vector3 beltDir = ComputeBeltForwardDirection();
        bodyRemovalBuffer.Clear();

        foreach (Rigidbody rb in bodiesOnBelt)
        {
            if (rb == null || !rb.gameObject.activeInHierarchy)
            {
                bodyRemovalBuffer.Add(rb);
                continue;
            }

            if (rb.isKinematic) continue;

            ParcelData parcel = rb.GetComponent<ParcelData>();
            if (parcel != null && (parcel.IsHeld || parcel.IsSnappedToSlot))
            {
                continue;
            }

            float effectiveSpeed = GetEffectiveBeltSpeed() * currentSpeedFactor;
            float targetSpeed = effectiveSpeed;

            if (parcelEndPoint != null)
            {
                // Distanza proiettata lungo la direzione del nastro fino al fine corsa
                Vector3 toEnd = parcelEndPoint.position - rb.worldCenterOfMass;
                float distAlongBelt = Vector3.Dot(toEnd, beltDir);

                if (distAlongBelt <= endStopDistance)
                {
                    targetSpeed = 0f;
                }
                else if (distAlongBelt < endStopSlowdownDistance)
                {
                    float t = Mathf.InverseLerp(endStopDistance, endStopSlowdownDistance, distAlongBelt);
                    targetSpeed = effectiveSpeed * Mathf.SmoothStep(0f, 1f, t);
                }
            }

            if (targetSpeed > 0.001f && rb.IsSleeping())
            {
                rb.WakeUp();
            }

            Vector3 currentVel = rb.linearVelocity;
            // Imposta direttamente la velocità tangenziale dei rulli così l'attrito statico non frena mai il pacco
            rb.linearVelocity = new Vector3(beltDir.x * targetSpeed, currentVel.y, beltDir.z * targetSpeed);
            if (targetSpeed <= 0.001f)
            {
                rb.angularVelocity = Vector3.Lerp(rb.angularVelocity, Vector3.zero, 1f - Mathf.Exp(-velocitySmoothing * fixedDeltaTime));
            }
        }

        for (int i = 0; i < bodyRemovalBuffer.Count; i++)
        {
            bodiesOnBelt.Remove(bodyRemovalBuffer[i]);
        }
    }

    private Vector3 ComputeBeltForwardDirection()
    {
        if (parcelSpawnPoint != null && parcelEndPoint != null)
        {
            Vector3 delta = parcelEndPoint.position - parcelSpawnPoint.position;
            delta.y = 0f;
            if (delta.sqrMagnitude > 0.0001f)
            {
                return delta.normalized;
            }
        }
        Vector3 fallback = transform.forward;
        fallback.y = 0f;
        return fallback.sqrMagnitude > 0.0001f ? fallback.normalized : Vector3.right;
    }

    private GameObject PickRandomValidPrefab()
    {
        if (parcelPrefabs == null || parcelPrefabs.Count == 0) return null;
        List<GameObject> valid = new List<GameObject>(parcelPrefabs.Count);
        for (int i = 0; i < parcelPrefabs.Count; i++)
        {
            if (parcelPrefabs[i] != null) valid.Add(parcelPrefabs[i]);
        }
        return valid.Count > 0 ? valid[Random.Range(0, valid.Count)] : null;
    }

    private static float ComputeParcelForwardHalfExtent(GameObject instance, Vector3 beltDir)
    {
        BoxCollider bc = instance.GetComponentInChildren<BoxCollider>();
        if (bc != null)
        {
            Transform bt = bc.transform;
            Vector3 he = Vector3.Scale(bc.size * 0.5f, bt.lossyScale);
            return Mathf.Abs(Vector3.Dot(bt.right, beltDir)) * Mathf.Abs(he.x)
                 + Mathf.Abs(Vector3.Dot(bt.up, beltDir)) * Mathf.Abs(he.y)
                 + Mathf.Abs(Vector3.Dot(bt.forward, beltDir)) * Mathf.Abs(he.z);
        }

        SphereCollider sc = instance.GetComponentInChildren<SphereCollider>();
        if (sc != null)
        {
            Vector3 ls = sc.transform.lossyScale;
            float maxScale = Mathf.Max(Mathf.Abs(ls.x), Mathf.Max(Mathf.Abs(ls.y), Mathf.Abs(ls.z)));
            return sc.radius * maxScale;
        }

        CapsuleCollider cc = instance.GetComponentInChildren<CapsuleCollider>();
        if (cc != null)
        {
            Transform ct = cc.transform;
            Vector3 ls = ct.lossyScale;
            float halfH = Mathf.Max(cc.radius, cc.height * 0.5f);
            Vector3 he = cc.direction == 0
                ? new Vector3(halfH * Mathf.Abs(ls.x), cc.radius * Mathf.Abs(ls.y), cc.radius * Mathf.Abs(ls.z))
                : cc.direction == 1
                    ? new Vector3(cc.radius * Mathf.Abs(ls.x), halfH * Mathf.Abs(ls.y), cc.radius * Mathf.Abs(ls.z))
                    : new Vector3(cc.radius * Mathf.Abs(ls.x), cc.radius * Mathf.Abs(ls.y), halfH * Mathf.Abs(ls.z));
            return Mathf.Abs(Vector3.Dot(ct.right, beltDir)) * he.x
                 + Mathf.Abs(Vector3.Dot(ct.up, beltDir)) * he.y
                 + Mathf.Abs(Vector3.Dot(ct.forward, beltDir)) * he.z;
        }

        Renderer rend = instance.GetComponentInChildren<Renderer>();
        if (rend != null)
        {
            Bounds b = rend.bounds;
            return Mathf.Abs(beltDir.x) * b.extents.x + Mathf.Abs(beltDir.z) * b.extents.z;
        }

        return 0.18f;
    }

    private void PrepareBatchQueue()
    {
        pendingBatchPrefabs.Clear();

        List<GameObject> validPrefabs = new List<GameObject>();
        if (parcelPrefabs != null)
        {
            for (int i = 0; i < parcelPrefabs.Count; i++)
            {
                if (parcelPrefabs[i] != null) validPrefabs.Add(parcelPrefabs[i]);
            }
        }

        if (validPrefabs.Count == 0)
        {
            totalBatchSize = 0;
            return;
        }

        if (spawnMode == SpawnMode.FiniteBatch)
        {
            int count = batchParcelCount > 0 ? batchParcelCount : validPrefabs.Count;
            List<GameObject> deck = new List<GameObject>(validPrefabs);
            List<GameObject> generated = new List<GameObject>(count);

            while (generated.Count < count)
            {
                // Mescolamento Fisher-Yates del mazzo dei 10 prefab (senza ripetizioni finché il mazzo non finisce)
                for (int i = deck.Count - 1; i > 0; i--)
                {
                    int j = Random.Range(0, i + 1);
                    (deck[i], deck[j]) = (deck[j], deck[i]);
                }

                for (int i = 0; i < deck.Count && generated.Count < count; i++)
                {
                    generated.Add(deck[i]);
                }
            }

            for (int i = 0; i < generated.Count; i++)
            {
                pendingBatchPrefabs.Enqueue(generated[i]);
            }
            totalBatchSize = pendingBatchPrefabs.Count;
        }
        else
        {
            totalBatchSize = 0;
        }
    }

    private void UpdateSpawner(float deltaTime)
    {
        spawnTimer -= deltaTime;
        if (spawnTimer > 0f) return;

        if (maxActiveParcels > 0 && CountActiveUnsnappedParcels() >= maxActiveParcels)
        {
            return;
        }

        if (!IsSpawnPointClear())
        {
            return;
        }

        if (spawnMode == SpawnMode.FiniteBatch)
        {
            if (pendingBatchPrefabs.Count == 0)
            {
                if (!batchSpawnNotified)
                {
                    batchSpawnNotified = true;
                    onBatchSpawnCompleted?.Invoke();
                }
                return;
            }

            GameObject nextPrefab = pendingBatchPrefabs.Dequeue();
            SpawnParcelPrefab(nextPrefab);
            spawnTimer = spawnInterval;

            if (pendingBatchPrefabs.Count == 0 && !batchSpawnNotified)
            {
                batchSpawnNotified = true;
                onBatchSpawnCompleted?.Invoke();
            }
        }
        else
        {
            SpawnRandomParcel();
            spawnTimer = spawnInterval;
        }
    }

    private int CountActiveUnsnappedParcels()
    {
        int active = 0;
        for (int i = spawnedParcels.Count - 1; i >= 0; i--)
        {
            ParcelData p = spawnedParcels[i];
            if (p == null)
            {
                spawnedParcels.RemoveAt(i);
                continue;
            }
            if (!p.IsSnappedToSlot)
            {
                active++;
            }
        }
        return active;
    }

    private bool IsSpawnPointClear()
    {
        if (emergingParcels.Count > 0) return false;

        int hits = Physics.OverlapSphereNonAlloc(
            parcelSpawnPoint.position,
            spawnClearanceRadius,
            spawnOverlapBuffer,
            ~0,
            QueryTriggerInteraction.Ignore
        );

        for (int i = 0; i < hits; i++)
        {
            Collider col = spawnOverlapBuffer[i];
            if (col == null) continue;
            if (col.GetComponentInParent<ParcelData>() != null)
            {
                return false;
            }
        }
        return true;
    }

    private IEnumerator AnimateButtonPressRoutine()
    {
        // Converte la corsa in metri in spostamento locale lungo +X tenendo conto della scala del parent (es. 100x FBX)
        float parentScaleX = buttonTransform.parent != null
            ? Mathf.Max(0.0001f, Mathf.Abs(buttonTransform.parent.lossyScale.x))
            : 1f;
        float localTravel = buttonPressDepthMeters / parentScaleX;
        Vector3 pressedLocalPos = buttonRestLocalPos + Vector3.right * localTravel;

        float elapsed = 0f;
        while (elapsed < buttonPressInDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / Mathf.Max(0.01f, buttonPressInDuration)));
            buttonTransform.localPosition = Vector3.Lerp(buttonRestLocalPos, pressedLocalPos, t);
            yield return null;
        }

        elapsed = 0f;
        while (elapsed < buttonReleaseDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / Mathf.Max(0.01f, buttonReleaseDuration)));
            buttonTransform.localPosition = Vector3.Lerp(pressedLocalPos, buttonRestLocalPos, t);
            yield return null;
        }

        buttonTransform.localPosition = buttonRestLocalPos;
        buttonAnimCoroutine = null;
    }

    private void PlayButtonClick()
    {
        if (buttonAudioSource != null && buttonClickClip != null)
        {
            buttonAudioSource.PlayOneShot(buttonClickClip);
        }
    }

    private void UpdateRollerLoopAudio()
    {
        if (rollerLoopAudioSource == null) return;

        if (currentSpeedFactor > 0.001f)
        {
            if (rollerLoopClip != null && rollerLoopAudioSource.clip != rollerLoopClip)
            {
                rollerLoopAudioSource.clip = rollerLoopClip;
            }
            rollerLoopAudioSource.loop = true;
            if (rollerLoopAudioSource.clip != null && !rollerLoopAudioSource.isPlaying)
            {
                rollerLoopAudioSource.Play();
            }
            rollerLoopAudioSource.volume = rollerLoopBaseVolume * currentSpeedFactor;
            rollerLoopAudioSource.pitch = Mathf.Lerp(rollerLoopMinPitch, rollerLoopBasePitch, currentSpeedFactor);
        }
        else if (rollerLoopAudioSource.isPlaying)
        {
            rollerLoopAudioSource.volume = 0f;
            rollerLoopAudioSource.pitch = rollerLoopBasePitch;
            rollerLoopAudioSource.Stop();
        }
    }
}

/// <summary>
/// Piccolo componente di supporto aggiunto automaticamente al GameObject figlio
/// che ospita il BoxCollider Trigger sopra i rulli, per inoltrare gli eventi al ConveyorController.
/// </summary>
public class ConveyorBeltTriggerRelay : MonoBehaviour
{
    private ConveyorController owner;

    public void Bind(ConveyorController controller)
    {
        owner = controller;
    }

    private void OnTriggerEnter(Collider other)
    {
        owner?.RegisterBeltTriggerEnter(other);
    }

    private void OnTriggerExit(Collider other)
    {
        owner?.RegisterBeltTriggerExit(other);
    }
}
