using System.Collections.Generic;
using UnityEngine;
using Unity.InferenceEngine;
using Unity.MLAgents.Policies;

/// <summary>
/// Sistema B: trazada generada a partir del entrenamiento de Tanuki.
///
/// La trayectoria NO se calcula con geometria: se obtiene grabando el recorrido real que hace
/// el Tanuki mientras el modelo neuronal conduce el vehiculo en la pista.
///  - El agente ML corre en InferenceOnly con el modelo TanukiBien.onnx y decide direccion, aceleracion y drift.
///  - Este componente solo OBSERVA: muestrea la posicion del vehiculo y las acciones que el modelo
///    acaba de emitir (steer/accel/drift) y construye con ello la cinta 3D de la trazada aprendida.
///  - No modifica ni sobrescribe los controles del vehiculo.
/// Colores (Verde/Amarillo/Rojo) salen directamente de las acciones emitidas por la red.
/// </summary>
public class TrazadaEntrenamientoTanuki : MonoBehaviour
{
    public static TrazadaEntrenamientoTanuki Instance { get; private set; }

    public enum ZonaAccionIA
    {
        Verde_Acelerar = 0,
        Amarillo_Modular = 1,
        Rojo_FrenarODrift = 2
    }

    public struct PuntoTrazadaIA
    {
        public Vector3 posicion;
        public Vector3 normal;
        public Vector3 tangente;
        public Vector3 derecha;
        public float distanciaAcumulada;
        public float steerIA;
        public float accelIA;
        public bool driftIA;
        public float velocidadPredicha;
        public ZonaAccionIA zona;
        public Color colorAccion;
    }

    [Header("Modelo Entrenado")]
    [Tooltip("Modelo ONNX. Si queda vacio se busca TanukiBien en Resources o el modelo del BehaviorParameters.")]
    public ModelAsset modeloOnnx;

    [Header("Registro de la Trayectoria Aprendida")]
    public bool mostrarLinea = true;
    public float pasoRegistroMetros = 1.2f;
    public int maximoPuntos = 4000;
    public float distanciaReinicio = 25.0f;
    public float metrosVisiblesDetras = 60.0f;

    [Header("Geometria de la Cinta")]
    public float anchoLinea = 0.95f;
    public float alturaSobrePista = 0.16f;

    [Header("Colores de Accion Aprendida")]
    public Color colorVerdeIA = new Color(0.05f, 0.96f, 0.28f, 0.94f);
    public Color colorAmarilloIA = new Color(1.00f, 0.88f, 0.05f, 0.96f);
    public Color colorRojoIA = new Color(1.00f, 0.14f, 0.12f, 0.98f);

    [Header("Metricas")]
    public double tiempoInicializacionModeloMs = 0.0;
    public double ultimoTiempoGeneracionMs = 0.0;
    public int inferenciasEjecutadasEnGeneracion = 0;

    [Header("Referencias")]
    public Transform objetivoVisualizacion;
    public LayerMask mascaraPista;

    private Model modeloCargado;
    private Worker workerIA;
    private bool modeloListo = false;

    private readonly List<PuntoTrazadaIA> puntos = new List<PuntoTrazadaIA>(2048);
    private readonly List<Vector3> puntosVisibles = new List<Vector3>(2048);
    private readonly List<Color> coloresVisibles = new List<Color>(2048);

    private GameObject objetoMalla;
    private MeshFilter filtroMalla;
    private MeshRenderer renderMalla;
    private Mesh malla;
    private Material material;

    private readonly List<Vector3> verts = new List<Vector3>(8192);
    private readonly List<Color> cols = new List<Color>(8192);
    private readonly List<Vector2> uvs = new List<Vector2>(8192);
    private readonly List<int> tris = new List<int>(24576);

    private Rigidbody rbObjetivo;
    private LongBoardControls lbcObjetivo;
    private Vector3 ultimaPosicionMuestreada;
    private bool hayUltimaMuestra = false;
    private float distanciaAcumulada;

