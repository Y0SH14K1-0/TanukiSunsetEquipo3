using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Sistema de trazada optima en curvas con esquive inteligente de obstaculos
/// (estilo Forza Horizon / Assetto Corsa Competizione).
///
/// Funcionamiento:
/// 1. En tramos rectos lejos de una curva, NO se dibuja ninguna linea (pista limpia).
/// 2. La trazada de cada curva comienza a dibujarse sobre el asfalto 'distanciaAntesDeCurva' metros
///    ANTES de la entrada de la curva (variable modificable en Inspector desde TrazadaLinea,
///    TanukiAgent.distanciaVisualizacionLinea o RoadGenerator.distanciaInicioTrazada) y termina
///    justo en la salida de la curva (sin alargarse despues de la curva).
/// 3. Si la curva contiene obstaculos (automoviles, camiones, autobuses, rocas, barreras en la capa Obstacle),
///    calcula mediante Programacion Dinamica + suavizado continuo la ruta optima sobre el asfalto
///    que esquiva todos los obstaculos manteniendo el mejor paso por el apex.
/// 4. Los colores (Rojo = Frenar/Drift, Amarillo = Soltar acelerador, Verde = Acelerar) se adaptan
///    en tiempo real segun como viene manejando el Tanuki y la severidad de la curva/esquive.
/// </summary>
public class TrazadaLinea : MonoBehaviour
{
    public static TrazadaLinea Instance { get; private set; }

    public enum ZonaVelocidad
    {
        Verde_Acelerar = 0,
        Amarillo_SoltarAcelerador = 1,
        Rojo_FrenarODrift = 2
    }

    [System.Serializable]
    public struct PuntoTrazada
    {
        public Vector3 posicion;
        public Vector3 normal;
        public Vector3 tangente;
        public Vector3 derecha;
        public float distanciaAcumulada;
        public float progresoNormalizado;
        public float curvaturaLocal;
        public float curvaturaAnticipada;
        public float velocidadOptima;
        public float desplazamientoEsquive;
    }

    public class TramoCurva
    {
        public RoadSegment segmento;
        public readonly List<PuntoTrazada> puntos = new List<PuntoTrazada>(160);
        public float longitudTotal;
        public float distanciaApex;
        public float curvaturaMaximaCurva;
        public bool tieneObstaculosEsquivados;
        public Vector3 posicionInicio;
        public Vector3 tangenteInicio;
        public Vector3 posicionFin;
    }

    public struct EvaluacionAgenteTrazada
    {
        public bool valido;
        public bool enRangoCurva;
        public bool esquivandoObstaculo;
        public int indiceCurva;
        public int indiceMasCercano;
        public int indiceObjetivo;
        public Vector3 puntoMasCercano;
        public Vector3 puntoObjetivo;
        public Vector3 tangenteActual;
        public Vector3 tangenteObjetivo;
        public float distanciaLateral;
        public float desplazamientoLateralSigno;
        public float anguloErrorConduccion;
        public float anguloErrorSigno;
        public float velocidadOptima;
        public float severidad;
        public ZonaVelocidad zona;
        public Color colorZona;
    }

    [Header("Extension de la Trazada ANTES de la Curva")]
    [Tooltip("Activa o desactiva la proyeccion de la trazada en las curvas.")]
    public bool mostrarLinea = true;

    [Tooltip("VARIABLE PRINCIPAL: Metros ANTES de entrar a la curva donde empieza a dibujarse la trazada sobre la recta previa (no alarga la salida).")]
    public float distanciaAntesDeCurva = 15.0f;

    [Tooltip("Sincronizada con distanciaAntesDeCurva para compatibilidad con el Inspector.")]
    public float distanciaInicioVisualizacion = 15.0f;

    [Tooltip("Metros previos al inicio de la linea en los que la trazada empieza a aparecer suavemente frente al jugador.")]
    public float distanciaAnticipacionAparicion = 18.0f;

    [Tooltip("Distancia delante del Tanuki a partir de la cual se recorta la linea ya recorrida para que la camara siempre la vea limpia.")]
    public float distanciaMinimaVisibilidadCamara = 2.8f;

    [Tooltip("Longitud maxima hacia adelante de la curva proyectada.")]
    public float distanciaTramoVisible = 140.0f;

    [Tooltip("Suavizado de fundido (fade-in) en el inicio de la linea.")]
    public float distanciaFadeEntrada = 3.0f;

    [Tooltip("Suavizado de fundido (fade-out) al terminar la salida de la curva.")]
    public float distanciaFadeSalida = 4.0f;

    [Tooltip("Mantener desactivado para que solo se dibuje en curvas y no en toda la pista.")]
    public bool mostrarTodaLaPista = false;

    [Header("Esquive Inteligente de Obstaculos en Curva")]
    [Tooltip("Calcula la ruta optima esquivando automoviles, camiones, rocas y barreras dentro de la curva.")]
    public bool esquivarObstaculos = true;

    [Tooltip("Capas consideradas como obstaculos fisicos a esquivar (por defecto Layer 8 = Obstacle).")]
    public LayerMask mascaraObstaculos;

    [Tooltip("Margen lateral libre (en metros) desde la carroceria/borde del obstaculo hasta el centro de la trazada.")]
    public float margenSeguridadObstaculo = 2.45f;

    [Tooltip("Anticipacion longitudinal (en metros) antes y despues del obstaculo para iniciar la maniobra de esquive con suavidad.")]
    public float distanciaAnticipacionEsquive = 4.5f;

    [Tooltip("Peso de suavidad del cambio de carril al esquivar (valores mayores generan diagonales mas largas y progresivas).")]
    public float suavidadCambioCarrilEsquive = 16.0f;

    [Header("Geometria de la Cinta 3D sobre la Pista")]
    [Tooltip("Ancho de la cinta de trazada sobre el asfalto (en metros).")]
    public float anchoLinea = 0.95f;

    [Tooltip("Altura sobre la superficie de la pista para evitar parpadeo (Z-fighting).")]
    public float alturaSobrePista = 0.14f;

    [Tooltip("Separacion en metros entre muestras de la curva de la pista.")]
    public float resolucionMuestreo = 1.0f;

    [Tooltip("Margen minimo respecto a los bordes laterales (precipicio) de la pista.")]
    public float margenBordePista = 1.75f;

    [Tooltip("Activa el patron de chevrones/segmentos direccionales estilo Forza Horizon.")]
    public bool estiloSegmentadoForza = true;

    [Header("Parametros Dinamicos de Velocidad en Curva")]
    [Tooltip("Velocidad objetivo al salir de la curva hacia la recta (Verde).")]
    public float velocidadMaximaRecta = 45.0f;

    [Tooltip("Velocidad objetivo recomendada en el vertice (apex) o esquive cerrado (Rojo).")]
    public float velocidadMinimaCurva = 15.5f;

    [Tooltip("Distancia de anticipacion hacia el apex o chicane de obstaculo.")]
    public float distanciaAnticipacionFrenado = 24.0f;

    [Tooltip("Curvatura (grados por metro) de referencia para curvas cerradas.")]
    public float curvaturaMaximaFrenado = 1.65f;

    [Header("Colores (Forza Horizon / Assetto Corsa)")]
    public Color colorVerdeAcelerar = new Color(0.05f, 0.96f, 0.28f, 0.94f);
    public Color colorAmarilloPrecaucion = new Color(1.00f, 0.88f, 0.05f, 0.96f);
    public Color colorRojoFrenar = new Color(1.00f, 0.14f, 0.12f, 0.98f);

    [Header("Referencias")]
    public Transform objetivoVisualizacion;
    public LayerMask mascaraPista;

    private readonly List<TramoCurva> tramosCurva = new List<TramoCurva>(16);
    private readonly List<Vector3> puntosControlTemp = new List<Vector3>(16);
    private readonly List<Collider> obstaculosTemp = new List<Collider>(32);
    // Posicion original de cada Waypoint antes de que el esquive la modifique (evita acumulacion entre reconstrucciones).
    private readonly Dictionary<Transform, Vector3> posicionesOriginalesWaypoint = new Dictionary<Transform, Vector3>();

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
    private TanukiAgent agenteObjetivo;
    private RoadGenerator roadGeneratorRef;
    private int cacheIndiceCurvaVisual = 0;
    private float ultimaDistanciaAntesDeCurva = -1.0f;

    public bool TieneTrazadaValida => tramosCurva.Count > 0;
    [HideInInspector] public double ultimoTiempoGeneracionMs = 0.0;

    public static TrazadaLinea ObtenerOCrear(RoadGenerator generador)
    {
        if (Instance != null) return Instance;

        if (generador != null)
        {
            TrazadaLinea existente = generador.GetComponent<TrazadaLinea>();
            if (existente == null)
            {
                existente = generador.gameObject.AddComponent<TrazadaLinea>();
            }
            Instance = existente;
            return existente;
        }

        TrazadaLinea encontrado = FindFirstObjectByType<TrazadaLinea>();
        if (encontrado != null)
        {
            Instance = encontrado;
            return encontrado;
        }

        return null;
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }
        Instance = this;

