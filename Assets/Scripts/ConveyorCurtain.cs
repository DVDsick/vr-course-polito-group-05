using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Anima le strisce in PVC di Conveyor_Curtain con una curva inestensibile analitica
/// guidata da molla/smorzatore per singola striscia e taglio esatto sul BoxCollider ruotato (OBB):
/// - Ogni striscia si piega in modo continuo dall'ancoraggio superiore fino alla punta
///   mantenendo sempre lunghezza esatta (zero schiacciamento a fisarmonica, zero sfarfallio).
/// - Calcola l'intersezione esatta della fascia laterale della striscia con il rettangolo
///   ruotato del pacco (OBB, nessun gap artificiale da AABB).
/// - Aderisce a ~4 mm alla faccia frontale e al tetto del pacco, ci scivola sopra e
///   ricade con 1-2 leggere oscillazioni da PVC morbido appena il bordo posteriore supera la tendina.
/// </summary>
[RequireComponent(typeof(MeshFilter))]
[RequireComponent(typeof(MeshRenderer))]
public class ConveyorCurtain : MonoBehaviour
{
    [Header("Struttura Strisce")]
    [Tooltip("Numero di segmenti verticali per ciascuna striscia (curva morbida).")]
    [Range(8, 16)]
    [SerializeField] private int verticalSegments = 12;
    [Tooltip("Margine di superficie (m) tra la plastica e il pacco (~4 mm).")]
    [SerializeField] private float surfaceSkin = 0.004f;

    [Header("Dinamica PVC Morbido")]
    [Tooltip("Rigidità della molla di ritorno in verticale.")]
    [SerializeField] private float springStiffness = 52f;
    [Tooltip("Smorzamento del ritorno (valori ~4.8-5.5 = 1-2 leggere oscillazioni naturali).")]
    [SerializeField] private float springDamping = 5.0f;
    [Tooltip("Velocità di risposta quando la striscia viene spinta dal pacco.")]
    [SerializeField] private float pushFollowRate = 24f;
    [Tooltip("Leggera coda elastica sulla punta quando la striscia oscilla in ritorno.")]
    [SerializeField] private float tipWhipFactor = 0.22f;
    [Tooltip("Leggera propagazione laterale alle strisce adiacenti (0 = nessuna, 0.12 = molto naturale).")]
    [Range(0f, 0.35f)]
    [SerializeField] private float neighborInfluence = 0.10f;
    [Tooltip("Angolo massimo di apertura della striscia (gradi).")]
    [SerializeField] private float maxSwingAngleDeg = 82f;

    [Header("Rilevamento Pacchi")]
    [Tooltip("Profondità della zona di rilevamento attorno alla tendina lungo il nastro (m).")]
    [SerializeField] private float detectionDepth = 0.76f;
    [Tooltip("Layer da controllare per il passaggio dei pacchi.")]
    [SerializeField] private LayerMask parcelLayers = ~0;

    private struct StripState
    {
        public Vector3 anchorWorld;
        public float lateralMin;
        public float lateralMax;
        public float lateralCenter;
        public float halfWidth;
        public float halfThick;
        public float topWorldY;
        public float length;
        public float segLen;
        public float stiffnessMult;
        public float dampingMult;

        // Stato molla principale (angolo in radianti, 0 = verticale, >0 = piegata in avanti)
        public float angleRad;
        public float angleVel;
        // Leggero ritardo elastico della punta in ritorno
        public float tipLagRad;
        public float tipLagVel;

        // Contatto OBB esatto calcolato nel frame corrente (coordinate 2D striscia: u=avanti, v=giù)
        public bool hasContact;
        public float contactUMin;
        public float contactUMax;
        public float contactVTop;
        public float contactVBottom;
        public float rawTargetAngleRad;
        public float targetAngleRad;

        public int[] rowFrontLeft;
        public int[] rowFrontRight;
        public int[] rowBackLeft;
        public int[] rowBackRight;
    }