    public bool TieneTrazadaValida => puntos.Count >= 2;
    public int CantidadTramosGenerados => TieneTrazadaValida ? 1 : 0;
    public int ObtenerTotalPuntosGenerados() => puntos.Count;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }
        Instance = this;

        if (mascaraPista.value == 0)
        {
            int roadLayer = LayerMask.NameToLayer("Road");
            mascaraPista = (1 << 0) | (roadLayer != -1 ? (1 << roadLayer) : (1 << 6));
        }

        InicializarMalla();
        InicializarModelo();
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (workerIA != null) { workerIA.Dispose(); workerIA = null; }
        if (malla != null) Destroy(malla);
        if (material != null) Destroy(material);
    }

    private void InicializarMalla()
    {
        if (objetoMalla != null) return;

        objetoMalla = new GameObject("VisualizadorTrazadaAprendida_Tanuki");
        objetoMalla.transform.SetParent(transform, false);
        objetoMalla.layer = 2;

        filtroMalla = objetoMalla.AddComponent<MeshFilter>();
        renderMalla = objetoMalla.AddComponent<MeshRenderer>();

        malla = new Mesh { name = "MallaTrazadaAprendida" };
        malla.MarkDynamic();
        filtroMalla.sharedMesh = malla;

        Shader sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Unlit/Color");
        material = new Material(sh) { name = "MaterialTrazadaAprendida" };

        renderMalla.sharedMaterial = material;
        renderMalla.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderMalla.receiveShadows = false;
        renderMalla.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        renderMalla.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        renderMalla.enabled = false;
    }

    public void InicializarModelo()
    {
        if (modeloListo && workerIA != null) return;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        AsegurarObjetivo();

        if (modeloOnnx == null) modeloOnnx = Resources.Load<ModelAsset>("TanukiBien");
        if (modeloOnnx == null && objetivoVisualizacion != null)
        {
            BehaviorParameters bp = objetivoVisualizacion.GetComponent<BehaviorParameters>();
            if (bp != null) modeloOnnx = bp.Model;
        }

        if (modeloOnnx == null)
        {
            Debug.LogWarning("[TrazadaEntrenamientoTanuki] No se encontro modelo ONNX (Resources/TanukiBien u otro).");
            sw.Stop();
            tiempoInicializacionModeloMs = sw.Elapsed.TotalMilliseconds;
            return;
        }

        try
        {
            modeloCargado = ModelLoader.Load(modeloOnnx);
            workerIA = new Worker(modeloCargado, BackendType.CPU);

            using var o0 = new Tensor<float>(new TensorShape(1, 245));
            using var o1 = new Tensor<float>(new TensorShape(1, 96));
            using var o2 = new Tensor<float>(new TensorShape(1, 8));
            using var o3 = new Tensor<float>(new TensorShape(1, 8));
            using var mk = new Tensor<float>(new TensorShape(1, 2), new float[] { 1f, 1f });

            workerIA.SetInput("obs_0", o0);
            workerIA.SetInput("obs_1", o1);
            workerIA.SetInput("obs_2", o2);
            workerIA.SetInput("obs_3", o3);
            workerIA.SetInput("action_masks", mk);
            workerIA.Schedule();

            var salida = workerIA.PeekOutput("continuous_actions") as Tensor<float>;
            if (salida != null) salida.CompleteAllPendingOperations();

            inferenciasEjecutadasEnGeneracion = 1;
            modeloListo = true;
            Debug.Log("[TrazadaEntrenamientoTanuki] Modelo cargado: " + modeloOnnx.name);
        }
        catch (System.Exception e)
        {
            Debug.LogError("[TrazadaEntrenamientoTanuki] Error al cargar modelo: " + e.Message);
        }

        sw.Stop();
        tiempoInicializacionModeloMs = sw.Elapsed.TotalMilliseconds;
        ultimoTiempoGeneracionMs = tiempoInicializacionModeloMs;
    }

    private void AsegurarObjetivo()
    {
        if (objetivoVisualizacion != null && objetivoVisualizacion.gameObject.activeInHierarchy)
        {
            if (rbObjetivo == null || rbObjetivo.transform != objetivoVisualizacion)
            {
                rbObjetivo = objetivoVisualizacion.GetComponent<Rigidbody>();
                lbcObjetivo = objetivoVisualizacion.GetComponent<LongBoardControls>();
            }
            return;
        }

        if (TanukiTestRoot.Instance != null && TanukiTestRoot.Instance.longBoardControls != null)
        {
            objetivoVisualizacion = TanukiTestRoot.Instance.longBoardControls.transform;
            rbObjetivo = TanukiTestRoot.Instance.longBoardControls.rb;
            lbcObjetivo = TanukiTestRoot.Instance.longBoardControls;
            return;
        }

        TanukiAgent[] agentes = FindObjectsByType<TanukiAgent>(FindObjectsSortMode.None);
        for (int i = 0; i < agentes.Length; i++)
        {
            if (agentes[i] != null && agentes[i].gameObject.activeInHierarchy)
            {
                objetivoVisualizacion = agentes[i].transform;
                rbObjetivo = agentes[i].GetComponent<Rigidbody>();
                lbcObjetivo = agentes[i].GetComponent<LongBoardControls>();
                return;
            }
        }
    }

    public void ReconstruirTrazadaConModelo()
    {
        InicializarModelo();
        LimpiarRegistro();
    }

    public void LimpiarRegistro()
    {
        puntos.Clear();
        hayUltimaMuestra = false;
        distanciaAcumulada = 0.0f;
        if (renderMalla != null) renderMalla.enabled = false;
    }

    private void FixedUpdate()
    {
        if (!mostrarLinea) return;
        AsegurarObjetivo();
        if (objetivoVisualizacion == null || lbcObjetivo == null || rbObjetivo == null) return;
        if (!lbcObjetivo.TakingInput) return;

        Vector3 pos = objetivoVisualizacion.position;

        if (hayUltimaMuestra && Vector3.Distance(pos, ultimaPosicionMuestreada) > distanciaReinicio)
        {
            LimpiarRegistro();
        }

        float velocidad = rbObjetivo.linearVelocity.magnitude;
        if (velocidad < 0.5f && !hayUltimaMuestra) return;

        if (hayUltimaMuestra)
        {
            float dPlano = Vector3.Distance(new Vector3(pos.x, 0f, pos.z), new Vector3(ultimaPosicionMuestreada.x, 0f, ultimaPosicionMuestreada.z));
            if (dPlano < pasoRegistroMetros) return;
            distanciaAcumulada += Vector3.Distance(ultimaPosicionMuestreada, pos);
        }

        Vector3 normal = Vector3.up;
        Vector3 posPista = pos;
        if (IntentarRaycastPista(pos, out RaycastHit hit))
        {
            normal = hit.normal;
            posPista = hit.point + hit.normal * alturaSobrePista;
        }

        Vector3 tangente = rbObjetivo.linearVelocity.sqrMagnitude > 0.25f
            ? new Vector3(rbObjetivo.linearVelocity.x, 0f, rbObjetivo.linearVelocity.z).normalized
            : new Vector3(objetivoVisualizacion.forward.x, 0f, objetivoVisualizacion.forward.z).normalized;
        if (tangente.sqrMagnitude < 0.001f) tangente = objetivoVisualizacion.forward;

        Vector3 derecha = Vector3.Cross(normal, tangente);
        derecha = derecha.sqrMagnitude > 0.001f ? derecha.normalized : new Vector3(tangente.z, 0f, -tangente.x);

        float steerIA = lbcObjetivo.myHorizontal;
        float accelIA = lbcObjetivo.myVertical;
        bool driftIA = lbcObjetivo.myDrift;

        EvaluarColorDesdeAccionIA(accelIA, driftIA, out ZonaAccionIA zona, out Color color);

        puntos.Add(new PuntoTrazadaIA
        {
            posicion = posPista,
            normal = normal,
            tangente = tangente,
            derecha = derecha,
            distanciaAcumulada = distanciaAcumulada,
            steerIA = steerIA,
            accelIA = accelIA,
            driftIA = driftIA,
            velocidadPredicha = velocidad,
            zona = zona,
            colorAccion = color
        });

        if (puntos.Count > maximoPuntos) puntos.RemoveAt(0);

        ultimaPosicionMuestreada = pos;
        hayUltimaMuestra = true;
    }

    private void EvaluarColorDesdeAccionIA(float accelIA, bool driftIA, out ZonaAccionIA zona, out Color color)
    {
        if (accelIA < -0.05f || driftIA)
        {
            zona = ZonaAccionIA.Rojo_FrenarODrift;
            float t = Mathf.Clamp01(Mathf.Abs(accelIA) + (driftIA ? 0.5f : 0f));
            color = Color.Lerp(colorAmarilloIA, colorRojoIA, 0.35f + 0.65f * t);
        }
        else if (accelIA > 0.15f)
        {
            zona = ZonaAccionIA.Verde_Acelerar;
            color = colorVerdeIA;
        }
        else
        {
            zona = ZonaAccionIA.Amarillo_Modular;
            color = colorAmarilloIA;
        }
    }

    private bool IntentarRaycastPista(Vector3 p, out RaycastHit mejor)
    {
        RaycastHit[] hits = Physics.RaycastAll(p + Vector3.up * 12f, Vector3.down, 28f, mascaraPista, QueryTriggerInteraction.Ignore);
        mejor = default;
        float menor = float.MaxValue;
        bool ok = false;
        for (int i = 0; i < hits.Length; i++)
        {
            Collider c = hits[i].collider;
            if (c == null) continue;
            if (c.CompareTag("Road") || c.gameObject.layer == 6)
            {
                if (hits[i].distance < menor) { menor = hits[i].distance; mejor = hits[i]; ok = true; }
            }
        }
        return ok;
    }

    private void LateUpdate()
    {
        if (!mostrarLinea || !TieneTrazadaValida)
        {
            if (renderMalla != null && renderMalla.enabled) renderMalla.enabled = false;
            return;
        }
        ConstruirMalla();
    }

    private void ConstruirMalla()
    {
        verts.Clear(); cols.Clear(); uvs.Clear(); tris.Clear();
        puntosVisibles.Clear(); coloresVisibles.Clear();

        float mitadExt = Mathf.Max(0.15f, anchoLinea * 0.5f);
        float mitadNuc = mitadExt * 0.65f;

        float sFin = puntos[puntos.Count - 1].distanciaAcumulada;
        float sIni = sFin - Mathf.Max(10f, metrosVisiblesDetras);

        int secciones = 0;
        for (int i = 0; i < puntos.Count; i++)
        {
            PuntoTrazadaIA pt = puntos[i];
            if (pt.distanciaAcumulada < sIni) continue;

            puntosVisibles.Add(pt.posicion);
            coloresVisibles.Add(pt.colorAccion);

            float alpha = 1f;
            float distDesdeIni = pt.distanciaAcumulada - sIni;
            if (distDesdeIni < 6f) alpha = Mathf.SmoothStep(0f, 1f, distDesdeIni / 6f);

            Color cNuc = pt.colorAccion; cNuc.a *= alpha;
            Color cBor = pt.colorAccion; cBor.a *= alpha * 0.25f;

            Vector3 d = pt.derecha;
            verts.Add(pt.posicion - d * mitadExt);
            verts.Add(pt.posicion - d * mitadNuc);
            verts.Add(pt.posicion + d * mitadNuc);
            verts.Add(pt.posicion + d * mitadExt);
            cols.Add(cBor); cols.Add(cNuc); cols.Add(cNuc); cols.Add(cBor);

            float v = pt.distanciaAcumulada * 0.25f;
            uvs.Add(new Vector2(0f, v)); uvs.Add(new Vector2(0.25f, v));
            uvs.Add(new Vector2(0.75f, v)); uvs.Add(new Vector2(1f, v));

            if (secciones > 0)
            {
                int bA = (secciones - 1) * 4, bB = secciones * 4;
                for (int f = 0; f < 3; f++)
                {
                    int i0 = bA + f, i1 = bA + f + 1, i2 = bB + f, i3 = bB + f + 1;
                    tris.Add(i0); tris.Add(i2); tris.Add(i1);
                    tris.Add(i1); tris.Add(i2); tris.Add(i3);
                }
            }
            secciones++;
        }

        if (secciones < 2)
        {
            renderMalla.enabled = false;
            return;
        }

        malla.Clear();
        malla.SetVertices(verts);
        malla.SetColors(cols);
        malla.SetUVs(0, uvs);
        malla.SetTriangles(tris, 0, true);
        malla.RecalculateNormals();
        renderMalla.enabled = true;
    }

    private void OnDrawGizmos()
    {
        if (!mostrarLinea || puntosVisibles.Count < 2) return;
        for (int i = 0; i < puntosVisibles.Count - 1; i++)
        {
            Gizmos.color = i < coloresVisibles.Count ? coloresVisibles[i] : Color.green;
            Gizmos.DrawLine(puntosVisibles[i], puntosVisibles[i + 1]);
        }
    }
}