        roadGeneratorRef = GetComponent<RoadGenerator>();
        AsegurarObjetivoVisualizacion();

        // Resolver cual variable modifico el desarrollador en el Inspector (TrazadaLinea, RoadGenerator o TanukiAgent)
        const float valorBase = 15.0f;
        float valorElegido = distanciaAntesDeCurva > 0.1f ? distanciaAntesDeCurva : valorBase;

        if (Mathf.Abs(distanciaAntesDeCurva - valorBase) > 0.1f && distanciaAntesDeCurva > 0.1f)
        {
            valorElegido = distanciaAntesDeCurva;
        }
        else if (Mathf.Abs(distanciaInicioVisualizacion - valorBase) > 0.1f && distanciaInicioVisualizacion > 0.1f)
        {
            valorElegido = distanciaInicioVisualizacion;
        }
        else if (roadGeneratorRef != null && Mathf.Abs(roadGeneratorRef.distanciaInicioTrazada - valorBase) > 0.1f && roadGeneratorRef.distanciaInicioTrazada > 0.1f)
        {
            valorElegido = roadGeneratorRef.distanciaInicioTrazada;
        }
        else if (agenteObjetivo != null && Mathf.Abs(agenteObjetivo.distanciaVisualizacionLinea - valorBase) > 0.1f && agenteObjetivo.distanciaVisualizacionLinea > 0.1f)
        {
            valorElegido = agenteObjetivo.distanciaVisualizacionLinea;
        }

        AplicarValorDistanciaPreCurva(Mathf.Max(2.0f, valorElegido));
        mostrarTodaLaPista = false;

        if (mascaraPista.value == 0)
        {
            int roadLayer = LayerMask.NameToLayer("Road");
            mascaraPista = (1 << 0) | (roadLayer != -1 ? (1 << roadLayer) : (1 << 6));
        }

        if (mascaraObstaculos.value == 0)
        {
            int obsLayer = LayerMask.NameToLayer("Obstacle");
            mascaraObstaculos = obsLayer != -1 ? (1 << obsLayer) : (1 << 8);
        }