    private Mesh runtimeMesh;
    private Vector3[] workVertices;
    private StripState[] strips = new StripState[0];

    private Vector3 forwardAxisWorld;
    private Vector3 lateralAxisWorld;
    private Vector3 worldBoundsCenter;
    private Vector3 worldBoundsSize;
    private float hingeFwd;
    private float normalSign = 1f;

    private readonly Collider[] overlapBuffer = new Collider[16];
    private readonly List<Collider> activeParcelColliders = new List<Collider>(16);

    // Buffer temporanei senza allocazioni per il clipping del poligono OBB
    private readonly Vector2[] polyA = new Vector2[8];
    private readonly Vector2[] polyB = new Vector2[8];
    private bool wasActiveLastFrame = true;

    private void Awake()
    {
        MeshFilter mf = GetComponent<MeshFilter>();
        if (mf == null || mf.sharedMesh == null) return;

        Bounds wb = GetComponent<MeshRenderer>().bounds;
        worldBoundsCenter = wb.center;
        worldBoundsSize = wb.size;

        if (wb.size.x < wb.size.z)
        {
            forwardAxisWorld = Vector3.right;
            lateralAxisWorld = Vector3.forward;
        }
        else
        {
            forwardAxisWorld = Vector3.forward;
            lateralAxisWorld = Vector3.right;
        }

        hingeFwd = Vector3.Dot(wb.center, forwardAxisWorld);

        Vector3 testNrm = Vector3.Cross(lateralAxisWorld, Vector3.down);
        normalSign = Vector3.Dot(testNrm, forwardAxisWorld) >= 0f ? 1f : -1f;

        BuildStrips(mf.sharedMesh);
        if (runtimeMesh != null)
        {
            mf.sharedMesh = runtimeMesh;
        }
    }

    private void OnDestroy()
    {
        if (runtimeMesh != null)
        {
            Destroy(runtimeMesh);
        }
    }

