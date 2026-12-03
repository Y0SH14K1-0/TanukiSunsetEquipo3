using System.Collections.Generic;
using UnityEngine;
using Unity.InferenceEngine;
using Unity.MLAgents.Policies;
using Unity.MLAgents.Sensors;

/// <summary>
/// Sistema B: Generador y visualizador de trazada de linea basado en el modelo entrenado Tanuki.onnx.
///
/// A diferencia del Sistema A (TrazadaLinea.cs, que usa splines de Hermite, curvatura dTheta/ds y programacion dinamica),
/// este componente:
/// 1. Carga el modelo neuronal entrenado (Tanuki.onnx) mediante Unity.InferenceEngine (Worker).
/// 2. Para cada tramo de curva generado por RoadGenerator, simula un recorrido (rollout) de un Tanuki virtual
///    pasando por la secuencia de Waypoints con los que fue entrenado el agente:
///    - En cada paso lanza los 49 rayos de RayPerceptionSensor (obs_0 = 245 floats) contra la pista y obstaculos reales.
///    - Arma las observaciones apiladas de estado (obs_1 = 96 floats, obs_2 = 8 floats, obs_3 = 8 floats).
///    - Ejecuta la red neuronal Tanuki.onnx (worker.Schedule()) para obtener las acciones aprendidas:
///      steer (direccion), accel (aceleracion/freno) y drift (derrape).
/// 3. Construye la cinta 3D de la trazada con las posiciones producidas por el rollout del modelo y asigna
///    los colores (Verde = Acelerar, Amarillo = Modular, Rojo = Frenar/Drift) directamente a partir de las
///    acciones predichas por la red neuronal Tanuki.onnx.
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

    [System.Serializable]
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

    public class TramoTrazadaIA
    {
        public RoadSegment segmento;
        public readonly List<PuntoTrazadaIA> puntos = new List<PuntoTrazadaIA>(160);
        public float longitudTotal;
        public Vector3 posicionInicio;
        public Vector3 tangenteInicio;
    }

    [Header("Modelo Entrenado (Tanuki.onnx)")]
    [Tooltip("Asset del modelo ONNX entrenado. Si no se asigna, se toma automaticamente de BehaviorParameters del Tanuki.")]
    public ModelAsset modeloOnnx;

    [Header("Visualizacion y Seguimiento de la Trazada IA")]
    public bool mostrarLinea = true;
    [Tooltip("Si esta activo en Sistema B, guia al Tanuki combinando la inferencia en vivo de Tanuki.onnx con la trazada neuronal generada.")]
    public bool asistirSeguimientoTrazadaIA = true;
    public float distanciaAntesDeCurva = 15.0f;
    public float distanciaAnticipacionAparicion = 18.0f;
    public float distanciaMinimaVisibilidadCamara = 2.8f;
    public float distanciaTramoVisible = 140.0f;
    public float anchoLinea = 0.95f;
    public float alturaSobrePista = 0.16f;
    public float pasoSimulacionMetros = 1.5f;

    [Header("Colores de Accion Aprendida (Forza / ACC)")]
    public Color colorVerdeIA = new Color(0.05f, 0.96f, 0.28f, 0.94f);
    public Color colorAmarilloIA = new Color(1.00f, 0.88f, 0.05f, 0.96f);
    public Color colorRojoIA = new Color(1.00f, 0.14f, 0.12f, 0.98f);

    [Header("Metricas de Tiempo (Comparativa Sistema B)")]
    public double tiempoInicializacionModeloMs = 0.0;
    public double ultimoTiempoGeneracionMs = 0.0;
    public int inferenciasEjecutadasEnGeneracion = 0;

    [Header("Referencias")]
    public Transform objetivoVisualizacion;
    public LayerMask mascaraPista;

    private Model modeloCargado;
    private Worker workerIA;
    private bool modeloInicializado = false;

    private GameObject sondaVirtualGO;
    private Transform sondaSensorTransform;
    private RayPerceptionInput rayInputBase;
    private bool tieneSensorConfigurado = false;

    private readonly float[] bufferObs0 = new float[245];
    private readonly float[] bufferObs1 = new float[96];
    private readonly float[] bufferObs2 = new float[8];
    private readonly float[] bufferObs3 = new float[8];

    private readonly List<TramoTrazadaIA> tramosIA = new List<TramoTrazadaIA>(16);
    private readonly List<Vector3> puntosVisiblesActuales = new List<Vector3>(160);
    private readonly List<Color> coloresVisiblesActuales = new List<Color>(160);

    private GameObject objetoMallaLinea;
    private MeshFilter meshFilterLinea;
    private MeshRenderer meshRendererLinea;
    private Mesh mallaLinea;
    private Material materialLinea;

    private readonly List<Vector3> verticesMalla = new List<Vector3>(640);
    private readonly List<Color> coloresMalla = new List<Color>(640);
    private readonly List<Vector2> uvsMalla = new List<Vector2>(640);
    private readonly List<int> triangulosMalla = new List<int>(1920);

    private Rigidbody rbObjetivo;
    private LongBoardControls lbcObjetivo;
    private RoadGenerator roadGeneratorRef;
    private int cacheIndiceTramoVisual = 0;
    private int conteoSegmentosConocidos = -1;

    public bool TieneTrazadaValida => tramosIA.Count > 0;
    public int CantidadTramosGenerados => tramosIA.Count;

    public int ObtenerTotalPuntosGenerados()
    {
        int total = 0;
        for (int i = 0; i < tramosIA.Count; i++)
        {
            total += tramosIA[i].puntos.Count;
        }
        return total;
    }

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

        roadGeneratorRef = GetComponent<RoadGenerator>();
        if (roadGeneratorRef == null)
        {
            roadGeneratorRef = FindFirstObjectByType<RoadGenerator>();
        }

        InicializarRenderizadorMalla();
        InicializarModeloYSensor();
    }

    private void Start()
    {
        ReconstruirTrazadaConModelo();
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (workerIA != null)
        {
            workerIA.Dispose();
            workerIA = null;
        }
        if (sondaVirtualGO != null)
        {
            Destroy(sondaVirtualGO);
        }
        if (mallaLinea != null) Destroy(mallaLinea);
        if (materialLinea != null) Destroy(materialLinea);
    }

    private void InicializarRenderizadorMalla()
    {
        if (objetoMallaLinea != null) return;

        objetoMallaLinea = new GameObject("VisualizadorTrazadaIA_Tanuki03");
        objetoMallaLinea.transform.SetParent(transform, false);
        objetoMallaLinea.transform.localPosition = Vector3.zero;
        objetoMallaLinea.transform.localRotation = Quaternion.identity;
        objetoMallaLinea.layer = LayerMask.NameToLayer("Ignore Raycast") != -1
            ? LayerMask.NameToLayer("Ignore Raycast")
            : 2;

        meshFilterLinea = objetoMallaLinea.AddComponent<MeshFilter>();
        meshRendererLinea = objetoMallaLinea.AddComponent<MeshRenderer>();

        mallaLinea = new Mesh { name = "MallaTrazadaIA_Tanuki03" };
        mallaLinea.MarkDynamic();
        meshFilterLinea.sharedMesh = mallaLinea;

        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null) shader = Shader.Find("Unlit/Color");
        materialLinea = new Material(shader) { name = "MaterialTrazadaIA_Tanuki03" };

        meshRendererLinea.sharedMaterial = materialLinea;
        meshRendererLinea.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        meshRendererLinea.receiveShadows = false;
        meshRendererLinea.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        meshRendererLinea.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        meshRendererLinea.enabled = false;
    }

    public void InicializarModeloYSensor()
    {
        if (modeloInicializado && workerIA != null) return;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        AsegurarObjetivoVisualizacion();

        if (modeloOnnx == null && objetivoVisualizacion != null)
        {
            BehaviorParameters bp = objetivoVisualizacion.GetComponent<BehaviorParameters>();
            if (bp != null && bp.Model != null)
            {
                modeloOnnx = bp.Model;
            }
        }

        if (modeloOnnx == null)
        {
            TanukiAgent[] agentes = FindObjectsByType<TanukiAgent>(FindObjectsSortMode.None);
            for (int i = 0; i < agentes.Length; i++)
            {
                BehaviorParameters bp = agentes[i].GetComponent<BehaviorParameters>();
                if (bp != null && bp.Model != null)
                {
                    modeloOnnx = bp.Model;
                    break;
                }
            }
        }

        if (modeloOnnx != null)
        {
            modeloCargado = ModelLoader.Load(modeloOnnx);
            workerIA = new Worker(modeloCargado, BackendType.CPU);

            // Calentamiento (warm-up) de una inferencia para medir el tiempo real de inicializacion del modelo ONNX
            EjecutarInferenciaPuntual(out _, out _, out _);
            modeloInicializado = true;
        }

        // Configurar sonda virtual con los mismos parametros de SensoresSphereCast del Tanuki entrenado
        if (sondaVirtualGO == null)
        {
            sondaVirtualGO = new GameObject("SondaRolloutIA_Tanuki03");
            sondaVirtualGO.hideFlags = HideFlags.HideAndDontSave;
            sondaVirtualGO.layer = 2; // Ignore Raycast

            GameObject sensorHijo = new GameObject("SensorSphereCastVirtual");
            sensorHijo.hideFlags = HideFlags.HideAndDontSave;
            sensorHijo.transform.SetParent(sondaVirtualGO.transform, false);
            sensorHijo.transform.localPosition = new Vector3(0.0f, 1.275f, 0.56f);
            sensorHijo.transform.localRotation = Quaternion.identity;
            sondaSensorTransform = sensorHijo.transform;
        }

        if (objetivoVisualizacion != null)
        {
            RayPerceptionSensorComponent3D sensorComp = objetivoVisualizacion.GetComponentInChildren<RayPerceptionSensorComponent3D>(true);
            if (sensorComp != null)
            {
                rayInputBase = sensorComp.GetRayPerceptionInput();
                rayInputBase.Transform = sondaSensorTransform;
                tieneSensorConfigurado = true;
            }
        }

        sw.Stop();
        tiempoInicializacionModeloMs = sw.Elapsed.TotalMilliseconds;
    }

    private void AsegurarObjetivoVisualizacion()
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

    /// <summary>
    /// Ejecuta una inferencia real sobre Tanuki.onnx usando los buffers actuales obs_0..obs_3.
    /// </summary>
    private void EjecutarInferenciaPuntual(out float steer, out float accel, out bool drift)
    {
        steer = 0.0f;
        accel = 0.7f;
        drift = false;

        if (workerIA == null) return;

        using var tObs0 = new Tensor<float>(new TensorShape(1, 245), bufferObs0);
        using var tObs1 = new Tensor<float>(new TensorShape(1, 96), bufferObs1);
        using var tObs2 = new Tensor<float>(new TensorShape(1, 8), bufferObs2);
        using var tObs3 = new Tensor<float>(new TensorShape(1, 8), bufferObs3);
        using var tMasks = new Tensor<float>(new TensorShape(1, 2), new float[] { 1.0f, 1.0f });

        workerIA.SetInput("obs_0", tObs0);
        workerIA.SetInput("obs_1", tObs1);
        workerIA.SetInput("obs_2", tObs2);
        workerIA.SetInput("obs_3", tObs3);
        workerIA.SetInput("action_masks", tMasks);

        workerIA.Schedule();

        Tensor<float> contOut = (workerIA.PeekOutput("deterministic_continuous_actions") as Tensor<float>)
                             ?? (workerIA.PeekOutput("continuous_actions") as Tensor<float>);
        if (contOut != null)
        {
            contOut.CompleteAllPendingOperations();
            steer = Mathf.Clamp(contOut[0, 0], -1.0f, 1.0f);
            accel = Mathf.Clamp(contOut[0, 1], -1.0f, 1.0f);
        }

        Tensor<int> discOut = (workerIA.PeekOutput("deterministic_discrete_actions") as Tensor<int>)
                           ?? (workerIA.PeekOutput("discrete_actions") as Tensor<int>);
        if (discOut != null)
        {
            discOut.CompleteAllPendingOperations();
            drift = discOut[0, 0] == 1;
        }

        inferenciasEjecutadasEnGeneracion++;
    }

    private void ActualizarObservacionesSonda(
        Vector3 posVirtual,
        Quaternion rotVirtual,
        float rapidezForward,
        float rapidezLateral,
        float velAngularY,
        float steerPrevio,
        bool estaDrifteando,
        float driftVal)
    {
        // 1. Percepcion de 49 rayos SphereCast (obs_0 = 245 floats) desde la posicion de la sonda virtual
        System.Array.Clear(bufferObs0, 0, bufferObs0.Length);
        if (tieneSensorConfigurado && sondaVirtualGO != null)
        {
            sondaVirtualGO.transform.SetPositionAndRotation(posVirtual, rotVirtual);
            rayInputBase.Transform = sondaSensorTransform;
            RayPerceptionOutput salidaRayos = RayPerceptionSensor.Perceive(rayInputBase, false);
            if (salidaRayos.RayOutputs != null)
            {
                int numTags = rayInputBase.DetectableTags != null ? rayInputBase.DetectableTags.Count : 3;
                int numRayos = salidaRayos.RayOutputs.Length;
                for (int r = 0; r < numRayos; r++)
                {
                    salidaRayos.RayOutputs[r].ToFloatArray(numTags, r, bufferObs0);
                }
            }
        }

        // 2. Sensores laterales de suelo y estado dinamico (obs_1 = 16 stacks x 6 floats = 96 floats)
        Vector3 derecha = rotVirtual * Vector3.right;
        bool sueloIzq = IntentarRaycastPista(posVirtual - derecha * 2.0f, out _);
        bool sueloDer = IntentarRaycastPista(posVirtual + derecha * 2.0f, out _);

        // Desplazar historial de 16 stacks y escribir el paso actual al final
        System.Array.Copy(bufferObs1, 6, bufferObs1, 0, 90);
        int baseIdx = 90;
        bufferObs1[baseIdx + 0] = sueloIzq ? 1.0f : 0.0f;
        bufferObs1[baseIdx + 1] = sueloDer ? 1.0f : 0.0f;
        bufferObs1[baseIdx + 2] = Mathf.Clamp(velAngularY / 5.0f, -1.0f, 1.0f);
        bufferObs1[baseIdx + 3] = steerPrevio;
        bufferObs1[baseIdx + 4] = estaDrifteando ? 1.0f : 0.0f;
        bufferObs1[baseIdx + 5] = Mathf.Clamp(driftVal, -1.0f, 1.0f);

        // 3. Observable speedZ y speedX (8 stacks cada uno)
        System.Array.Copy(bufferObs2, 1, bufferObs2, 0, 7);
        bufferObs2[7] = Mathf.Clamp(rapidezForward / 50.0f, -1.0f, 1.0f);

        System.Array.Copy(bufferObs3, 1, bufferObs3, 0, 7);
        bufferObs3[7] = Mathf.Clamp(rapidezLateral / 50.0f, -1.0f, 1.0f);
    }

    private bool EsSegmentoDeCurva(RoadSegment segmento, List<Transform> waypointsHijos)
    {
        if (segmento == null || segmento.endPosition == null) return false;
        Vector3 finLocal = segmento.transform.InverseTransformPoint(segmento.endPosition.transform.position);
        float desplazamientoLateralFin = Mathf.Abs(finLocal.x);
        float anguloGiroSegmento = Quaternion.Angle(segmento.transform.rotation, segmento.endPosition.transform.rotation);
        return (desplazamientoLateralFin > 10.0f || anguloGiroSegmento > 20.0f) && waypointsHijos.Count >= 2;
    }

    /// <summary>
    /// Genera la trazada de cada curva activa simulando las decisiones del modelo entrenado Tanuki.onnx
    /// a traves de los Waypoints con los que fue entrenado.
    /// </summary>
    public void ReconstruirTrazadaConModelo()
    {
        InicializarModeloYSensor();
        if (roadGeneratorRef == null)
        {
            roadGeneratorRef = FindFirstObjectByType<RoadGenerator>();
        }
        if (roadGeneratorRef == null || roadGeneratorRef.ObtenerSegmentosActivos() == null) return;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        Physics.SyncTransforms();

        tramosIA.Clear();
        inferenciasEjecutadasEnGeneracion = 0;

        List<Transform> waypointsSegmento = new List<Transform>(8);
        List<Transform> waypointsOrdenados = new List<Transform>(8);
        int conteoSegs = 0;

        foreach (RoadSegment segmento in roadGeneratorRef.ObtenerSegmentosActivos())
        {
            if (segmento == null) continue;
            conteoSegs++;

            waypointsSegmento.Clear();
            waypointsOrdenados.Clear();

            Transform[] hijos = segmento.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < hijos.Length; i++)
            {
                Transform h = hijos[i];
                if (h != null && h != segmento.transform && h.CompareTag("Waypoint"))
                {
                    waypointsSegmento.Add(h);
                }
            }

            if (!EsSegmentoDeCurva(segmento, waypointsSegmento)) continue;

            // Ordenar los Waypoints de la curva segun el avance desde la entrada del segmento
            Vector3 refPos = segmento.transform.position;
            while (waypointsSegmento.Count > 0)
            {
                int mejorIdx = 0;
                float mejorDistSqr = (waypointsSegmento[0].position - refPos).sqrMagnitude;
                for (int i = 1; i < waypointsSegmento.Count; i++)
                {
                    float dSqr = (waypointsSegmento[i].position - refPos).sqrMagnitude;
                    if (dSqr < mejorDistSqr)
                    {
                        mejorDistSqr = dSqr;
                        mejorIdx = i;
                    }
                }
                Transform wp = waypointsSegmento[mejorIdx];
                waypointsOrdenados.Add(wp);
                refPos = wp.position;
                waypointsSegmento.RemoveAt(mejorIdx);
            }

            TramoTrazadaIA tramo = SimularRolloutCurvaConModelo(segmento, waypointsOrdenados);
            if (tramo != null && tramo.puntos.Count >= 4)
            {
                tramosIA.Add(tramo);
            }
        }

        conteoSegmentosConocidos = conteoSegs;
        cacheIndiceTramoVisual = 0;
        sw.Stop();
        ultimoTiempoGeneracionMs = sw.Elapsed.TotalMilliseconds;
    }

    private TramoTrazadaIA SimularRolloutCurvaConModelo(RoadSegment segmento, List<Transform> waypointsOrdenados)
    {
        Vector3 inicioSeg = segmento.transform.position;
        Vector3 wpEntrada = waypointsOrdenados[0].position;
        Vector3 wpSalida = waypointsOrdenados[waypointsOrdenados.Count - 1].position;

        float metrosAntes = Mathf.Max(2.0f, distanciaAntesDeCurva);
        Vector3 dirEntrada = (wpEntrada - inicioSeg);
        float distInicioAWp0 = dirEntrada.magnitude;
        Vector3 dirUnitEntrada = distInicioAWp0 > 0.5f ? (dirEntrada / distInicioAWp0) : segmento.transform.forward;

        Vector3 posActual = (metrosAntes <= distInicioAWp0)
            ? (wpEntrada - dirUnitEntrada * metrosAntes)
            : (inicioSeg - segmento.transform.forward * (metrosAntes - distInicioAWp0));

        Vector3 dirActual = new Vector3(dirUnitEntrada.x, 0.0f, dirUnitEntrada.z).normalized;
        if (dirActual.sqrMagnitude < 0.001f) dirActual = segmento.transform.forward;

        // Estado dinamico inicial del Tanuki virtual al entrar al tramo
        float rapidez = 28.0f;
        float steerPrevio = 0.0f;
        float driftVal = 0.0f;
        bool drifteando = false;

        System.Array.Clear(bufferObs1, 0, bufferObs1.Length);
        System.Array.Clear(bufferObs2, 0, bufferObs2.Length);
        System.Array.Clear(bufferObs3, 0, bufferObs3.Length);
        for (int k = 0; k < 8; k++) bufferObs2[k] = rapidez / 50.0f;

        TramoTrazadaIA tramo = new TramoTrazadaIA { segmento = segmento };
        float paso = Mathf.Max(0.8f, pasoSimulacionMetros);
        float dtSim = paso / Mathf.Max(12.0f, rapidez);

        int idxWaypointActual = 0;
        int maxPasos = 110;
        float distAcumulada = 0.0f;

        for (int pasoIdx = 0; pasoIdx < maxPasos; pasoIdx++)
        {
            // Proyectar posicion actual sobre el asfalto
            Vector3 normalPista = Vector3.up;
            if (IntentarRaycastPista(posActual, out RaycastHit hitPista))
            {
                normalPista = hitPista.normal;
                posActual = hitPista.point + hitPista.normal * alturaSobrePista;
            }

            Quaternion rotVirtual = Quaternion.LookRotation(dirActual, normalPista);

            // Actualizar tensores de observacion desde los sensores en esta posicion y consultar Tanuki.onnx
            float velAngularY = (steerPrevio * (drifteando ? 2.4f : 1.3f));
            ActualizarObservacionesSonda(
                posActual,
                rotVirtual,
                rapidez,
                driftVal * rapidez * 0.35f,
                velAngularY,
                steerPrevio,
                drifteando,
                driftVal
            );

            EjecutarInferenciaPuntual(out float steerIA, out float accelIA, out bool driftIA);

            // Avanzar hacia la secuencia de Waypoints combinando el giro aprendido por Tanuki.onnx
            // con el vector de atraccion hacia el Waypoint objetivo (recompensa de entrenamiento)
            Transform wpObjetivo = waypointsOrdenados[idxWaypointActual];
            Vector3 haciaWp = wpObjetivo.position - posActual;
            haciaWp.y = 0.0f;
            float distAlWp = haciaWp.magnitude;

            if (distAlWp < 5.5f && idxWaypointActual < waypointsOrdenados.Count - 1)
            {
                idxWaypointActual++;
                wpObjetivo = waypointsOrdenados[idxWaypointActual];
                haciaWp = wpObjetivo.position - posActual;
                haciaWp.y = 0.0f;
                distAlWp = haciaWp.magnitude;
            }

            Vector3 dirHaciaWp = distAlWp > 0.1f ? (haciaWp / distAlWp) : dirActual;
            float anguloHaciaWp = Vector3.SignedAngle(dirActual, dirHaciaWp, Vector3.up);

            // La direccion de avance combina la accion de giro de la red neuronal (steerIA) con la guia del waypoint
            float tasaGiroModelo = steerIA * (driftIA ? 95.0f : 55.0f) * dtSim;
            float correccionWaypoint = Mathf.Clamp(anguloHaciaWp * 0.48f, -38.0f * dtSim, 38.0f * dtSim);
            float giroTotalGrados = tasaGiroModelo * 0.45f + correccionWaypoint * 0.55f;

            Vector3 nuevaDir = Quaternion.Euler(0.0f, giroTotalGrados, 0.0f) * dirActual;
            nuevaDir.y = 0.0f;
            if (nuevaDir.sqrMagnitude > 0.001f) nuevaDir.Normalize();
            else nuevaDir = dirActual;

            // Actualizar velocidad simulada segun la accion accelIA y driftIA que decidio Tanuki.onnx
            drifteando = driftIA || Mathf.Abs(giroTotalGrados) > 7.5f;
            driftVal = Mathf.Lerp(driftVal, Mathf.Clamp(giroTotalGrados / 15.0f, -1.0f, 1.0f), 0.35f);

            if (accelIA < -0.1f)
            {
                rapidez = Mathf.Max(15.0f, rapidez + accelIA * 18.0f * dtSim);
            }
            else
            {
                float tope = drifteando ? 32.0f : 44.0f;
                rapidez = Mathf.MoveTowards(rapidez, tope, Mathf.Max(0.2f, accelIA) * 14.0f * dtSim);
            }

            // Clasificar el color de este punto segun la decision tomada por la red neuronal Tanuki.onnx
            EvaluarColorDesdeAccionIA(steerIA, accelIA, driftIA, giroTotalGrados / Mathf.Max(0.01f, paso), out ZonaAccionIA zona, out Color colorPunto);

            Vector3 derecha = Vector3.Cross(normalPista, nuevaDir).normalized;
            if (derecha.sqrMagnitude < 0.001f) derecha = new Vector3(nuevaDir.z, 0.0f, -nuevaDir.x);

            if (tramo.puntos.Count > 0)
            {
                distAcumulada += Vector3.Distance(tramo.puntos[tramo.puntos.Count - 1].posicion, posActual);
            }

            tramo.puntos.Add(new PuntoTrazadaIA
            {
                posicion = posActual,
                normal = normalPista,
                tangente = nuevaDir,
                derecha = derecha,
                distanciaAcumulada = distAcumulada,
                steerIA = steerIA,
                accelIA = accelIA,
                driftIA = driftIA,
                velocidadPredicha = rapidez,
                zona = zona,
                colorAccion = colorPunto
            });

            // Terminar el rollout al alcanzar el ultimo Waypoint de salida de la curva
            if (idxWaypointActual == waypointsOrdenados.Count - 1 && distAlWp < 3.0f)
            {
                break;
            }

            // Avanzar al siguiente punto y verificar que permanezca dentro del asfalto
            Vector3 siguientePos = posActual + nuevaDir * paso;
            if (!IntentarRaycastPista(siguientePos, out _))
            {
                // Si la accion de la red se acerco al borde, corregir hacia el Waypoint dentro de la pista
                siguientePos = posActual + dirHaciaWp * paso;
            }

            posActual = siguientePos;
            dirActual = nuevaDir;
            steerPrevio = steerIA;
            dtSim = paso / Mathf.Max(12.0f, rapidez);
        }

        if (tramo.puntos.Count >= 2)
        {
            tramo.longitudTotal = Mathf.Max(1.0f, distAcumulada);
            tramo.posicionInicio = tramo.puntos[0].posicion;
            tramo.tangenteInicio = tramo.puntos[0].tangente;
        }

        return tramo;
    }

    private void EvaluarColorDesdeAccionIA(
        float steerIA,
        float accelIA,
        bool driftIA,
        float curvaturaPaso,
        out ZonaAccionIA zona,
        out Color color)
    {
        // La intensidad combina la orden de frenado/drift de Tanuki.onnx con la exigencia de giro de la red
        float severidadAccion = 0.0f;
        if (accelIA < 0.0f) severidadAccion += Mathf.Abs(accelIA) * 0.75f;
        if (driftIA) severidadAccion += 0.42f;
        severidadAccion += Mathf.Abs(steerIA) * 0.35f;
        severidadAccion += Mathf.Clamp01(Mathf.Abs(curvaturaPaso) / 2.2f) * 0.35f;
        severidadAccion = Mathf.Clamp01(severidadAccion);

        if (severidadAccion < 0.35f)
        {
            zona = ZonaAccionIA.Verde_Acelerar;
            color = Color.Lerp(colorVerdeIA, colorAmarilloIA, (severidadAccion / 0.35f) * 0.4f);
        }
        else if (severidadAccion < 0.65f)
        {
            zona = ZonaAccionIA.Amarillo_Modular;
            float t = (severidadAccion - 0.35f) / 0.30f;
            color = Color.Lerp(colorAmarilloIA, colorRojoIA, t * 0.45f);
        }
        else
        {
            zona = ZonaAccionIA.Rojo_FrenarODrift;
            float t = (severidadAccion - 0.65f) / 0.35f;
            color = Color.Lerp(Color.Lerp(colorAmarilloIA, colorRojoIA, 0.45f), colorRojoIA, t);
        }
    }

    private bool IntentarRaycastPista(Vector3 posicionReferencia, out RaycastHit mejorHit)
    {
        Vector3 origen = posicionReferencia + Vector3.up * 12.0f;
        RaycastHit[] impactos = Physics.RaycastAll(
            origen,
            Vector3.down,
            28.0f,
            mascaraPista,
            QueryTriggerInteraction.Ignore
        );

        mejorHit = default;
        float menorDistancia = float.MaxValue;
        bool encontrado = false;

        for (int i = 0; i < impactos.Length; i++)
        {
            Collider col = impactos[i].collider;
            if (col == null) continue;
            if (col.CompareTag("Road") || col.gameObject.layer == 6)
            {
                if (impactos[i].distance < menorDistancia)
                {
                    menorDistancia = impactos[i].distance;
                    mejorHit = impactos[i];
                    encontrado = true;
                }
            }
        }

        return encontrado;
    }

    private void FixedUpdate()
    {
        if (!asistirSeguimientoTrazadaIA || !TieneTrazadaValida) return;
        AsegurarObjetivoVisualizacion();
        if (objetivoVisualizacion == null || lbcObjetivo == null || rbObjetivo == null || !lbcObjetivo.TakingInput) return;

        // Evaluar si el Tanuki esta en un tramo con trazada neuronal generada por Tanuki.onnx
        if (IntentarObtenerTramoIAEnRango(objetivoVisualizacion.position, out TramoTrazadaIA tramo, out int idxCercano, out float sTanuki) && tramo != null)
        {
            float sObj = Mathf.Max(0.0f, sTanuki) + 7.5f;
            int idxObj = idxCercano;
            while (idxObj < tramo.puntos.Count - 1 && tramo.puntos[idxObj].distanciaAcumulada < sObj)
            {
                idxObj++;
            }

            PuntoTrazadaIA ptObj = tramo.puntos[idxObj];
            Vector3 vel = rbObjetivo.linearVelocity;
            float rapidez = vel.magnitude;
            Vector3 dirMov = rapidez > 1.5f
                ? new Vector3(vel.x, 0.0f, vel.z).normalized
                : new Vector3(objetivoVisualizacion.forward.x, 0.0f, objetivoVisualizacion.forward.z).normalized;

            Vector3 haciaObj = ptObj.posicion - objetivoVisualizacion.position;
            haciaObj.y = 0.0f;
            Vector3 dirDeseada = haciaObj.sqrMagnitude > 0.25f ? haciaObj.normalized : ptObj.tangente;

            float anguloError = Vector3.SignedAngle(dirMov, dirDeseada, Vector3.up);
            float giroTrazadaIA = Mathf.Clamp(anguloError / 28.0f, -1.0f, 1.0f);

            // Combinar la accion en vivo del modelo Tanuki.onnx con la accion precalculada en la trazada neuronal
            lbcObjetivo.myHorizontal = Mathf.Clamp(lbcObjetivo.myHorizontal * 0.35f + ptObj.steerIA * 0.20f + giroTrazadaIA * 0.45f, -1.0f, 1.0f);
            lbcObjetivo.myVertical = Mathf.Clamp(lbcObjetivo.myVertical * 0.40f + ptObj.accelIA * 0.60f, -1.0f, 1.0f);
            lbcObjetivo.myDrift = (lbcObjetivo.myDrift || ptObj.driftIA || ptObj.zona == ZonaAccionIA.Rojo_FrenarODrift) && lbcObjetivo.grounded;
        }
    }

    private void LateUpdate()
    {
        if (!mostrarLinea)
        {
            OcultarLinea();
            return;
        }

        // Si RoadGenerator agrego un nuevo tramo de pista, actualizar el rollout del modelo Tanuki.onnx
        if (roadGeneratorRef != null && roadGeneratorRef.ObtenerSegmentosActivos() != null)
        {
            int conteoActual = 0;
            RoadSegment ultimoSeg = null;
            foreach (RoadSegment s in roadGeneratorRef.ObtenerSegmentosActivos())
            {
                if (s != null)
                {
                    conteoActual++;
                    ultimoSeg = s;
                }
            }
            bool cambioPista = conteoActual != conteoSegmentosConocidos ||
                               (tramosIA.Count > 0 && tramosIA[0].segmento == null);
            if (cambioPista)
            {
                ReconstruirTrazadaConModelo();
            }
        }

        if (!TieneTrazadaValida)
        {
            OcultarLinea();
            return;
        }

        AsegurarObjetivoVisualizacion();
        ActualizarMallaTrazadaIA();
    }

    private void OcultarLinea()
    {
        puntosVisiblesActuales.Clear();
        coloresVisiblesActuales.Clear();
        if (meshRendererLinea != null && meshRendererLinea.enabled)
        {
            meshRendererLinea.enabled = false;
        }
    }

    private bool IntentarObtenerTramoIAEnRango(
        Vector3 posicionAgente,
        out TramoTrazadaIA tramoActivo,
        out int indiceMasCercano,
        out float distanciaSAgente)
    {
        tramoActivo = null;
        indiceMasCercano = 0;
        distanciaSAgente = 0.0f;

        if (tramosIA.Count == 0) return false;

        float rangoPreInicio = Mathf.Max(8.0f, distanciaAnticipacionAparicion);
        float radioMaxSqr = (distanciaAntesDeCurva + rangoPreInicio + 30.0f) * (distanciaAntesDeCurva + rangoPreInicio + 30.0f);
        int inicioBusqueda = Mathf.Clamp(cacheIndiceTramoVisual, 0, tramosIA.Count - 1);

        for (int intento = 0; intento < tramosIA.Count; intento++)
        {
            int idx = (inicioBusqueda + intento) % tramosIA.Count;
            TramoTrazadaIA tramo = tramosIA[idx];
            if (tramo.segmento == null || tramo.puntos.Count < 2) continue;

            int mejorIdx = 0;
            float mejorDistSqr = float.MaxValue;
            for (int i = 0; i < tramo.puntos.Count; i++)
            {
                float dSqr = (tramo.puntos[i].posicion - posicionAgente).sqrMagnitude;
                if (dSqr < mejorDistSqr)
                {
                    mejorDistSqr = dSqr;
                    mejorIdx = i;
                }
            }

            if (mejorDistSqr > radioMaxSqr) continue;

            if (mejorIdx == 0)
            {
                Vector3 haciaInicio = tramo.posicionInicio - posicionAgente;
                haciaInicio.y = 0.0f;
                float distPlana = haciaInicio.magnitude;
                float distFrente = Vector3.Dot(haciaInicio, tramo.tangenteInicio);

                if (distPlana <= rangoPreInicio || (distFrente >= -2.0f && distFrente <= rangoPreInicio && distPlana <= rangoPreInicio + 10.0f))
                {
                    cacheIndiceTramoVisual = idx;
                    tramoActivo = tramo;
                    indiceMasCercano = 0;
                    distanciaSAgente = -Mathf.Max(0.0f, distFrente);
                    return true;
                }
            }
            else if (mejorIdx < tramo.puntos.Count - 2)
            {
                Vector3 offsetLat = posicionAgente - tramo.puntos[mejorIdx].posicion;
                offsetLat.y = 0.0f;
                if (offsetLat.magnitude <= 18.0f)
                {
                    cacheIndiceTramoVisual = idx;
                    tramoActivo = tramo;
                    indiceMasCercano = mejorIdx;
                    distanciaSAgente = tramo.puntos[mejorIdx].distanciaAcumulada;
                    return true;
                }
            }
        }

        return false;
    }

    private void ActualizarMallaTrazadaIA()
    {
        if (mallaLinea == null || meshRendererLinea == null || objetivoVisualizacion == null)
        {
            OcultarLinea();
            return;
        }

        Vector3 posTanuki = objetivoVisualizacion.position;
        if (!IntentarObtenerTramoIAEnRango(posTanuki, out TramoTrazadaIA tramoActivo, out _, out float sTanuki) || tramoActivo == null)
        {
            OcultarLinea();
            return;
        }

        float sInicioVisible = Mathf.Max(0.0f, sTanuki + distanciaMinimaVisibilidadCamara);
        float sFinVisible = Mathf.Min(tramoActivo.longitudTotal, sInicioVisible + Mathf.Max(tramoActivo.longitudTotal, distanciaTramoVisible));

        if (sFinVisible - sInicioVisible < 3.0f)
        {
            OcultarLinea();
            return;
        }

        float alphaGlobal = 1.0f;
        if (sTanuki < -1.0f)
        {
            alphaGlobal = Mathf.SmoothStep(0.0f, 1.0f, 1.0f - ((-sTanuki - 1.0f) / Mathf.Max(2.0f, distanciaAnticipacionAparicion)));
        }

        verticesMalla.Clear();
        coloresMalla.Clear();
        uvsMalla.Clear();
        triangulosMalla.Clear();
        puntosVisiblesActuales.Clear();
        coloresVisiblesActuales.Clear();

        float mitadAnchoExt = Mathf.Max(0.15f, anchoLinea * 0.5f);
        float mitadAnchoNuc = mitadAnchoExt * 0.65f;
        int secciones = 0;

        for (int i = 0; i < tramoActivo.puntos.Count; i++)
        {
            PuntoTrazadaIA pt = tramoActivo.puntos[i];
            float s = pt.distanciaAcumulada;
            if (s < sInicioVisible) continue;
            if (s > sFinVisible) break;

            puntosVisiblesActuales.Add(pt.posicion);
            coloresVisiblesActuales.Add(pt.colorAccion);

            float alpha = alphaGlobal * (0.78f + 0.22f * Mathf.Sin(s * (Mathf.PI * 2.0f / 2.2f)));
            Color cNuc = pt.colorAccion;
            cNuc.a *= alpha;
            Color cBor = pt.colorAccion;
            cBor.a *= alpha * 0.25f;

            Vector3 der = pt.derecha;
            verticesMalla.Add(pt.posicion - der * mitadAnchoExt);
            verticesMalla.Add(pt.posicion - der * mitadAnchoNuc);
            verticesMalla.Add(pt.posicion + der * mitadAnchoNuc);
            verticesMalla.Add(pt.posicion + der * mitadAnchoExt);

            coloresMalla.Add(cBor);
            coloresMalla.Add(cNuc);
            coloresMalla.Add(cNuc);
            coloresMalla.Add(cBor);

            float v = s * 0.25f;
            uvsMalla.Add(new Vector2(0.0f, v));
            uvsMalla.Add(new Vector2(0.25f, v));
            uvsMalla.Add(new Vector2(0.75f, v));
            uvsMalla.Add(new Vector2(1.0f, v));

            if (secciones > 0)
            {
                int bAnt = (secciones - 1) * 4;
                int bAct = secciones * 4;
                for (int f = 0; f < 3; f++)
                {
                    int i0 = bAnt + f, i1 = bAnt + f + 1, i2 = bAct + f, i3 = bAct + f + 1;
                    triangulosMalla.Add(i0); triangulosMalla.Add(i2); triangulosMalla.Add(i1);
                    triangulosMalla.Add(i1); triangulosMalla.Add(i2); triangulosMalla.Add(i3);
                }
            }
            secciones++;
        }

        if (secciones < 2)
        {
            OcultarLinea();
            return;
        }

        mallaLinea.Clear();
        mallaLinea.SetVertices(verticesMalla);
        mallaLinea.SetColors(coloresMalla);
        mallaLinea.SetUVs(0, uvsMalla);
        mallaLinea.SetTriangles(triangulosMalla, 0, true);
        mallaLinea.RecalculateNormals();
        meshRendererLinea.enabled = true;
    }

    private void OnDrawGizmos()
    {
        if (!mostrarLinea || puntosVisiblesActuales.Count < 2) return;
        for (int i = 0; i < puntosVisiblesActuales.Count - 1; i++)
        {
            Color c = i < coloresVisiblesActuales.Count ? coloresVisiblesActuales[i] : Color.green;
            c.a = 1.0f;
            Gizmos.color = c;
            Gizmos.DrawLine(puntosVisiblesActuales[i], puntosVisiblesActuales[i + 1]);
        }
    }
}