        InicializarRenderizadorMalla();
    }

    private void AplicarValorDistanciaPreCurva(float nuevoValor)
    {
        distanciaAntesDeCurva = nuevoValor;
        distanciaInicioVisualizacion = nuevoValor;
        ultimaDistanciaAntesDeCurva = nuevoValor;

        if (roadGeneratorRef != null)
        {
            roadGeneratorRef.distanciaInicioTrazada = nuevoValor;
        }
        if (agenteObjetivo != null)
        {
            agenteObjetivo.distanciaVisualizacionLinea = nuevoValor;
        }
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
        }
        if (mallaLinea != null)
        {
            Destroy(mallaLinea);
        }
        if (materialLinea != null)
        {
            Destroy(materialLinea);
        }
    }

    private void InicializarRenderizadorMalla()
    {
        if (objetoMallaLinea != null) return;

        objetoMallaLinea = new GameObject("VisualizadorTrazadaCurvaOptima");
        objetoMallaLinea.transform.SetParent(transform, false);
        objetoMallaLinea.transform.localPosition = Vector3.zero;
        objetoMallaLinea.transform.localRotation = Quaternion.identity;
        objetoMallaLinea.layer = LayerMask.NameToLayer("Ignore Raycast") != -1
            ? LayerMask.NameToLayer("Ignore Raycast")
            : 2;

        meshFilterLinea = objetoMallaLinea.AddComponent<MeshFilter>();
        meshRendererLinea = objetoMallaLinea.AddComponent<MeshRenderer>();

        mallaLinea = new Mesh
        {
            name = "MallaTrazadaCurvaOptima"
        };
        mallaLinea.MarkDynamic();
        meshFilterLinea.sharedMesh = mallaLinea;

        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null)
        {
            shader = Shader.Find("Unlit/Color");
        }
        materialLinea = new Material(shader)
        {
            name = "MaterialTrazadaCurvaForza"
        };
        meshRendererLinea.sharedMaterial = materialLinea;
        meshRendererLinea.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        meshRendererLinea.receiveShadows = false;
        meshRendererLinea.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        meshRendererLinea.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        meshRendererLinea.enabled = false;
    }

    private void LateUpdate()
    {
        if (!mostrarLinea || !TieneTrazadaValida)
        {
            OcultarLinea();
            return;
        }

        AsegurarObjetivoVisualizacion();
        SincronizarDistanciaPreCurva();
        ActualizarProyeccionCurvaCercana();
    }

    private void SincronizarDistanciaPreCurva()
    {
        float nuevoValor = ultimaDistanciaAntesDeCurva;
        bool cambio = false;

        if (Mathf.Abs(distanciaAntesDeCurva - ultimaDistanciaAntesDeCurva) > 0.1f)
        {
            nuevoValor = Mathf.Max(2.0f, distanciaAntesDeCurva);
            cambio = true;
        }
        else if (Mathf.Abs(distanciaInicioVisualizacion - ultimaDistanciaAntesDeCurva) > 0.1f)
        {
            nuevoValor = Mathf.Max(2.0f, distanciaInicioVisualizacion);
            cambio = true;
        }
        else if (roadGeneratorRef != null && Mathf.Abs(roadGeneratorRef.distanciaInicioTrazada - ultimaDistanciaAntesDeCurva) > 0.1f)
        {
            nuevoValor = Mathf.Max(2.0f, roadGeneratorRef.distanciaInicioTrazada);
            cambio = true;
        }
        else if (agenteObjetivo != null && Mathf.Abs(agenteObjetivo.distanciaVisualizacionLinea - ultimaDistanciaAntesDeCurva) > 0.1f)
        {
            nuevoValor = Mathf.Max(2.0f, agenteObjetivo.distanciaVisualizacionLinea);
            cambio = true;
        }

        if (cambio)
        {
            AplicarValorDistanciaPreCurva(nuevoValor);
            if (roadGeneratorRef == null)
            {
                roadGeneratorRef = GetComponent<RoadGenerator>();
            }
            if (roadGeneratorRef != null && roadGeneratorRef.ObtenerSegmentosActivos() != null)
            {
                ReconstruirTrazada(roadGeneratorRef.ObtenerSegmentosActivos());
            }
        }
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

    private void AsegurarObjetivoVisualizacion()
    {
        if (objetivoVisualizacion != null && objetivoVisualizacion.gameObject.activeInHierarchy)
        {
            if (rbObjetivo == null || rbObjetivo.transform != objetivoVisualizacion)
            {
                rbObjetivo = objetivoVisualizacion.GetComponent<Rigidbody>();
                lbcObjetivo = objetivoVisualizacion.GetComponent<LongBoardControls>();
                agenteObjetivo = objetivoVisualizacion.GetComponent<TanukiAgent>();
            }
            return;
        }

        TanukiAgent[] agentes = FindObjectsByType<TanukiAgent>(FindObjectsSortMode.None);
        for (int i = 0; i < agentes.Length; i++)
        {
            if (agentes[i] != null && agentes[i].visualizar && agentes[i].gameObject.activeInHierarchy)
            {
                objetivoVisualizacion = agentes[i].transform;
                rbObjetivo = agentes[i].GetComponent<Rigidbody>();
                lbcObjetivo = agentes[i].GetComponent<LongBoardControls>();
                agenteObjetivo = agentes[i];
                return;
            }
        }

        if (TanukiTestRoot.Instance != null && TanukiTestRoot.Instance.longBoardControls != null)
        {
            objetivoVisualizacion = TanukiTestRoot.Instance.longBoardControls.transform;
            rbObjetivo = TanukiTestRoot.Instance.longBoardControls.rb;
            lbcObjetivo = TanukiTestRoot.Instance.longBoardControls;
            agenteObjetivo = objetivoVisualizacion.GetComponent<TanukiAgent>();
            return;
        }

        if (agentes.Length > 0 && agentes[0] != null)
        {
            objetivoVisualizacion = agentes[0].transform;
            rbObjetivo = agentes[0].GetComponent<Rigidbody>();
            lbcObjetivo = agentes[0].GetComponent<LongBoardControls>();
            agenteObjetivo = agentes[0];
        }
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
    /// Construye la trazada optima para cada CURVA activa en RoadGenerator,
    /// extendiendola 'distanciaAntesDeCurva' metros antes de la entrada de la curva y
    /// esquivando automaticamente cualquier obstaculo (autos, camiones, autobuses, rocas, barreras).
    /// </summary>
    public void ReconstruirTrazada(IEnumerable<RoadSegment> segmentosActivos)
    {
        if (segmentosActivos == null) return;
        var cronometroGeneracion = System.Diagnostics.Stopwatch.StartNew();
        RestaurarPosicionesWaypointOriginales();

        InicializarRenderizadorMalla();
        Physics.SyncTransforms();

        tramosCurva.Clear();

        List<Transform> waypointsSegmento = new List<Transform>(8);
        List<Transform> waypointsOrdenados = new List<Transform>(8);

        foreach (RoadSegment segmento in segmentosActivos)
        {
            if (segmento == null) continue;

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

            if (!EsSegmentoDeCurva(segmento, waypointsSegmento))
            {
                continue;
            }

            Vector3 inicioSeg = segmento.transform.position;
            Vector3 finSeg = segmento.endPosition.transform.position;

            Vector3 refPos = inicioSeg;
            while (waypointsSegmento.Count > 0)
            {
                int mejorIndice = 0;
                float mejorDistSqr = (waypointsSegmento[0].position - refPos).sqrMagnitude;
                for (int i = 1; i < waypointsSegmento.Count; i++)
                {
                    float dSqr = (waypointsSegmento[i].position - refPos).sqrMagnitude;
                    if (dSqr < mejorDistSqr)
                    {
                        mejorDistSqr = dSqr;
                        mejorIndice = i;
                    }
                }

                Transform wp = waypointsSegmento[mejorIndice];
                waypointsOrdenados.Add(wp);
                refPos = wp.position;
                waypointsSegmento.RemoveAt(mejorIndice);
            }

            foreach (Transform wpOriginal in waypointsOrdenados)
            {
                if (wpOriginal != null && !posicionesOriginalesWaypoint.ContainsKey(wpOriginal))
                {
                    posicionesOriginalesWaypoint.Add(wpOriginal, wpOriginal.position);
                }
            }

            TramoCurva curva = ConstruirTramoCurva(segmento, inicioSeg, finSeg, waypointsOrdenados);
            if (curva != null && curva.puntos.Count >= 4)
            {
                tramosCurva.Add(curva);
            }
        }

        cacheIndiceCurvaVisual = 0;
        ultimoTiempoGeneracionMs = cronometroGeneracion.Elapsed.TotalMilliseconds;
    }

    private void RestaurarPosicionesWaypointOriginales()
    {
        var claves = new List<Transform>(posicionesOriginalesWaypoint.Keys);
        foreach (Transform wp in claves)
        {
            if (wp == null)
            {
                posicionesOriginalesWaypoint.Remove(wp);
                continue;
            }
            wp.position = posicionesOriginalesWaypoint[wp];
        }
    }

    private TramoCurva ConstruirTramoCurva(
        RoadSegment segmento,
        Vector3 inicioSeg,
        Vector3 finSeg,
        List<Transform> waypointsOrdenados)
    {
        puntosControlTemp.Clear();

        Vector3 wpEntrada = waypointsOrdenados[0].position;
        Vector3 wpSalida = waypointsOrdenados[waypointsOrdenados.Count - 1].position;

        // Extender la trazada hacia atras ANTES de la entrada de la curva (wpEntrada) segun 'distanciaAntesDeCurva'.
        // El final de la curva queda fijo en wpSalida para que NUNCA crezca despues de la curva.
        float metrosAntes = Mathf.Max(2.0f, distanciaAntesDeCurva);
        Vector3 dirEntradaPista = segmento.transform.forward;
        Vector3 vectorInicioAWp0 = wpEntrada - inicioSeg;
        float distInicioAWp0 = vectorInicioAWp0.magnitude;
        Vector3 dirHaciaWp0 = distInicioAWp0 > 0.5f ? (vectorInicioAWp0 / distInicioAWp0) : dirEntradaPista;

        Vector3 puntoPreCurva;
        if (metrosAntes <= distInicioAWp0)
        {
            puntoPreCurva = wpEntrada - dirHaciaWp0 * metrosAntes;
        }
        else
        {
            float extraAntesDeSegmento = metrosAntes - distInicioAWp0;
            puntoPreCurva = inicioSeg - dirEntradaPista * extraAntesDeSegmento;
        }

        puntosControlTemp.Add(puntoPreCurva);

        // Si la linea pre-curva empieza antes del inicio del prefab, agregar punto intermedio en inicioSeg
        // para mantenerla perfectamente alineada con la recta previa
        if (metrosAntes > distInicioAWp0 + 4.0f && distInicioAWp0 > 4.0f)
        {
            Vector3 pIntermedio = new Vector3(
                Mathf.Lerp(inicioSeg.x, wpEntrada.x, 0.15f),
                inicioSeg.y,
                Mathf.Lerp(inicioSeg.z, wpEntrada.z, 0.15f)
            );
            puntosControlTemp.Add(pIntermedio);
        }
        else if (metrosAntes > 12.0f)
        {
            puntosControlTemp.Add(Vector3.Lerp(puntoPreCurva, wpEntrada, 0.5f));
        }

        // Waypoints de la curva (Entrada -> Apex -> Salida)
        for (int i = 0; i < waypointsOrdenados.Count; i++)
        {
            Vector3 candidato = waypointsOrdenados[i].position;
            if ((puntosControlTemp[puntosControlTemp.Count - 1] - candidato).sqrMagnitude > 2.0f)
            {
                puntosControlTemp.Add(candidato);
            }
        }

        // Cierre corto y fijo de 2.0m justo al terminar el Waypoint de salida (no crece despues de la curva)
        Vector3 dirHaciaSalida = (finSeg - wpSalida);
        float distSalida = dirHaciaSalida.magnitude;
        if (distSalida > 2.0f)
        {
            puntosControlTemp.Add(wpSalida + (dirHaciaSalida / distSalida) * 2.0f);
        }

        if (puntosControlTemp.Count < 2) return null;

        TramoCurva curva = new TramoCurva
        {
            segmento = segmento
        };

        // 1. Generar spline base Cubic Hermite
        int n = puntosControlTemp.Count;
        Vector3[] tangentes = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            if (i == 0) tangentes[i] = (puntosControlTemp[1] - puntosControlTemp[0]).normalized;
            else if (i == n - 1) tangentes[i] = (puntosControlTemp[n - 1] - puntosControlTemp[n - 2]).normalized;
            else
            {
                Vector3 dIn = (puntosControlTemp[i] - puntosControlTemp[i - 1]).normalized;
                Vector3 dOut = (puntosControlTemp[i + 1] - puntosControlTemp[i]).normalized;
                Vector3 bis = dIn + dOut;
                tangentes[i] = bis.sqrMagnitude > 0.001f ? bis.normalized : dOut;
            }
        }

        float pasoMuestreo = Mathf.Max(0.5f, resolucionMuestreo);
        for (int i = 0; i < n - 1; i++)
        {
            Vector3 p0 = puntosControlTemp[i];
            Vector3 p1 = puntosControlTemp[i + 1];
            float cuerda = Vector3.Distance(p0, p1);
            if (cuerda < 0.1f) continue;

            float angRad = Vector3.Angle(tangentes[i], tangentes[i + 1]) * Mathf.Deg2Rad;
            float factorArco = Mathf.Clamp(1.0f + 0.18f * angRad, 1.0f, 1.32f);

            Vector3 m0 = tangentes[i] * (cuerda * factorArco);
            Vector3 m1 = tangentes[i + 1] * (cuerda * factorArco);

            int pasos = Mathf.Max(2, Mathf.CeilToInt(cuerda / pasoMuestreo));
            int lim = (i == n - 2) ? pasos : pasos - 1;

            for (int s = 0; s <= lim; s++)
            {
                float t = (float)s / pasos;
                float t2 = t * t;
                float t3 = t2 * t;

                Vector3 pos = (2.0f * t3 - 3.0f * t2 + 1.0f) * p0
                            + (t3 - 2.0f * t2 + t) * m0
                            + (-2.0f * t3 + 3.0f * t2) * p1
                            + (t3 - t2) * m1;

                curva.puntos.Add(new PuntoTrazada
                {
                    posicion = pos,
                    normal = Vector3.up,
                    tangente = Vector3.forward,
                    derecha = Vector3.right
                });
            }
        }

        // 2. Proyeccion inicial sobre el asfalto de la pista
        ProyectarPuntosCurvaSobrePista(curva.puntos);

        // 3. Detectar y esquivar obstaculos en la curva (autos, camiones, autobuses, rocas, barreras)
        if (esquivarObstaculos)
        {
            curva.tieneObstaculosEsquivados = EsquivarObstaculosEnCurva(segmento, curva.puntos, waypointsOrdenados);
        }

        // 4. Calcular distancias, posicion del apex, curvatura (incluyendo la maniobra de esquive) y velocidad optima
        Vector3 posApexRef = waypointsOrdenados[Mathf.Min(1, waypointsOrdenados.Count - 1)].position;
        CalcularMetricasTramoCurva(curva, posApexRef);

        return curva;
    }

    private void RecolectarObstaculosDeCurva(RoadSegment segmento, List<Collider> destino)
    {
        destino.Clear();
        if (segmento == null) return;

        Collider[] colliders = segmento.GetComponentsInChildren<Collider>(false);
        for (int i = 0; i < colliders.Length; i++)
        {
            Collider col = colliders[i];
            if (col == null || !col.enabled || col.isTrigger || !col.gameObject.activeInHierarchy) continue;

            GameObject go = col.gameObject;
            if (go == segmento.gameObject) continue;
            if (go.CompareTag("Road") || go.CompareTag("Waypoint") || go.layer == 6) continue;

            bool esCapaObstaculo = (mascaraObstaculos.value & (1 << go.layer)) != 0 || go.layer == 8;
            bool esTagObstaculo = go.CompareTag("Car") || go.CompareTag("Crab") ||
                                  (go.transform.parent != null && (go.transform.parent.CompareTag("Car") || go.transform.parent.gameObject.layer == 8));

            if (esCapaObstaculo || esTagObstaculo)
            {
                destino.Add(col);
            }
        }
    }

    /// <summary>
    /// Calcula la distancia horizontal exacta (en el plano de la pista) desde un punto candidato hasta
    /// la caja orientada (OBB) o malla de un obstaculo, considerando un margen longitudinal de anticipacion.
    /// </summary>
    private float CalcularDistanciaHorizontalAObstaculo(
        Collider col,
        Vector3 puntoPista,
        Vector3 tangentePista,
        float anticipacionLongitudinal)
    {
        if (col == null) return float.MaxValue;

        // Evaluar tanto el punto central como puntos de anticipacion longitudinal delante y detras de la tabla
        float menorDist = EvaluarDistanciaPuntualACollider(col, puntoPista);
        if (anticipacionLongitudinal > 0.1f)
        {
            float dAdelante = EvaluarDistanciaPuntualACollider(col, puntoPista + tangentePista * anticipacionLongitudinal);
            float dAtras = EvaluarDistanciaPuntualACollider(col, puntoPista - tangentePista * anticipacionLongitudinal);
            float dMedioAdelante = EvaluarDistanciaPuntualACollider(col, puntoPista + tangentePista * (anticipacionLongitudinal * 0.5f));
            float dMedioAtras = EvaluarDistanciaPuntualACollider(col, puntoPista - tangentePista * (anticipacionLongitudinal * 0.5f));

            if (dAdelante < menorDist) menorDist = dAdelante;
            if (dAtras < menorDist) menorDist = dAtras;
            if (dMedioAdelante < menorDist) menorDist = dMedioAdelante;
            if (dMedioAtras < menorDist) menorDist = dMedioAtras;
        }

        return menorDist;
    }

    private float EvaluarDistanciaPuntualACollider(Collider col, Vector3 punto)
    {
        // Punto elevado 0.45m sobre el asfalto para coincidir con la altura de defensas de autos, rocas y barreras
        Vector3 pPrueba = punto + Vector3.up * 0.45f;

        if (col is BoxCollider box)
        {
            Transform tr = box.transform;
            Vector3 escala = tr.lossyScale;
            Vector3 localP = tr.InverseTransformPoint(pPrueba) - box.center;
            Vector3 mitad = box.size * 0.5f;

            // Descartar si esta en otro piso muy arriba o muy abajo
            float dy = Mathf.Max(0.0f, Mathf.Abs(localP.y) - mitad.y) * Mathf.Abs(escala.y);
            if (dy > 3.0f) return float.MaxValue;

            float dx = (Mathf.Abs(localP.x) - mitad.x) * Mathf.Abs(escala.x);
            float dz = (Mathf.Abs(localP.z) - mitad.z) * Mathf.Abs(escala.z);

            if (dx <= 0.0f && dz <= 0.0f)
            {
                // El punto cae DENTRO de la huella del automovil/barrera (distancia negativa = penetracion)
                return Mathf.Max(dx, dz);
            }

            float ox = Mathf.Max(0.0f, dx);
            float oz = Mathf.Max(0.0f, dz);
            return Mathf.Sqrt(ox * ox + oz * oz);
        }

        // Para MeshCollider convexo (rocas rock_b, rock_f) o Sphere/CapsuleCollider
        Vector3 masCercano;
        if (col is MeshCollider mc && !mc.convex)
        {
            masCercano = col.bounds.ClosestPoint(pPrueba);
        }
        else
        {
            masCercano = col.ClosestPoint(pPrueba);
        }

        if (Mathf.Abs(masCercano.y - pPrueba.y) > 3.0f)
        {
            return float.MaxValue;
        }

        Vector3 diffXZ = pPrueba - masCercano;
        diffXZ.y = 0.0f;
        float distXZ = diffXZ.magnitude;

        // Si ClosestPoint devuelve el mismo punto, estamos dentro del volumen convexo de la roca
        if (distXZ < 0.001f)
        {
            Vector3 centroBounds = col.bounds.center;
            float radioAprox = Mathf.Max(col.bounds.extents.x, col.bounds.extents.z);
            float distCentro = Vector2.Distance(new Vector2(pPrueba.x, pPrueba.z), new Vector2(centroBounds.x, centroBounds.z));
            return distCentro - radioAprox;
        }

        return distXZ;
    }

    /// <summary>
    /// Utiliza Programacion Dinamica (algoritmo de camino optimo de Viterbi sobre malla lateral de la pista)
    /// seguido de suavizado continuo para encontrar la mejor trazada que esquiva todos los obstaculos
    /// de la curva sin salirse del asfalto.
    /// </summary>
    private bool EsquivarObstaculosEnCurva(
        RoadSegment segmento,
        List<PuntoTrazada> listaPuntos,
        List<Transform> waypointsOrdenados)
    {
        RecolectarObstaculosDeCurva(segmento, obstaculosTemp);
        if (obstaculosTemp.Count == 0 || listaPuntos.Count < 4)
        {
            return false;
        }

        int total = listaPuntos.Count;
        Vector3[] tangentesBase = new Vector3[total];
        Vector3[] derechasBase = new Vector3[total];
        float[] limiteIzq = new float[total];
        float[] limiteDer = new float[total];

        float radioSeguridad = Mathf.Max(1.6f, margenSeguridadObstaculo);
        float radioBloqueo = Mathf.Max(1.05f, radioSeguridad * 0.62f);
        float anticipacionLong = Mathf.Max(1.0f, distanciaAnticipacionEsquive);
        bool algunPuntoAfectado = false;

        // 1. Medir los limites reales de asfalto [limiteIzq, limiteDer] en cada estacion de la curva
        for (int i = 0; i < total; i++)
        {
            Vector3 p = listaPuntos[i].posicion;
            Vector3 t;
            if (i == 0) t = (listaPuntos[1].posicion - p);
            else if (i == total - 1) t = (p - listaPuntos[total - 2].posicion);
            else t = (listaPuntos[i + 1].posicion - listaPuntos[i - 1].posicion);
            t.y = 0.0f;
            if (t.sqrMagnitude < 0.0001f) t = Vector3.forward;
            t.Normalize();

            Vector3 r = new Vector3(t.z, 0.0f, -t.x);
            tangentesBase[i] = t;
            derechasBase[i] = r;

            float maxIzq = 0.0f;
            for (float d = 0.6f; d <= 10.5f; d += 0.6f)
            {
                if (IntentarRaycastPista(p - r * d, out _)) maxIzq = -d;
                else break;
            }

            float maxDer = 0.0f;
            for (float d = 0.6f; d <= 10.5f; d += 0.6f)
            {
                if (IntentarRaycastPista(p + r * d, out _)) maxDer = d;
                else break;
            }

            float anchoTotal = maxDer - maxIzq;
            float margenEfectivo = Mathf.Min(margenBordePista, anchoTotal * 0.22f);
            limiteIzq[i] = Mathf.Min(-0.5f, maxIzq + margenEfectivo);
            limiteDer[i] = Mathf.Max(0.5f, maxDer - margenEfectivo);

            // Comprobar si la linea base en esta estacion pasa cerca de algun obstaculo
            if (!algunPuntoAfectado)
            {
                for (int c = 0; c < obstaculosTemp.Count; c++)
                {
                    if (CalcularDistanciaHorizontalAObstaculo(obstaculosTemp[c], p, t, anticipacionLong) < radioSeguridad)
                    {
                        algunPuntoAfectado = true;
                        break;
                    }
                }
            }
        }

        if (!algunPuntoAfectado)
        {
            return false;
        }

        // 2. Programacion Dinamica sobre malla de desplazamientos laterales d_m en [-7.5m, +7.5m]
        const int M = 41;
        const int indiceCentro = 20;
        const float pasoLateral = 0.375f; // 20 * 0.375 = 7.5m a cada lado

        float[,] costoAcumulado = new float[total, M];
        int[,] mejorAnterior = new int[total, M];

        for (int i = 0; i < total; i++)
        {
            Vector3 pBase = listaPuntos[i].posicion;
            Vector3 tBase = tangentesBase[i];
            Vector3 rBase = derechasBase[i];
            float lIzq = limiteIzq[i];
            float lDer = limiteDer[i];

            for (int m = 0; m < M; m++)
            {
                float d = (m - indiceCentro) * pasoLateral;
                float costoEstado = 0.0f;

                // Penalizar fuertemente salirse de los limites seguros del asfalto
                if (d < lIzq)
                {
                    costoEstado += 25000.0f + (lIzq - d) * 25000.0f;
                }
                else if (d > lDer)
                {
                    costoEstado += 25000.0f + (d - lDer) * 25000.0f;
                }

                Vector3 pCand = pBase + rBase * d;
                if (IntentarRaycastPista(pCand, out RaycastHit hitPista))
                {
                    pCand = hitPista.point;
                }
                else
                {
                    costoEstado += 80000.0f;
                }

                // Evaluar distancia al obstaculo mas cercano desde este carril candidato
                float menorClearance = float.MaxValue;
                for (int c = 0; c < obstaculosTemp.Count; c++)
                {
                    float distObs = CalcularDistanciaHorizontalAObstaculo(obstaculosTemp[c], pCand, tBase, anticipacionLong);
                    if (distObs < menorClearance)
                    {
                        menorClearance = distObs;
                    }
                }

                if (menorClearance < radioBloqueo)
                {
                    // Colision o paso por encima del obstaculo: prohibido
                    costoEstado += 120000.0f + (radioBloqueo - menorClearance) * 80000.0f;
                }
                else if (menorClearance < radioSeguridad)
                {
                    // Campo repulsivo suave alrededor del obstaculo para mantener holgura de seguridad
                    float u = (radioSeguridad - menorClearance) / Mathf.Max(0.1f, radioSeguridad - radioBloqueo);
                    costoEstado += 260.0f * u * u;
                }

                // Atraccion suave hacia la trazada optima del apex (d = 0) cuando el camino esta libre
                float pesoApex = 0.42f;
                if (i == 0 || i == total - 1) pesoApex = 0.85f;
                costoEstado += pesoApex * d * d;

                if (i == 0)
                {
                    costoAcumulado[0, m] = costoEstado;
                    mejorAnterior[0, m] = m;
                }
                else
                {
                    float mejorCostoPrev = float.MaxValue;
                    int mejorMPrev = m;

                    // Permitir cambio de carril progresivo entre estaciones consecutivas
                    int mMin = Mathf.Max(0, m - 3);
                    int mMax = Mathf.Min(M - 1, m + 3);
                    for (int mPrev = mMin; mPrev <= mMax; mPrev++)
                    {
                        float dPrev = (mPrev - indiceCentro) * pasoLateral;
                        float deltaD = d - dPrev;
                        float costoTransicion = suavidadCambioCarrilEsquive * (deltaD * deltaD);
                        float totalCand = costoAcumulado[i - 1, mPrev] + costoTransicion;

                        if (totalCand < mejorCostoPrev)
                        {
                            mejorCostoPrev = totalCand;
                            mejorMPrev = mPrev;
                        }
                    }

                    costoAcumulado[i, m] = mejorCostoPrev + costoEstado;
                    mejorAnterior[i, m] = mejorMPrev;
                }
            }
        }

        // 3. Backtracking para recuperar el perfil optimo de desplazamiento lateral dOpt[i]
        int mejorMFinal = indiceCentro;
        float mejorCostoFinal = float.MaxValue;
        for (int m = 0; m < M; m++)
        {
            if (costoAcumulado[total - 1, m] < mejorCostoFinal)
            {
                mejorCostoFinal = costoAcumulado[total - 1, m];
                mejorMFinal = m;
            }
        }

        float[] dOpt = new float[total];
        int cursorM = mejorMFinal;
        for (int i = total - 1; i >= 0; i--)
        {
            dOpt[i] = Mathf.Clamp((cursorM - indiceCentro) * pasoLateral, limiteIzq[i], limiteDer[i]);
            cursorM = mejorAnterior[i, cursorM];
        }

        // 4. Suavizado continuo del desplazamiento lateral con verificacion de seguridad contra obstaculos
        float[] dBuffer = new float[total];
        for (int pasada = 0; pasada < 8; pasada++)
        {
            dBuffer[0] = dOpt[0] * 0.7f + dOpt[1] * 0.3f;
            dBuffer[total - 1] = dOpt[total - 1] * 0.7f + dOpt[total - 2] * 0.3f;

            for (int i = 1; i < total - 1; i++)
            {
                dBuffer[i] = dOpt[i - 1] * 0.25f + dOpt[i] * 0.50f + dOpt[i + 1] * 0.25f;
            }

            for (int i = 0; i < total; i++)
            {
                float dCand = Mathf.Clamp(dBuffer[i], limiteIzq[i], limiteDer[i]);
                Vector3 pCand = listaPuntos[i].posicion + derechasBase[i] * dCand;

                bool seguro = IntentarRaycastPista(pCand, out RaycastHit hitCand);
                if (seguro)
                {
                    for (int c = 0; c < obstaculosTemp.Count; c++)
                    {
                        float distCand = CalcularDistanciaHorizontalAObstaculo(obstaculosTemp[c], hitCand.point, tangentesBase[i], anticipacionLong * 0.5f);
                        if (distCand < radioBloqueo)
                        {
                            seguro = false;
                            break;
                        }
                    }
                }

                if (seguro)
                {
                    dOpt[i] = dCand;
                }
            }
        }

        // 5. Aplicar el desplazamiento de esquive a los puntos de la curva y reproyectar sobre el asfalto
        for (int i = 0; i < total; i++)
        {
            PuntoTrazada pt = listaPuntos[i];
            pt.desplazamientoEsquive = dOpt[i];
            Vector3 nuevaPos = pt.posicion + derechasBase[i] * dOpt[i];

            if (IntentarRaycastPista(nuevaPos, out RaycastHit hit))
            {
                pt.normal = hit.normal;
                pt.posicion = hit.point + hit.normal * alturaSobrePista;
            }
            else
            {
                pt.posicion = nuevaPos;
            }

            listaPuntos[i] = pt;
        }

        // 6. Suavizado geometrico final sobre el asfalto respetando el margen de bloqueo de los obstaculos
        Vector3[] posBuffer = new Vector3[total];
        for (int pasada = 0; pasada < 2; pasada++)
        {
            posBuffer[0] = listaPuntos[0].posicion;
            posBuffer[total - 1] = listaPuntos[total - 1].posicion;

            for (int i = 1; i < total - 1; i++)
            {
                posBuffer[i] = listaPuntos[i - 1].posicion * 0.25f
                             + listaPuntos[i].posicion * 0.50f
                             + listaPuntos[i + 1].posicion * 0.25f;
            }

            for (int i = 1; i < total - 1; i++)
            {
                if (!IntentarRaycastPista(posBuffer[i], out RaycastHit hit)) continue;

                bool libreDeObstaculo = true;
                for (int c = 0; c < obstaculosTemp.Count; c++)
                {
                    if (EvaluarDistanciaPuntualACollider(obstaculosTemp[c], hit.point) < radioBloqueo * 0.95f)
                    {
                        libreDeObstaculo = false;
                        break;
                    }
                }

                if (libreDeObstaculo)
                {
                    PuntoTrazada pt = listaPuntos[i];
                    pt.normal = hit.normal;
                    pt.posicion = hit.point + hit.normal * alturaSobrePista;
                    listaPuntos[i] = pt;
                }
            }
        }

        // 7. Alinear los colliders Waypoint de la curva con la nueva ruta libre de obstaculos
        // para que durante el entrenamiento el TanukiAgent cobre la recompensa al esquivar el obstaculo
        for (int w = 0; w < waypointsOrdenados.Count; w++)
        {
            Transform wp = waypointsOrdenados[w];
            if (wp == null) continue;

            int idxMasCercano = 0;
            float menorDistSqr = float.MaxValue;
            for (int i = 0; i < total; i++)
            {
                float dSqr = (listaPuntos[i].posicion - wp.position).sqrMagnitude;
                if (dSqr < menorDistSqr)
                {
                    menorDistSqr = dSqr;
                    idxMasCercano = i;
                }
            }

            if (Mathf.Abs(listaPuntos[idxMasCercano].desplazamientoEsquive) > 0.75f)
            {
                wp.position = listaPuntos[idxMasCercano].posicion + Vector3.up * 0.5f;
            }
        }

        return true;
    }

    private void ProyectarPuntosCurvaSobrePista(List<PuntoTrazada> listaPuntos)
    {
        int total = listaPuntos.Count;
        if (total < 2) return;

        for (int i = 0; i < total; i++)
        {
            PuntoTrazada pt = listaPuntos[i];
            Vector3 dirAdelante = (i < total - 1)
                ? (listaPuntos[i + 1].posicion - pt.posicion)
                : (pt.posicion - listaPuntos[i - 1].posicion);
            dirAdelante.y = 0.0f;
            if (dirAdelante.sqrMagnitude < 0.0001f) dirAdelante = Vector3.forward;
            dirAdelante.Normalize();

            Vector3 dirDerecha = new Vector3(dirAdelante.z, 0.0f, -dirAdelante.x);
            Vector3 posAjustada = pt.posicion;

            if (!IntentarRaycastPista(posAjustada, out _))
            {
                for (int paso = 1; paso <= 14; paso++)
                {
                    float offset = paso * 1.0f;
                    if (IntentarRaycastPista(posAjustada + dirDerecha * offset, out _))
                    {
                        posAjustada += dirDerecha * offset;
                        break;
                    }
                    if (IntentarRaycastPista(posAjustada - dirDerecha * offset, out _))
                    {
                        posAjustada -= dirDerecha * offset;
                        break;
                    }
                }
            }

            if (margenBordePista > 0.1f)
            {
                bool sueloDer = IntentarRaycastPista(posAjustada + dirDerecha * margenBordePista, out _);
                bool sueloIzq = IntentarRaycastPista(posAjustada - dirDerecha * margenBordePista, out _);

                if (!sueloDer && sueloIzq) posAjustada -= dirDerecha * (margenBordePista * 0.65f);
                else if (!sueloIzq && sueloDer) posAjustada += dirDerecha * (margenBordePista * 0.65f);
            }

            if (IntentarRaycastPista(posAjustada, out RaycastHit hitFinal))
            {
                pt.normal = hitFinal.normal;
                pt.posicion = hitFinal.point + hitFinal.normal * alturaSobrePista;
            }
            else
            {
                pt.normal = Vector3.up;
                pt.posicion = posAjustada + Vector3.up * alturaSobrePista;
            }

            listaPuntos[i] = pt;
        }

        Vector3[] bufferPos = new Vector3[total];
        for (int pasada = 0; pasada < 2; pasada++)
        {
            bufferPos[0] = listaPuntos[0].posicion;
            bufferPos[total - 1] = listaPuntos[total - 1].posicion;

            for (int i = 1; i < total - 1; i++)
            {
                bufferPos[i] = listaPuntos[i - 1].posicion * 0.25f
                             + listaPuntos[i].posicion * 0.50f
                             + listaPuntos[i + 1].posicion * 0.25f;
            }

            for (int i = 1; i < total - 1; i++)
            {
                PuntoTrazada pt = listaPuntos[i];
                if (IntentarRaycastPista(bufferPos[i], out RaycastHit hit))
                {
                    pt.normal = hit.normal;
                    pt.posicion = hit.point + hit.normal * alturaSobrePista;
                }
                else
                {
                    pt.posicion = bufferPos[i];
                }
                listaPuntos[i] = pt;
            }
        }
    }

    private void CalcularMetricasTramoCurva(TramoCurva curva, Vector3 posApexWaypoint)
    {
        List<PuntoTrazada> pts = curva.puntos;
        int total = pts.Count;

        float acumulada = 0.0f;
        int idxApex = total / 2;
        float menorDistApexSqr = float.MaxValue;

        for (int i = 0; i < total; i++)
        {
            PuntoTrazada pt = pts[i];
            if (i > 0)
            {
                acumulada += Vector3.Distance(pts[i - 1].posicion, pt.posicion);
            }
            pt.distanciaAcumulada = acumulada;

            float dApexSqr = (pt.posicion - posApexWaypoint).sqrMagnitude;
            if (dApexSqr < menorDistApexSqr)
            {
                menorDistApexSqr = dApexSqr;
                idxApex = i;
            }

            Vector3 tangente;
            if (i == 0) tangente = (pts[1].posicion - pt.posicion).normalized;
            else if (i == total - 1) tangente = (pt.posicion - pts[total - 2].posicion).normalized;
            else tangente = (pts[i + 1].posicion - pts[i - 1].posicion).normalized;

            if (tangente.sqrMagnitude < 0.0001f) tangente = Vector3.forward;
            pt.tangente = tangente;

            Vector3 derecha = Vector3.Cross(pt.normal, tangente);
            pt.derecha = derecha.sqrMagnitude > 0.0001f ? derecha.normalized : Vector3.right;

            pts[i] = pt;
        }

        curva.longitudTotal = Mathf.Max(1.0f, acumulada);
        curva.distanciaApex = pts[idxApex].distanciaAcumulada;
        curva.posicionInicio = pts[0].posicion;
        curva.tangenteInicio = pts[0].tangente;
        curva.posicionFin = pts[total - 1].posicion;

        int ventana = 3;
        float maxCurvatura = 0.0f;
        for (int i = 0; i < total; i++)
        {
            int idxAnt = Mathf.Max(0, i - ventana);
            int idxSig = Mathf.Min(total - 1, i + ventana);

            PuntoTrazada pt = pts[i];
            pt.progresoNormalizado = pt.distanciaAcumulada / curva.longitudTotal;

            Vector3 vIn = pts[i].posicion - pts[idxAnt].posicion;
            Vector3 vOut = pts[idxSig].posicion - pts[i].posicion;
            vIn.y = 0.0f;
            vOut.y = 0.0f;

            float deltaS = Mathf.Max(1.0f, (pts[idxSig].distanciaAcumulada - pts[idxAnt].distanciaAcumulada) * 0.5f);
            pt.curvaturaLocal = (vIn.sqrMagnitude > 0.01f && vOut.sqrMagnitude > 0.01f)
                ? Vector3.Angle(vIn, vOut) / deltaS
                : 0.0f;

            if (pt.curvaturaLocal > maxCurvatura)
            {
                maxCurvatura = pt.curvaturaLocal;
            }
            pts[i] = pt;
        }

        curva.curvaturaMaximaCurva = Mathf.Max(0.8f, maxCurvatura);

        float uApex = Mathf.Clamp(curva.distanciaApex / curva.longitudTotal, 0.30f, 0.78f);

        for (int i = 0; i < total; i++)
        {
            PuntoTrazada pt = pts[i];
            float sActual = pt.distanciaAcumulada;
            float maxAnticipada = pt.curvaturaLocal * 0.65f;

            for (int j = i; j < total; j++)
            {
                float dS = pts[j].distanciaAcumulada - sActual;
                if (dS > distanciaAnticipacionFrenado) break;

                float peso = dS <= 15.0f
                    ? 1.0f
                    : Mathf.Lerp(1.0f, 0.0f, (dS - 15.0f) / Mathf.Max(1.0f, distanciaAnticipacionFrenado - 15.0f));

                float c = pts[j].curvaturaLocal * peso;
                if (c > maxAnticipada) maxAnticipada = c;
            }

            if (sActual < curva.distanciaApex)
            {
                float distAlApex = curva.distanciaApex - sActual;
                float factorAproximacionApex = Mathf.Clamp01(1.0f - (distAlApex / Mathf.Max(35.0f, curva.distanciaApex)));
                float exigenciaApex = curva.curvaturaMaximaCurva * Mathf.Lerp(0.45f, 1.0f, factorAproximacionApex);
                if (exigenciaApex > maxAnticipada)
                {
                    maxAnticipada = exigenciaApex;
                }
            }

            if (pt.progresoNormalizado > uApex)
            {
                float factorSalida = Mathf.Clamp01((pt.progresoNormalizado - uApex) / Mathf.Max(0.1f, (1.0f - uApex) * 0.75f));
                maxAnticipada *= (1.0f - factorSalida * 0.88f);
            }

            pt.curvaturaAnticipada = maxAnticipada;
            float factorCurva = Mathf.Clamp01(maxAnticipada / Mathf.Max(0.1f, curvaturaMaximaFrenado));
            pt.velocidadOptima = Mathf.Lerp(velocidadMaximaRecta, velocidadMinimaCurva, factorCurva);

            pts[i] = pt;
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

    /// <summary>
    /// Busca la curva activa o proxima para el Tanuki.
    /// Si el Tanuki ya esta terminando los ultimos metros de una curva y la siguiente curva ya esta dentro
    /// del rango de anticipacion, avanza automaticamente a la siguiente curva para que su linea pre-curva
    /// se vea con toda la anticipacion configurada en 'distanciaAntesDeCurva'.
    /// </summary>
    private bool IntentarObtenerCurvaEnRango(
        Vector3 posicionAgente,
        float rangoActivacionMetros,
        ref int indiceCurvaCache,
        out TramoCurva curvaActiva,
        out int indicePuntoMasCercano,
        out float distanciaSAgenteEnCurva)
    {
        curvaActiva = null;
        indicePuntoMasCercano = 0;
        distanciaSAgenteEnCurva = 0.0f;

        if (tramosCurva.Count == 0) return false;

        float rangoPreInicio = Mathf.Max(8.0f, distanciaAnticipacionAparicion);
        float radioMaximoBusqueda = Mathf.Max(45.0f, rangoActivacionMetros + rangoPreInicio + 20.0f);
        float radioMaximoBusquedaSqr = radioMaximoBusqueda * radioMaximoBusqueda;
        int inicioBusqueda = Mathf.Clamp(indiceCurvaCache, 0, tramosCurva.Count - 1);

        for (int intento = 0; intento < tramosCurva.Count; intento++)
        {
            int idxCurva = (inicioBusqueda + intento) % tramosCurva.Count;
            TramoCurva curva = tramosCurva[idxCurva];
            List<PuntoTrazada> pts = curva.puntos;
            int totalPts = pts.Count;
            if (totalPts < 2) continue;

            int mejorIdx = 0;
            float mejorDistSqr = float.MaxValue;
            for (int i = 0; i < totalPts; i++)
            {
                float dSqr = (pts[i].posicion - posicionAgente).sqrMagnitude;
                if (dSqr < mejorDistSqr)
                {
                    mejorDistSqr = dSqr;
                    mejorIdx = i;
                }
            }

            if (mejorDistSqr > radioMaximoBusquedaSqr) continue;

            if (mejorIdx == 0)
            {
                Vector3 haciaInicio = curva.posicionInicio - posicionAgente;
                haciaInicio.y = 0.0f;
                float distPlanaInicio = haciaInicio.magnitude;
                float distFrente = Vector3.Dot(haciaInicio, curva.tangenteInicio);

                // Activar cuando el Tanuki se acerca al punto de inicio pre-curva (s = 0)
                // para que vea el inicio de la linea sobre el asfalto 'distanciaAntesDeCurva' metros antes de la curva
                if (distPlanaInicio <= rangoPreInicio || (distFrente >= -2.0f && distFrente <= rangoPreInicio && distPlanaInicio <= rangoPreInicio + 10.0f))
                {
                    indiceCurvaCache = idxCurva;
                    curvaActiva = curva;
                    indicePuntoMasCercano = 0;
                    distanciaSAgenteEnCurva = -Mathf.Max(0.0f, distFrente);
                    return true;
                }
            }
            else if (mejorIdx < totalPts - 2)
            {
                Vector3 offsetLat = posicionAgente - pts[mejorIdx].posicion;
                offsetLat.y = 0.0f;
                if (offsetLat.magnitude <= 18.0f)
                {
                    indiceCurvaCache = idxCurva;
                    curvaActiva = curva;
                    indicePuntoMasCercano = mejorIdx;
                    distanciaSAgenteEnCurva = pts[mejorIdx].distanciaAcumulada;
                    return true;
                }
            }
        }

        return false;
    }

    public void EvaluarColorPuntoCurvaSegunConduccion(
        in PuntoTrazada puntoCurva,
        float uApex,
        float rapidezTanuki,
        float distanciaLateralTanuki,
        float anguloErrorTanuki,
        float inputVertical,
        bool estaDrifteando,
        out float velocidadSeguraPunto,
        out float severidad,
        out ZonaVelocidad zona,
        out Color colorResultado)
    {
        float penalizacionEntrada = Mathf.Clamp01((distanciaLateralTanuki / 7.5f) * 0.45f + (anguloErrorTanuki / 45.0f) * 0.55f);
        velocidadSeguraPunto = Mathf.Lerp(puntoCurva.velocidadOptima, velocidadMinimaCurva * 0.82f, penalizacionEntrada);

        float exigenciaPunto = Mathf.Clamp01(puntoCurva.curvaturaAnticipada / Mathf.Max(0.1f, curvaturaMaximaFrenado));

        float velEfectiva = Mathf.Max(rapidezTanuki, 18.0f);
        float excesoVelocidad = (velEfectiva - velocidadSeguraPunto) / Mathf.Max(1.0f, velocidadMaximaRecta - velocidadMinimaCurva);

        float factorAcelerador = (inputVertical > 0.15f && rapidezTanuki > velocidadSeguraPunto * 0.85f)
            ? inputVertical * 0.15f
            : 0.0f;

        float alivioDrift = (estaDrifteando && anguloErrorTanuki < 30.0f)
            ? -0.10f
            : 0.0f;

        // Si en este punto la linea esta esquivando un obstaculo, exigir mayor precaucion si viene rapido
        float exigenciaEsquive = Mathf.Abs(puntoCurva.desplazamientoEsquive) > 0.8f
            ? Mathf.Clamp01(Mathf.Abs(puntoCurva.desplazamientoEsquive) / 5.0f) * 0.16f
            : 0.0f;

        severidad = Mathf.Clamp01(
            exigenciaPunto * 0.52f +
            Mathf.Max(0.0f, excesoVelocidad) * 0.82f +
            penalizacionEntrada * 0.25f +
            exigenciaEsquive +
            factorAcelerador +
            alivioDrift
        );

        if (puntoCurva.progresoNormalizado > uApex + 0.08f && Mathf.Abs(puntoCurva.desplazamientoEsquive) < 1.2f)
        {
            float tSalida = Mathf.Clamp01((puntoCurva.progresoNormalizado - (uApex + 0.08f)) / Mathf.Max(0.1f, 0.92f - uApex));
            severidad *= (1.0f - tSalida * 0.78f);
        }

        if (severidad < 0.34f)
        {
            zona = ZonaVelocidad.Verde_Acelerar;
            float t = Mathf.Clamp01(severidad / 0.34f);
            colorResultado = Color.Lerp(colorVerdeAcelerar, colorAmarilloPrecaucion, t * 0.35f);
        }
        else if (severidad < 0.65f)
        {
            zona = ZonaVelocidad.Amarillo_SoltarAcelerador;
            float t = Mathf.Clamp01((severidad - 0.34f) / 0.31f);
            if (t < 0.5f)
            {
                colorResultado = Color.Lerp(
                    Color.Lerp(colorVerdeAcelerar, colorAmarilloPrecaucion, 0.35f),
                    colorAmarilloPrecaucion,
                    t * 2.0f
                );
            }
            else
            {
                colorResultado = Color.Lerp(
                    colorAmarilloPrecaucion,
                    Color.Lerp(colorAmarilloPrecaucion, colorRojoFrenar, 0.35f),
                    (t - 0.5f) * 2.0f
                );
            }
        }
        else
        {
            zona = ZonaVelocidad.Rojo_FrenarODrift;
            float t = Mathf.Clamp01((severidad - 0.65f) / 0.35f);
            colorResultado = Color.Lerp(
                Color.Lerp(colorAmarilloPrecaucion, colorRojoFrenar, 0.35f),
                colorRojoFrenar,
                t
            );
        }
    }

    public EvaluacionAgenteTrazada EvaluarAgente(
        Vector3 posicionAgente,
        Vector3 velocidadLineal,
        Vector3 forwardAgente,
        float inputHorizontal,
        float inputVertical,
        bool estaDrifteando,
        float rangoActivacionCurva,
        ref int indiceCurvaCache)
    {
        EvaluacionAgenteTrazada resultado = default;
        if (!TieneTrazadaValida)
        {
            resultado.valido = false;
            return resultado;
        }

        bool enCurva = IntentarObtenerCurvaEnRango(
            posicionAgente,
            rangoActivacionCurva,
            ref indiceCurvaCache,
            out TramoCurva curva,
            out int idxCercano,
            out float sAgente
        );

        if (!enCurva || curva == null)
        {
            resultado.valido = true;
            resultado.enRangoCurva = false;
            resultado.zona = ZonaVelocidad.Verde_Acelerar;
            return resultado;
        }

        List<PuntoTrazada> pts = curva.puntos;
        int total = pts.Count;
        PuntoTrazada ptActual = pts[idxCercano];

        // Mirar 8 metros adelante sobre la trazada (que ya esquiva obstaculos) para guiar el timon del agente
        float sObjetivo = Mathf.Max(0.0f, sAgente) + 8.0f;
        int idxObj = idxCercano;
        while (idxObj < total - 1 && pts[idxObj].distanciaAcumulada < sObjetivo)
        {
            idxObj++;
        }

        PuntoTrazada ptObjetivo = pts[idxObj];

        float rapidez = velocidadLineal.magnitude;
        Vector3 dirMovimiento = rapidez > 1.5f
            ? new Vector3(velocidadLineal.x, 0.0f, velocidadLineal.z).normalized
            : new Vector3(forwardAgente.x, 0.0f, forwardAgente.z).normalized;
        if (dirMovimiento.sqrMagnitude < 0.0001f) dirMovimiento = ptActual.tangente;

        Vector3 haciaObjetivo = ptObjetivo.posicion - posicionAgente;
        haciaObjetivo.y = 0.0f;
        Vector3 dirIdeal = haciaObjetivo.sqrMagnitude > 0.25f ? haciaObjetivo.normalized : ptObjetivo.tangente;

        float anguloErrorSigno = Vector3.SignedAngle(dirMovimiento, dirIdeal, Vector3.up);
        float anguloErrorAbs = Mathf.Abs(anguloErrorSigno);

        Vector3 offsetHorizontal = posicionAgente - ptActual.posicion;
        offsetHorizontal.y = 0.0f;
        float distLateral = offsetHorizontal.magnitude;

        float uApex = Mathf.Clamp(curva.distanciaApex / curva.longitudTotal, 0.30f, 0.78f);

        EvaluarColorPuntoCurvaSegunConduccion(
            in ptObjetivo,
            uApex,
            rapidez,
            distLateral,
            anguloErrorAbs,
            inputVertical,
            estaDrifteando,
            out float velSegura,
            out float severidad,
            out ZonaVelocidad zona,
            out Color colorZona
        );

        resultado.valido = true;
        resultado.enRangoCurva = true;
        resultado.esquivandoObstaculo = curva.tieneObstaculosEsquivados &&
                                        (Mathf.Abs(ptActual.desplazamientoEsquive) > 0.5f || Mathf.Abs(ptObjetivo.desplazamientoEsquive) > 0.5f);
        resultado.indiceCurva = indiceCurvaCache;
        resultado.indiceMasCercano = idxCercano;
        resultado.indiceObjetivo = idxObj;
        resultado.puntoMasCercano = ptActual.posicion;
        resultado.puntoObjetivo = ptObjetivo.posicion;
        resultado.tangenteActual = ptActual.tangente;
        resultado.tangenteObjetivo = ptObjetivo.tangente;
        resultado.distanciaLateral = distLateral;
        resultado.desplazamientoLateralSigno = Vector3.Dot(offsetHorizontal, ptActual.derecha);
        resultado.anguloErrorConduccion = anguloErrorAbs;
        resultado.anguloErrorSigno = anguloErrorSigno;
        resultado.velocidadOptima = velSegura;
        resultado.severidad = severidad;
        resultado.zona = zona;
        resultado.colorZona = colorZona;

        return resultado;
    }

    private void ActualizarProyeccionCurvaCercana()
    {
        if (mallaLinea == null || meshRendererLinea == null || objetivoVisualizacion == null)
        {
            OcultarLinea();
            return;
        }

        Vector3 posTanuki = objetivoVisualizacion.position;
        Vector3 velTanuki = rbObjetivo != null ? rbObjetivo.linearVelocity : objetivoVisualizacion.forward * 20.0f;
        float rapidez = velTanuki.magnitude;
        float inputV = lbcObjetivo != null ? lbcObjetivo.myVertical : 0.0f;
        bool drifteando = lbcObjetivo != null && lbcObjetivo.drifting;

        float rangoActivacion = Mathf.Max(2.0f, distanciaAntesDeCurva);

        bool enCurva = IntentarObtenerCurvaEnRango(
            posTanuki,
            rangoActivacion,
            ref cacheIndiceCurvaVisual,
            out TramoCurva curvaActiva,
            out int idxCercano,
            out float sTanuki
        );

        if (!enCurva || curvaActiva == null)
        {
            OcultarLinea();
            return;
        }

        List<PuntoTrazada> pts = curvaActiva.puntos;
        int total = pts.Count;

        PuntoTrazada ptActual = pts[idxCercano];
        Vector3 offsetLat = posTanuki - ptActual.posicion;
        offsetLat.y = 0.0f;
        float distLateral = offsetLat.magnitude;
        float desplazamientoSigno = Vector3.Dot(offsetLat, ptActual.derecha);

        Vector3 dirMovimiento = rapidez > 1.5f
            ? new Vector3(velTanuki.x, 0.0f, velTanuki.z).normalized
            : new Vector3(objetivoVisualizacion.forward.x, 0.0f, objetivoVisualizacion.forward.z).normalized;
        float anguloError = Vector3.Angle(dirMovimiento, ptActual.tangente);

        // Cuando el Tanuki se acerca al inicio de la linea pre-curva (sTanuki < 0), sInicioVisible es 0.0f,
        // lo que permite ver sobre la pista el inicio real de la linea 'distanciaAntesDeCurva' metros antes de la curva.
        float sInicioVisible = Mathf.Max(0.0f, sTanuki + distanciaMinimaVisibilidadCamara);
        float sFinVisible = Mathf.Min(curvaActiva.longitudTotal, sInicioVisible + Mathf.Max(curvaActiva.longitudTotal, distanciaTramoVisible));

        if (sFinVisible - sInicioVisible < 3.0f)
        {
            OcultarLinea();
            return;
        }

        // Factor de aparicion global cuando el Tanuki se acerca al inicio de la trazada pre-curva
        float alphaAproximacionGlobal = 1.0f;
        if (sTanuki < -1.0f)
        {
            alphaAproximacionGlobal = Mathf.SmoothStep(0.0f, 1.0f, 1.0f - ((-sTanuki - 1.0f) / Mathf.Max(2.0f, distanciaAnticipacionAparicion)));
        }

        float uApex = Mathf.Clamp(curvaActiva.distanciaApex / curvaActiva.longitudTotal, 0.30f, 0.78f);

        verticesMalla.Clear();
        coloresMalla.Clear();
        uvsMalla.Clear();
        triangulosMalla.Clear();
        puntosVisiblesActuales.Clear();
        coloresVisiblesActuales.Clear();

        float mitadAnchoExterior = Mathf.Max(0.15f, anchoLinea * 0.5f);
        float mitadAnchoNucleo = mitadAnchoExterior * 0.65f;
        int seccionesAgregadas = 0;

        for (int i = 0; i < total; i++)
        {
            PuntoTrazada pt = pts[i];
            float s = pt.distanciaAcumulada;

            if (s < sInicioVisible) continue;
            if (s > sFinVisible) break;

            float distanciaDesdeInicioVisible = s - sInicioVisible;

            // Si el punto esta esquivando un obstaculo, mantenerlo estrictamente en la ruta segura sin desplazarlo hacia el obstaculo
            float factorLibreDeEsquive = 1.0f - Mathf.Clamp01(Mathf.Abs(pt.desplazamientoEsquive) / 1.5f);
            float factorConvergenciaEntrada = Mathf.Exp(-distanciaDesdeInicioVisible / 9.0f) * 0.25f * factorLibreDeEsquive;
            float offsetCarril = Mathf.Clamp(desplazamientoSigno, -3.5f, 3.5f) * factorConvergenciaEntrada;
            Vector3 posProyectada = pt.posicion + pt.derecha * offsetCarril;

            EvaluarColorPuntoCurvaSegunConduccion(
                in pt,
                uApex,
                rapidez,
                distLateral,
                anguloError,
                inputV,
                drifteando,
                out _,
                out _,
                out _,
                out Color colorBase
            );

            puntosVisiblesActuales.Add(posProyectada);
            coloresVisiblesActuales.Add(colorBase);

            float alpha = alphaAproximacionGlobal;
            if (distanciaDesdeInicioVisible < distanciaFadeEntrada)
            {
                alpha *= Mathf.SmoothStep(0.0f, 1.0f, distanciaDesdeInicioVisible / Mathf.Max(0.1f, distanciaFadeEntrada));
            }
            else if (s > sFinVisible - distanciaFadeSalida)
            {
                alpha *= Mathf.SmoothStep(0.0f, 1.0f, (sFinVisible - s) / Mathf.Max(0.1f, distanciaFadeSalida));
            }

            if (estiloSegmentadoForza)
            {
                float pulso = 0.78f + 0.22f * Mathf.Sin(s * (Mathf.PI * 2.0f / 2.2f));
                alpha *= pulso;
            }

            Color colorNucleo = colorBase;
            colorNucleo.a *= alpha;

            Color colorBorde = colorBase;
            colorBorde.a *= alpha * 0.25f;

            Vector3 der = pt.derecha;
            verticesMalla.Add(posProyectada - der * mitadAnchoExterior);
            verticesMalla.Add(posProyectada - der * mitadAnchoNucleo);
            verticesMalla.Add(posProyectada + der * mitadAnchoNucleo);
            verticesMalla.Add(posProyectada + der * mitadAnchoExterior);

            coloresMalla.Add(colorBorde);
            coloresMalla.Add(colorNucleo);
            coloresMalla.Add(colorNucleo);
            coloresMalla.Add(colorBorde);

            float vCoord = s * 0.25f;
            uvsMalla.Add(new Vector2(0.0f, vCoord));
            uvsMalla.Add(new Vector2(0.25f, vCoord));
            uvsMalla.Add(new Vector2(0.75f, vCoord));
            uvsMalla.Add(new Vector2(1.0f, vCoord));

            if (seccionesAgregadas > 0)
            {
                int baseAnt = (seccionesAgregadas - 1) * 4;
                int baseAct = seccionesAgregadas * 4;

                for (int franja = 0; franja < 3; franja++)
                {
                    int i0 = baseAnt + franja;
                    int i1 = baseAnt + franja + 1;
                    int i2 = baseAct + franja;
                    int i3 = baseAct + franja + 1;

                    triangulosMalla.Add(i0);
                    triangulosMalla.Add(i2);
                    triangulosMalla.Add(i1);

                    triangulosMalla.Add(i1);
                    triangulosMalla.Add(i2);
                    triangulosMalla.Add(i3);
                }
            }

            seccionesAgregadas++;
        }

        if (seccionesAgregadas < 2)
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
        if (!mostrarLinea || puntosVisiblesActuales == null || puntosVisiblesActuales.Count < 2) return;

        for (int i = 0; i < puntosVisiblesActuales.Count - 1; i++)
        {
            Color c = (i < coloresVisiblesActuales.Count) ? coloresVisiblesActuales[i] : Color.green;
            c.a = 1.0f;
            Gizmos.color = c;
            Gizmos.DrawLine(puntosVisiblesActuales[i], puntosVisiblesActuales[i + 1]);
        }
    }
}