    private void BuildStrips(Mesh sourceMesh)
    {
        Vector3[] srcVerts = sourceMesh.vertices;
        int[] srcTris = sourceMesh.triangles;
        if (srcVerts.Length == 0) return;

        // 1. Raggruppa i vertici della mesh FBX in singole strisce tramite Union-Find
        int[] parent = new int[srcVerts.Length];
        for (int i = 0; i < srcVerts.Length; i++) parent[i] = i;

        int Find(int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }
        void Union(int a, int b)
        {
            int ra = Find(a), rb = Find(b);
            if (ra != rb) parent[ra] = rb;
        }

        var posMap = new Dictionary<Vector3Int, int>(srcVerts.Length);
        for (int i = 0; i < srcVerts.Length; i++)
        {
            Vector3 wp = transform.TransformPoint(srcVerts[i]);
            var key = new Vector3Int(
                Mathf.RoundToInt(wp.x * 2000f),
                Mathf.RoundToInt(wp.y * 2000f),
                Mathf.RoundToInt(wp.z * 2000f)
            );
            if (posMap.TryGetValue(key, out int existing)) Union(i, existing);
            else posMap[key] = i;
        }
        for (int i = 0; i < srcTris.Length; i += 3)
        {
            Union(srcTris[i], srcTris[i + 1]);
            Union(srcTris[i + 1], srcTris[i + 2]);
        }

        var groups = new Dictionary<int, List<int>>();
        for (int i = 0; i < srcVerts.Length; i++)
        {
            int r = Find(i);
            if (!groups.TryGetValue(r, out var list))
            {
                list = new List<int>();
                groups[r] = list;
            }
            list.Add(i);
        }

        // 2. Genera la mesh suddivisa verticalmente
        var newVerts = new List<Vector3>();
        var newUVs = new List<Vector2>();
        var newTris = new List<int>();
        var stripList = new List<StripState>();

        int segs = Mathf.Max(8, verticalSegments);
        int nodeCount = segs + 1;
        int stripIdx = 0;

        foreach (var kv in groups)
        {
            List<int> idxs = kv.Value;
            float lMin = float.MaxValue, lMax = float.MinValue;
            float yMin = float.MaxValue, yMax = float.MinValue;
            float fMin = float.MaxValue, fMax = float.MinValue;

            for (int i = 0; i < idxs.Count; i++)
            {
                Vector3 wp = transform.TransformPoint(srcVerts[idxs[i]]);
                float lat = Vector3.Dot(wp, lateralAxisWorld);
                float fwd = Vector3.Dot(wp, forwardAxisWorld);
                if (lat < lMin) lMin = lat;
                if (lat > lMax) lMax = lat;
                if (fwd < fMin) fMin = fwd;
                if (fwd > fMax) fMax = fwd;
                if (wp.y < yMin) yMin = wp.y;
                if (wp.y > yMax) yMax = wp.y;
            }

            float fCenter = (fMin + fMax) * 0.5f;
            float lCenter = (lMin + lMax) * 0.5f;
            float halfWidth = Mathf.Max(0.005f, (lMax - lMin) * 0.5f);
            float halfThick = Mathf.Max(0.0018f, (fMax - fMin) * 0.5f);
            float height = Mathf.Max(0.10f, yMax - yMin);
            float segLen = height / segs;

            Vector3 anchor = forwardAxisWorld * fCenter + lateralAxisWorld * lCenter + Vector3.up * yMax;

            var fl = new int[nodeCount];
            var fr = new int[nodeCount];
            var bl = new int[nodeCount];
            var br = new int[nodeCount];

            for (int side = 0; side < 2; side++)
            {
                float fwdOffset = side == 0 ? halfThick : -halfThick;
                int baseIndex = newVerts.Count;

                for (int r = 0; r < nodeCount; r++)
                {
                    float t = (float)r / segs;
                    Vector3 center = anchor + Vector3.down * (segLen * r) + forwardAxisWorld * fwdOffset;
                    Vector3 wLeft = center - lateralAxisWorld * halfWidth;
                    Vector3 wRight = center + lateralAxisWorld * halfWidth;

                    int leftIdx = newVerts.Count;
                    newVerts.Add(transform.InverseTransformPoint(wLeft));
                    newUVs.Add(new Vector2(0f, 1f - t));

                    int rightIdx = newVerts.Count;
                    newVerts.Add(transform.InverseTransformPoint(wRight));
                    newUVs.Add(new Vector2(1f, 1f - t));

                    if (side == 0) { fl[r] = leftIdx; fr[r] = rightIdx; }
                    else { bl[r] = leftIdx; br[r] = rightIdx; }
                }

                for (int r = 0; r < segs; r++)
                {
                    int i0 = baseIndex + r * 2;
                    int i1 = i0 + 1;
                    int i2 = i0 + 2;
                    int i3 = i0 + 3;

                    if (side == 0)
                    {
                        newTris.Add(i0); newTris.Add(i2); newTris.Add(i1);
                        newTris.Add(i1); newTris.Add(i2); newTris.Add(i3);
                    }
                    else
                    {
                        newTris.Add(i0); newTris.Add(i1); newTris.Add(i2);
                        newTris.Add(i1); newTris.Add(i3); newTris.Add(i2);
                    }
                }
            }

            float seed = ((stripIdx * 37) % 11) / 10f - 0.5f;
            stripList.Add(new StripState
            {
                anchorWorld = anchor,
                lateralMin = lMin,
                lateralMax = lMax,
                lateralCenter = lCenter,
                halfWidth = halfWidth,
                halfThick = halfThick,
                topWorldY = yMax,
                length = height,
                segLen = segLen,
                stiffnessMult = 1f + seed * 0.20f,
                dampingMult = 1f - seed * 0.14f,
                rowFrontLeft = fl,
                rowFrontRight = fr,
                rowBackLeft = bl,
                rowBackRight = br
            });
            stripIdx++;
        }

        stripList.Sort((a, b) => a.lateralCenter.CompareTo(b.lateralCenter));
        strips = stripList.ToArray();

        workVertices = newVerts.ToArray();
        runtimeMesh = new Mesh();
        runtimeMesh.name = sourceMesh.name + "_PVCAnalytic";
        runtimeMesh.vertices = workVertices;
        runtimeMesh.uv = newUVs.ToArray();
        runtimeMesh.triangles = newTris.ToArray();
        runtimeMesh.RecalculateNormals();
        runtimeMesh.RecalculateBounds();
    }

    private void LateUpdate()
    {
        if (strips.Length == 0 || runtimeMesh == null) return;

        float dt = Time.deltaTime;
        if (dt <= 0.00001f) return;
        dt = Mathf.Min(dt, 0.033f);

        CollectNearbyParcelColliders();
        bool hasParcels = activeParcelColliders.Count > 0;

        if (!hasParcels && !wasActiveLastFrame)
        {
            return;
        }

        float maxAngleRad = maxSwingAngleDeg * Mathf.Deg2Rad;

        // 1. Calcola per ogni striscia l'intersezione esatta col BoxCollider ruotato (OBB) dei pacchi
        for (int s = 0; s < strips.Length; s++)
        {
            ref StripState strip = ref strips[s];
            strip.hasContact = false;
            strip.rawTargetAngleRad = 0f;
            strip.contactUMin = float.MaxValue;
            strip.contactUMax = float.MinValue;
            strip.contactVTop = strip.length;
            strip.contactVBottom = strip.length;

            float skin = surfaceSkin + strip.halfThick;

            for (int b = 0; b < activeParcelColliders.Count; b++)
            {
                Collider col = activeParcelColliders[b];
                if (col == null) continue;

                bool hitSlice = col is BoxCollider bc
                    ? TryComputeObbSlice(bc, strip.lateralMin - 0.002f, strip.lateralMax + 0.002f,
                        out float sFwdMin, out float sFwdMax, out float yMin, out float yMax)
                    : TryComputeBoundsSlice(col, strip.lateralMin - 0.002f, strip.lateralMax + 0.002f,
                        out sFwdMin, out sFwdMax, out yMin, out yMax);

                if (!hitSlice)
                {
                    continue;
                }

                float sliceFwdMin = sFwdMin;
                float sliceFwdMax = sFwdMax;
                float pMinY = yMin;
                float pMaxY = yMax;

                float vTop = strip.topWorldY - pMaxY - skin;
                float vBot = strip.topWorldY - pMinY + skin;
                if (vBot <= 0f || vTop >= strip.length) continue;

                float clampedVTop = Mathf.Clamp(vTop, 0.06f, strip.length - 0.01f);
                float maxReach = Mathf.Sqrt(Mathf.Max(0.0001f, strip.length * strip.length - clampedVTop * clampedVTop));

                float uMin = sliceFwdMin - skin;
                float uMax = sliceFwdMax + skin;

                // Il pacco tocca questa striscia finché la faccia frontale ha raggiunto la tendina
                // e la faccia posteriore non ha ancora superato lo sbraccio massimo della striscia
                if (uMax > 0.001f && uMin < maxReach)
                {
                    float effectiveU = Mathf.Min(uMax, maxReach);
                    float desiredRad = Mathf.Clamp(Mathf.Atan2(effectiveU, clampedVTop), 0f, maxAngleRad);

                    if (!strip.hasContact || desiredRad > strip.rawTargetAngleRad)
                    {
                        strip.rawTargetAngleRad = desiredRad;
                    }

                    if (!strip.hasContact)
                    {
                        strip.hasContact = true;
                        strip.contactUMin = uMin;
                        strip.contactUMax = uMax;
                        strip.contactVTop = clampedVTop;
                        strip.contactVBottom = Mathf.Max(clampedVTop + 0.02f, vBot);
                    }
                    else
                    {
                        if (uMin < strip.contactUMin) strip.contactUMin = uMin;
                        if (uMax > strip.contactUMax) strip.contactUMax = uMax;
                        if (clampedVTop < strip.contactVTop) strip.contactVTop = clampedVTop;
                        if (vBot > strip.contactVBottom) strip.contactVBottom = vBot;
                    }
                }
            }
        }

        // 2. Leggera propagazione laterale tra strisce adiacenti (solo estetica, non altera il contatto esatto)
        for (int s = 0; s < strips.Length; s++)
        {
            float t = strips[s].rawTargetAngleRad;
            if (neighborInfluence > 0.001f)
            {
                if (s > 0) t = Mathf.Max(t, strips[s - 1].rawTargetAngleRad * neighborInfluence);
                if (s < strips.Length - 1) t = Mathf.Max(t, strips[s + 1].rawTargetAngleRad * neighborInfluence);
            }
            strips[s].targetAngleRad = t;
        }

        // 3. Aggiorna la molla/smorzatore per striscia e costruisce la curva inestensibile
        Matrix4x4 worldToLocal = transform.worldToLocalMatrix;
        float maxActivity = 0f;
        int segs = Mathf.Max(8, verticalSegments);
        int nodeCount = segs + 1;

        for (int s = 0; s < strips.Length; s++)
        {
            ref StripState strip = ref strips[s];
            bool pushed = strip.hasContact || strip.targetAngleRad > 0.005f;

            if (pushed && strip.targetAngleRad >= strip.angleRad)
            {
                float prev = strip.angleRad;
                strip.angleRad = Mathf.Lerp(strip.angleRad, strip.targetAngleRad, 1f - Mathf.Exp(-pushFollowRate * dt));
                // Se c'è contatto diretto, non scende mai sotto l'angolo esatto del pacco (zero compenetrazione)
                if (strip.hasContact && strip.angleRad < strip.rawTargetAngleRad)
                {
                    strip.angleRad = strip.rawTargetAngleRad;
                }
                strip.angleVel = (strip.angleRad - prev) / dt;
            }
            else
            {
                float k = springStiffness * strip.stiffnessMult;
                float c = springDamping * strip.dampingMult;
                float accel = (strip.targetAngleRad - strip.angleRad) * k - strip.angleVel * c;
                strip.angleVel += accel * dt;
                strip.angleRad += strip.angleVel * dt;

                if (strip.hasContact && strip.angleRad < strip.rawTargetAngleRad)
                {
                    strip.angleRad = strip.rawTargetAngleRad;
                    if (strip.angleVel < 0f) strip.angleVel = 0f;
                }
            }

            strip.angleRad = Mathf.Clamp(strip.angleRad, -maxAngleRad * 0.35f, maxAngleRad);

            // Coda morbida della punta (segue con leggero ritardo elastico durante il ritorno)
            float tipTarget = strip.hasContact ? 0f : Mathf.Clamp(-strip.angleVel * 0.045f * tipWhipFactor, -0.35f, 0.35f);
            float tk = springStiffness * 0.75f * strip.stiffnessMult;
            float tc = springDamping * 0.85f * strip.dampingMult;
            float tAccel = (tipTarget - strip.tipLagRad) * tk - strip.tipLagVel * tc;
            strip.tipLagVel += tAccel * dt;
            strip.tipLagRad = Mathf.Clamp(strip.tipLagRad + strip.tipLagVel * dt, -0.35f, 0.35f);

            if (!pushed &&
                Mathf.Abs(strip.angleRad) < 0.0008f && Mathf.Abs(strip.angleVel) < 0.002f &&
                Mathf.Abs(strip.tipLagRad) < 0.0008f && Mathf.Abs(strip.tipLagVel) < 0.002f)
            {
                strip.angleRad = 0f; strip.angleVel = 0f;
                strip.tipLagRad = 0f; strip.tipLagVel = 0f;
            }

            float act = Mathf.Abs(strip.angleRad) + Mathf.Abs(strip.angleVel) * 0.1f + Mathf.Abs(strip.tipLagRad);
            if (act > maxActivity) maxActivity = act;

            // Costruzione della curva 2D inestensibile (u = avanti, v = giù) passo-passo dall'alto al basso
            Vector3 latVec = lateralAxisWorld * strip.halfWidth;
            float prevU = 0f;
            float prevV = 0f;
            float segLen = strip.segLen;

            // Nodo 0 (ancoraggio superiore fisso)
            WriteRowVertices(ref strip, 0, prevU, prevV, Mathf.Sin(strip.angleRad * 0.85f), Mathf.Cos(strip.angleRad * 0.85f), latVec, worldToLocal);

            for (int r = 1; r < nodeCount; r++)
            {
                float t = (float)r / segs;
                // Curva PVC continua su tutta l'altezza: si piega leggermente già dalla radice e un po' di più verso la punta
                float baseAngle = strip.angleRad * Mathf.Lerp(0.86f, 1.08f, t) + strip.tipLagRad * (t * t);
                baseAngle = Mathf.Clamp(baseAngle, -maxAngleRad * 0.45f, Mathf.PI * 0.49f);

                float dirU = Mathf.Sin(baseAngle);
                float dirV = Mathf.Cos(baseAngle);
                float nextU = prevU + dirU * segLen;
                float nextV = prevV + dirV * segLen;

                // Se il segmento entra nel rettangolo OBB del pacco, lo ruotiamo mantenendo ESATTA la lunghezza segLen:
                // - se arriva dall'alto sul tetto del pacco -> scivola piatto lungo v = contactVTop
                // - se è davanti alla faccia frontale -> scende aderente a u = contactUMax
                if (strip.hasContact &&
                    nextU > strip.contactUMin && nextU < strip.contactUMax &&
                    nextV > strip.contactVTop && nextV < strip.contactVBottom)
                {
                    bool canRideTop = prevV <= strip.contactVTop + 0.002f && (strip.contactVTop - prevV) < segLen;
                    bool canHugFront = prevU <= strip.contactUMax + 0.002f && (strip.contactUMax - prevU) < segLen;

                    float topU = prevU, topV = prevV;
                    float frontU = prevU, frontV = prevV;

                    if (canRideTop)
                    {
                        float dv = Mathf.Max(0f, strip.contactVTop - prevV);
                        float du = Mathf.Sqrt(Mathf.Max(0f, segLen * segLen - dv * dv));
                        topU = prevU + du;
                        topV = prevV + dv;
                    }

                    if (canHugFront)
                    {
                        float du = Mathf.Max(0f, strip.contactUMax - prevU);
                        float dv = Mathf.Sqrt(Mathf.Max(0f, segLen * segLen - du * du));
                        frontU = prevU + du;
                        frontV = prevV + dv;
                    }

                    // Se il bordo frontale è ancora vicino (pacco appena entrato), aderisce alla faccia frontale;
                    // se invece il pacco è sotto alla tendina, scivola sul tetto del pacco.
                    if (canHugFront && (!canRideTop || frontV >= strip.contactVTop && (strip.contactUMax - prevU) < (strip.contactVTop - prevV) * 0.65f))
                    {
                        nextU = frontU;
                        nextV = frontV;
                    }
                    else if (canRideTop)
                    {
                        nextU = topU;
                        nextV = topV;
                    }
                    else
                    {
                        // Fallback geometrico: spinge sul bordo superiore mantenendo la lunghezza esatta
                        float dv = Mathf.Clamp(strip.contactVTop - prevV, -segLen, segLen);
                        float du = Mathf.Sqrt(Mathf.Max(0f, segLen * segLen - dv * dv));
                        nextU = prevU + du;
                        nextV = prevV + dv;
                    }
                }

                float tanU = (nextU - prevU) / segLen;
                float tanV = (nextV - prevV) / segLen;

                WriteRowVertices(ref strip, r, nextU, nextV, tanU, tanV, latVec, worldToLocal);

                prevU = nextU;
                prevV = nextV;
            }
        }

        runtimeMesh.vertices = workVertices;
        runtimeMesh.RecalculateNormals();
        runtimeMesh.RecalculateBounds();

        wasActiveLastFrame = hasParcels || maxActivity > 0.001f;
    }

    private void WriteRowVertices(
        ref StripState strip,
        int r,
        float u,
        float v,
        float tanU,
        float tanV,
        Vector3 latVec,
        Matrix4x4 worldToLocal)
    {
        Vector3 centerWorld = strip.anchorWorld + forwardAxisWorld * u + Vector3.down * v;
        Vector3 tangentWorld = (forwardAxisWorld * tanU + Vector3.down * tanV).normalized;
        Vector3 normalWorld = Vector3.Cross(lateralAxisWorld, tangentWorld).normalized * normalSign;
        if (normalWorld.sqrMagnitude < 0.0001f) normalWorld = forwardAxisWorld;

        Vector3 thickVec = normalWorld * strip.halfThick;
        Vector3 frontCenter = centerWorld + thickVec;
        Vector3 backCenter = centerWorld - thickVec;

        workVertices[strip.rowFrontLeft[r]] = worldToLocal.MultiplyPoint3x4(frontCenter - latVec);
        workVertices[strip.rowFrontRight[r]] = worldToLocal.MultiplyPoint3x4(frontCenter + latVec);
        workVertices[strip.rowBackLeft[r]] = worldToLocal.MultiplyPoint3x4(backCenter - latVec);
        workVertices[strip.rowBackRight[r]] = worldToLocal.MultiplyPoint3x4(backCenter + latVec);
    }

    private void CollectNearbyParcelColliders()
    {
        activeParcelColliders.Clear();

        Vector3 halfExtents = new Vector3(
            forwardAxisWorld.x > 0.5f ? detectionDepth * 0.5f : worldBoundsSize.x * 0.5f + 0.05f,
            worldBoundsSize.y * 0.5f + 0.08f,
            forwardAxisWorld.z > 0.5f ? detectionDepth * 0.5f : worldBoundsSize.z * 0.5f + 0.05f
        );

        int hitCount = Physics.OverlapBoxNonAlloc(
            worldBoundsCenter,
            halfExtents,
            overlapBuffer,
            Quaternion.identity,
            parcelLayers,
            QueryTriggerInteraction.Ignore
        );

        for (int i = 0; i < hitCount; i++)
        {
            Collider col = overlapBuffer[i];
            if (col == null) continue;
            if (col.GetComponentInParent<ParcelData>() == null) continue;

            if (!activeParcelColliders.Contains(col))
            {
                activeParcelColliders.Add(col);
            }
        }
    }

    private bool TryComputeBoundsSlice(
        Collider col,
        float latMin,
        float latMax,
        out float sliceFwdMin,
        out float sliceFwdMax,
        out float yMin,
        out float yMax)
    {
        Bounds pb = col.bounds;
        float pLatMin = Vector3.Dot(pb.min, lateralAxisWorld);
        float pLatMax = Vector3.Dot(pb.max, lateralAxisWorld);
        if (pLatMax < latMin || pLatMin > latMax)
        {
            sliceFwdMin = sliceFwdMax = yMin = yMax = 0f;
            return false;
        }

        sliceFwdMin = Vector3.Dot(pb.min, forwardAxisWorld) - hingeFwd;
        sliceFwdMax = Vector3.Dot(pb.max, forwardAxisWorld) - hingeFwd;
        yMin = pb.min.y;
        yMax = pb.max.y;
        return sliceFwdMax >= sliceFwdMin;
    }

    /// <summary>
    /// Interseca la pianta orizzontale esatta del BoxCollider ruotato (OBB) con la fascia laterale
    /// [latMin, latMax] della singola striscia tramite clipping Sutherland-Hodgman, restituendo
    /// l'estensione esatta lungo forwardAxisWorld rispetto alla cerniera della tendina.
    /// </summary>
    private bool TryComputeObbSlice(
        BoxCollider bc,
        float latMin,
        float latMax,
        out float sliceFwdMin,
        out float sliceFwdMax,
        out float yMin,
        out float yMax)
    {
        sliceFwdMin = float.MaxValue;
        sliceFwdMax = float.MinValue;
        yMin = float.MaxValue;
        yMax = float.MinValue;

        Transform bt = bc.transform;
        Vector3 c = bc.center;
        Vector3 he = bc.size * 0.5f;

        // 4 spigoli della pianta del box (ordine ciclico) e limiti Y sugli 8 vertici
        Vector3 c0 = bt.TransformPoint(c + new Vector3(-he.x, he.y, -he.z));
        Vector3 c1 = bt.TransformPoint(c + new Vector3(he.x, he.y, -he.z));
        Vector3 c2 = bt.TransformPoint(c + new Vector3(he.x, he.y, he.z));
        Vector3 c3 = bt.TransformPoint(c + new Vector3(-he.x, he.y, he.z));

        Vector3 b0 = bt.TransformPoint(c + new Vector3(-he.x, -he.y, -he.z));
        Vector3 b1 = bt.TransformPoint(c + new Vector3(he.x, -he.y, -he.z));
        Vector3 b2 = bt.TransformPoint(c + new Vector3(he.x, -he.y, he.z));
        Vector3 b3 = bt.TransformPoint(c + new Vector3(-he.x, -he.y, he.z));

        yMin = Mathf.Min(Mathf.Min(b0.y, b1.y), Mathf.Min(b2.y, b3.y));
        yMax = Mathf.Max(Mathf.Max(c0.y, c1.y), Mathf.Max(c2.y, c3.y));
        yMin = Mathf.Min(yMin, Mathf.Min(Mathf.Min(c0.y, c1.y), Mathf.Min(c2.y, c3.y)));
        yMax = Mathf.Max(yMax, Mathf.Max(Mathf.Max(b0.y, b1.y), Mathf.Max(b2.y, b3.y)));

        polyA[0] = new Vector2(Vector3.Dot(c0, forwardAxisWorld) - hingeFwd, Vector3.Dot(c0, lateralAxisWorld));
        polyA[1] = new Vector2(Vector3.Dot(c1, forwardAxisWorld) - hingeFwd, Vector3.Dot(c1, lateralAxisWorld));
        polyA[2] = new Vector2(Vector3.Dot(c2, forwardAxisWorld) - hingeFwd, Vector3.Dot(c2, lateralAxisWorld));
        polyA[3] = new Vector2(Vector3.Dot(c3, forwardAxisWorld) - hingeFwd, Vector3.Dot(c3, lateralAxisWorld));

        int count = ClipPolyByLat(polyA, 4, polyB, latMin, keepGreater: true);
        if (count == 0) return false;

        count = ClipPolyByLat(polyB, count, polyA, latMax, keepGreater: false);
        if (count == 0) return false;

        for (int i = 0; i < count; i++)
        {
            float f = polyA[i].x;
            if (f < sliceFwdMin) sliceFwdMin = f;
            if (f > sliceFwdMax) sliceFwdMax = f;
        }
        return sliceFwdMax >= sliceFwdMin;
    }

    private static int ClipPolyByLat(Vector2[] input, int inCount, Vector2[] output, float boundary, bool keepGreater)
    {
        int outCount = 0;
        Vector2 prev = input[inCount - 1];
        bool prevIn = keepGreater ? prev.y >= boundary : prev.y <= boundary;

        for (int i = 0; i < inCount; i++)
        {
            Vector2 cur = input[i];
            bool curIn = keepGreater ? cur.y >= boundary : cur.y <= boundary;

            if (curIn != prevIn)
            {
                float denom = cur.y - prev.y;
                float t = Mathf.Abs(denom) > 0.000001f ? (boundary - prev.y) / denom : 0f;
                if (outCount < output.Length)
                {
                    output[outCount++] = new Vector2(Mathf.Lerp(prev.x, cur.x, t), boundary);
                }
            }

            if (curIn && outCount < output.Length)
            {
                output[outCount++] = cur;
            }

            prev = cur;
            prevIn = curIn;
        }

        return outCount;
    }
}
