using System.Collections.Generic;
using UnityEngine;
using Unity.InferenceEngine;
using Unity.MLAgents.Policies;

/// <summary>
/// Linea guia basada en la trayectoria REAL del Tanuki entrenado (modelo TanukiBien).
///
/// Va en el mismo GameObject que el Tanuki (TanukiAgent + LongBoardControls).
///
/// Modo GRABAR:
///   - Pone al Tanuki en Inference Only con el modelo TanukiBien y graba su recorrido
///     (posicion, velocidad, acelerador, freno y drift) desde que inicia el episodio.
///   - Cuando el Tanuki cruza la meta, guarda la vuelta en Assets/Resources/TrayectoriaTanukiBien.json
///     (solo si es mas rapida que la guardada, si 'soloGuardarSiEsMejor' esta activo).
///   - Si choca, se cae o se atasca, esa vuelta se descarta.
///
/// Modo MOSTRAR:
///   - Carga la trayectoria grabada y dibuja sobre la pista el tramo que tiene enfrente el jugador.
///   - Solo se ve en las curvas (por defecto desde 10 m antes hasta la salida de la curva).
///   - Colores segun lo que hizo el TanukiBien en ese punto (con unos metros de aviso antes):
///       Verde = ir normal, Amarillo = frenar, Rojo = derrapar (acelerar derrapando).
///   - Oculta la linea generica (TrazadaLinea) sin modificarla.
/// </summary>
public class TrayectoriaTanuki : MonoBehaviour
{
    public enum Modo { Mostrar, Grabar }

    [System.Serializable]
    public struct Muestra
    {
        public Vector3 suelo;      // punto sobre la pista debajo del Tanuki
        public Vector3 normal;     // normal de la pista en ese punto
        public float tiempo;       // segundos desde el inicio de la vuelta
        public float velocidad;    // m/s
        public float acelerador;   // -1 (freno) .. 1 (acelera)
        public bool drift;
    }

    [System.Serializable]
    public class DatosTrayectoria
    {
        public string modelo;
        public float tiempoVuelta;
        public string fecha;
        public List<Muestra> muestras = new List<Muestra>();
    }

    [Header("Modo")]
    public Modo modo = Modo.Mostrar;
    [Tooltip("Nombre del archivo en Assets/Resources (sin .json)")]
    public string nombreArchivo = "TrayectoriaTanukiBien";

    [Header("Grabacion")]
    [Tooltip("Modelo entrenado que maneja al Tanuki mientras se graba. Si esta vacio se carga Resources/TanukiBien.")]
    public ModelAsset modeloTanuki;
    [Tooltip("Cada cuantos metros se guarda un punto")]
    public float metrosEntreMuestras = 0.5f;
    [Tooltip("Solo sobrescribe el archivo si la nueva vuelta es mas rapida")]
    public bool soloGuardarSiEsMejor = true;
    [Tooltip("Capa del trigger de la meta")]
    public string capaMeta = "end";

    [Header("Tanukis en escena")]
    [Tooltip("Desactiva todos los Tanukis de entrenamiento menos el que sigue la camara (GameManager)")]
    public bool soloTanukiDeCamara = true;

    [Header("Mostrar solo en Curvas")]
    public bool soloEnCurvas = true;
    [Tooltip("Metros antes de la curva donde empieza a verse la linea")]
    public float metrosAntesDeCurva = 10.0f;
    [Tooltip("Metros despues de la curva donde deja de verse la linea (0 = se apaga al salir de la curva)")]
    public float metrosDespuesDeCurva = 0.0f;
    [Tooltip("Que tanto tiene que girar la trayectoria para contar como curva (grados por metro). Mas bajo = detecta curvas mas suaves")]
    public float gradosPorMetroCurva = 0.8f;
    [Tooltip("Si entre dos curvas la linea se apagaria menos de estos metros, se queda prendida")]
    public float metrosMinimosSinLinea = 15.0f;
    [Tooltip("Metros de desvanecido al aparecer/desaparecer en cada curva")]
    public float metrosFadeCurva = 3.0f;

    [Header("Visualizacion")]
    public bool ocultarLineaGenerica = true;
    public float metrosVisiblesAdelante = 70.0f;
    public float metrosOcultosAdelante = 2.0f;
    public float anchoLinea = 0.95f;
    public float alturaSobrePista = 0.14f;
    public float metrosFadeEntrada = 3.0f;
    public float metrosFadeSalida = 12.0f;
    [Header("Acciones (lo que hizo el TanukiBien)")]
    [Tooltip("Acelerador del Tanuki por debajo de esto = estaba frenando")]
    public float umbralFreno = -0.2f;
    [Tooltip("Metros ANTES de donde freno el Tanuki en que ya se pinta de amarillo (tiempo para reaccionar)")]
    public float metrosAvisoFreno = 8.0f;
    [Tooltip("Metros ANTES de donde empezo a derrapar en que ya se pinta de rojo")]
    public float metrosAvisoDerrape = 5.0f;
    [Tooltip("Tramos de una accion mas cortos que esto se ignoran (evita parpadeos de color)")]
    public float metrosMinimosAccion = 3.0f;
    [Tooltip("Ir normal")]
    public Color colorVerdeNormal = new Color(0.05f, 0.96f, 0.28f, 0.94f);
    [Tooltip("Frenar")]
    public Color colorAmarilloFrenar = new Color(1.00f, 0.88f, 0.05f, 0.96f);
    [Tooltip("Derrapar (acelerar derrapando)")]
    public Color colorRojoDerrapar = new Color(1.00f, 0.14f, 0.12f, 0.98f);

    [Header("Debug (solo lectura)")]
    public float mejorTiempoGuardado = -1.0f;
    public float ultimaVueltaGrabada = -1.0f;
    public int vueltasCompletadas = 0;
    public int puntosCargados = 0;

    // ---- Componentes del Tanuki ----
    private Rigidbody rb;
    private LongBoardControls lbc;
    private TanukiAgent agente;
    private int capaMetaIndex = -1;
    private int mascaraSuelo;

    // ---- Grabacion ----
    private readonly List<Muestra> grabando = new List<Muestra>(4096);
    private float timerVuelta = 0.0f;
    private int ultimoStepCount = 0;
    private Vector3 ultimaPosicion;
    private Vector3 ultimaPosMuestra;

    // ---- Visualizacion ----
    private DatosTrayectoria datos;
    private float[] distAcumulada;
    private Color[] colorPunto;
    private float[] alphaZona;
    private Accion[] accionPunto;

    public enum Accion { Normal = 0, Derrapar = 1, Frenar = 2 }
    private int indiceActual = 0;
    private GameObject objMalla;
    private MeshRenderer meshRenderer;
    private Mesh malla;
    private Material material;
    private readonly List<Vector3> vertices = new List<Vector3>(1024);
    private readonly List<Color> colores = new List<Color>(1024);
    private readonly List<int> triangulos = new List<int>(3072);

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        lbc = GetComponent<LongBoardControls>();
        agente = GetComponent<TanukiAgent>();
        if (rb == null && lbc != null) rb = lbc.rb;

        capaMetaIndex = LayerMask.NameToLayer(capaMeta);
        mascaraSuelo = ~0;
        int capaAgente = LayerMask.NameToLayer("Agente");
        if (capaAgente != -1) mascaraSuelo &= ~(1 << capaAgente);
        mascaraSuelo &= ~(1 << gameObject.layer);
    }

    private void Start()
    {
        // Si mlagents-learn esta conectado se esta entrenando: no se apaga ningun Tanuki.
        bool entrenando = Unity.MLAgents.Academy.Instance.IsCommunicatorOn;
        bool unSoloTanuki = soloTanukiDeCamara && !entrenando;

        if (unSoloTanuki && !EsTanukiDeCamara())
        {
            // Este Tanuki es solo para entrenar en paralelo: se apaga para que en juego quede uno solo.
            gameObject.SetActive(false);
            return;
        }
        if (unSoloTanuki)
        {
            DesactivarOtrosTanukis();
        }

        if (modo == Modo.Grabar)
        {
            PrepararGrabacion();
        }
        else
        {
            CargarTrayectoria();
            CrearMalla();
        }
    }

    // =====================================================================
    //                         UN SOLO TANUKI EN JUEGO
    // =====================================================================

    private Transform TanukiDeCamara()
    {
        if (GameManager.Instance != null && GameManager.Instance.longBoardCTRL != null)
            return GameManager.Instance.longBoardCTRL.transform;
        if (TrazadaLinea.Instance != null && TrazadaLinea.Instance.objetivoVisualizacion != null)
            return TrazadaLinea.Instance.objetivoVisualizacion;
        return null;
    }

    private bool EsTanukiDeCamara()
    {
        Transform t = TanukiDeCamara();
        // Si no se sabe cual sigue la camara, no se apaga nada.
        return t == null || t == transform || t.IsChildOf(transform) || transform.IsChildOf(t);
    }

    private void DesactivarOtrosTanukis()
    {
        TanukiAgent[] agentes = FindObjectsByType<TanukiAgent>(FindObjectsSortMode.None);
        int apagados = 0;
        for (int i = 0; i < agentes.Length; i++)
        {
            if (agentes[i] == null || agentes[i].gameObject == gameObject) continue;
            if (!agentes[i].gameObject.activeSelf) continue;
            agentes[i].gameObject.SetActive(false);
            apagados++;
        }
        if (apagados > 0)
        {
            Debug.Log("TrayectoriaTanuki: se desactivaron " + apagados + " Tanukis de entrenamiento; queda solo el de la camara.");
        }
    }

    // =====================================================================
    //                              GRABACION
    // =====================================================================

    private void PrepararGrabacion()
    {
        DatosTrayectoria guardada = LeerArchivo();
        mejorTiempoGuardado = guardada != null ? guardada.tiempoVuelta : -1.0f;

        if (modeloTanuki == null)
        {
            modeloTanuki = Resources.Load<ModelAsset>("TanukiBien");
        }

        BehaviorParameters bp = GetComponent<BehaviorParameters>();
        if (agente != null && bp != null && modeloTanuki != null)
        {
            bp.BehaviorType = BehaviorType.InferenceOnly;
            agente.SetModel(bp.BehaviorName, modeloTanuki);
            Debug.Log("TrayectoriaTanuki: grabando con el modelo '" + modeloTanuki.name + "'.");
        }
        else
        {
            Debug.LogWarning("TrayectoriaTanuki: no encontre el modelo TanukiBien o el BehaviorParameters; se graba con lo que tenga asignado el Tanuki.");
        }

        if (capaMetaIndex == -1)
        {
            Debug.LogWarning("TrayectoriaTanuki: no existe la capa '" + capaMeta + "', no se va a detectar la meta.");
        }

        ReiniciarGrabacion();
    }

    private void ReiniciarGrabacion()
    {
        grabando.Clear();
        timerVuelta = 0.0f;
        ultimaPosicion = transform.position;
        ultimaPosMuestra = transform.position;
        AgregarMuestra();
    }

    private void FixedUpdate()
    {
        if (modo != Modo.Grabar) return;

        // Detecta reinicio de episodio (choque, caida, atasco o meta): el StepCount vuelve a 0
        // o el Tanuki se teletransporta al inicio.
        bool reinicio = false;
        if (agente != null)
        {
            if (agente.StepCount < ultimoStepCount) reinicio = true;
            ultimoStepCount = agente.StepCount;
        }
        if ((transform.position - ultimaPosicion).sqrMagnitude > 15.0f * 15.0f) reinicio = true;
        ultimaPosicion = transform.position;

        if (reinicio)
        {
            ReiniciarGrabacion();
            return;
        }

        timerVuelta += Time.fixedDeltaTime;

        if ((transform.position - ultimaPosMuestra).sqrMagnitude >= metrosEntreMuestras * metrosEntreMuestras)
        {
            AgregarMuestra();
        }
    }

    private void AgregarMuestra()
    {
        Vector3 pos = transform.position;
        Vector3 suelo = pos;
        Vector3 normal = Vector3.up;
        RaycastHit[] hits = Physics.RaycastAll(pos + Vector3.up * 1.5f, Vector3.down, 6.0f, mascaraSuelo, QueryTriggerInteraction.Ignore);
        float mejor = float.MaxValue;
        for (int i = 0; i < hits.Length; i++)
        {
            // Ignora los colliders del propio Tanuki
            if (hits[i].collider.transform.IsChildOf(transform)) continue;
            if (hits[i].distance < mejor)
            {
                mejor = hits[i].distance;
                suelo = hits[i].point;
                normal = hits[i].normal;
            }
        }

        Muestra m = new Muestra
        {
            suelo = suelo,
            normal = normal,
            tiempo = timerVuelta,
            velocidad = rb != null ? new Vector3(rb.linearVelocity.x, 0.0f, rb.linearVelocity.z).magnitude : 0.0f,
            acelerador = lbc != null ? lbc.myVertical : 1.0f,
            drift = lbc != null && (lbc.drifting || lbc.myDrift)
        };
        grabando.Add(m);
        ultimaPosMuestra = pos;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (modo != Modo.Grabar || capaMetaIndex == -1) return;
        if (other.gameObject.layer != capaMetaIndex) return;
        if (grabando.Count < 20) return; // evita guardar si recien inicio

        // No se agrega muestra aqui: TanukiAgent puede haber reiniciado el episodio (y movido al Tanuki
        // al inicio) antes de que llegue este evento.
        float tiempo = timerVuelta;
        vueltasCompletadas++;
        ultimaVueltaGrabada = tiempo;

        if (soloGuardarSiEsMejor && mejorTiempoGuardado > 0.0f && tiempo >= mejorTiempoGuardado)
        {
            Debug.Log("TrayectoriaTanuki: vuelta de " + tiempo.ToString("F2") + " s, no mejora la guardada (" + mejorTiempoGuardado.ToString("F2") + " s).");
        }
        else
        {
            GuardarArchivo(tiempo);
            mejorTiempoGuardado = tiempo;
        }

        ReiniciarGrabacion();
        ultimoStepCount = 0;
    }

    private void GuardarArchivo(float tiempo)
    {
#if UNITY_EDITOR
        DatosTrayectoria d = new DatosTrayectoria
        {
            modelo = modeloTanuki != null ? modeloTanuki.name : "desconocido",
            tiempoVuelta = tiempo,
            fecha = System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            muestras = new List<Muestra>(grabando)
        };

        string carpeta = System.IO.Path.Combine(Application.dataPath, "Resources");
        System.IO.Directory.CreateDirectory(carpeta);
        string ruta = System.IO.Path.Combine(carpeta, nombreArchivo + ".json");
        System.IO.File.WriteAllText(ruta, JsonUtility.ToJson(d));
        UnityEditor.AssetDatabase.Refresh();
        Debug.Log("TrayectoriaTanuki: guardada vuelta de " + tiempo.ToString("F2") + " s (" + grabando.Count + " puntos) en " + ruta);
#else
        Debug.LogWarning("TrayectoriaTanuki: la grabacion solo se guarda dentro del Editor de Unity.");
#endif
    }

    private DatosTrayectoria LeerArchivo()
    {
#if UNITY_EDITOR
        string ruta = System.IO.Path.Combine(Application.dataPath, "Resources", nombreArchivo + ".json");
        if (System.IO.File.Exists(ruta))
        {
            return JsonUtility.FromJson<DatosTrayectoria>(System.IO.File.ReadAllText(ruta));
        }
        return null;
#else
        TextAsset ta = Resources.Load<TextAsset>(nombreArchivo);
        return ta != null ? JsonUtility.FromJson<DatosTrayectoria>(ta.text) : null;
#endif
    }

    // =====================================================================
    //                            VISUALIZACION
    // =====================================================================

    private void CargarTrayectoria()
    {
        datos = LeerArchivo();
        if (datos == null || datos.muestras == null || datos.muestras.Count < 2)
        {
            Debug.LogWarning("TrayectoriaTanuki: no hay trayectoria grabada en Resources/" + nombreArchivo + ".json. Primero usa el modo Grabar.");
            datos = null;
            puntosCargados = 0;
            return;
        }

        int n = datos.muestras.Count;
        puntosCargados = n;
        mejorTiempoGuardado = datos.tiempoVuelta;

        distAcumulada = new float[n];
        for (int i = 1; i < n; i++)
        {
            distAcumulada[i] = distAcumulada[i - 1] + Vector3.Distance(datos.muestras[i - 1].suelo, datos.muestras[i].suelo);
        }

        CalcularAcciones();

        // Suaviza la transicion de colores
        Color[] suave = new Color[n];
        for (int i = 0; i < n; i++)
        {
            Color c = Color.clear;
            int cuenta = 0;
            for (int k = Mathf.Max(0, i - 1); k <= Mathf.Min(n - 1, i + 1); k++)
            {
                c += colorPunto[k];
                cuenta++;
            }
            suave[i] = c / cuenta;
        }
        colorPunto = suave;

        CalcularZonasDeCurva();

        Debug.Log("TrayectoriaTanuki: cargada trayectoria del modelo '" + datos.modelo + "' (" + datos.tiempoVuelta.ToString("F2") + " s, " + n + " puntos).");
    }

    // Marca que puntos de la trayectoria se ven: los que estan en curva, 'metrosAntesDeCurva' antes
    // y 'metrosDespuesDeCurva' despues. La curva se detecta por cuanto gira la trayectoria del Tanuki.
    private void CalcularZonasDeCurva()
    {
        List<Muestra> ms = datos.muestras;
        int n = ms.Count;
        alphaZona = new float[n];

        if (!soloEnCurvas)
        {
            for (int i = 0; i < n; i++) alphaZona[i] = 1.0f;
            return;
        }

        // 1) Puntos en curva: giro del rumbo entre 6 m atras y 6 m adelante
        const float ventana = 6.0f;
        bool[] enCurva = new bool[n];
        int atras = 0, adelante = 0;
        for (int i = 0; i < n; i++)
        {
            while (atras < i && distAcumulada[i] - distAcumulada[atras] > ventana) atras++;
            if (adelante < i) adelante = i;
            while (adelante < n - 1 && distAcumulada[adelante] - distAcumulada[i] < ventana) adelante++;

            Vector3 dirA = ms[i].suelo - ms[atras].suelo;
            Vector3 dirB = ms[adelante].suelo - ms[i].suelo;
            dirA.y = 0.0f; dirB.y = 0.0f;
            float largo = distAcumulada[adelante] - distAcumulada[atras];
            if (dirA.sqrMagnitude < 0.25f || dirB.sqrMagnitude < 0.25f || largo < 1.0f) continue;

            float grados = Vector3.Angle(dirA, dirB);
            enCurva[i] = grados / largo >= gradosPorMetroCurva;
        }

        // 2) Visible si hay un punto en curva dentro de [d - despues, d + antes]
        bool[] visible = new bool[n];
        int ultimoCurva = -1; // ultimo punto en curva hacia atras
        for (int i = 0; i < n; i++)
        {
            if (enCurva[i]) ultimoCurva = i;
            if (ultimoCurva >= 0 && distAcumulada[i] - distAcumulada[ultimoCurva] <= metrosDespuesDeCurva) visible[i] = true;
        }
        int siguienteCurva = -1; // siguiente punto en curva hacia adelante
        for (int i = n - 1; i >= 0; i--)
        {
            if (enCurva[i]) siguienteCurva = i;
            if (siguienteCurva >= 0 && distAcumulada[siguienteCurva] - distAcumulada[i] <= metrosAntesDeCurva) visible[i] = true;
        }

        // 2b) Rellena huecos cortos entre dos curvas seguidas, para que la linea no parpadee
        int finVisible = -1;
        for (int i = 0; i < n; i++)
        {
            if (!visible[i]) continue;
            if (finVisible >= 0 && i - finVisible > 1 &&
                distAcumulada[i] - distAcumulada[finVisible] <= metrosMinimosSinLinea)
            {
                for (int k = finVisible + 1; k < i; k++) visible[k] = true;
            }
            finVisible = i;
        }

        // 3) Desvanecido en las orillas de cada tramo visible
        float[] desdeInicio = new float[n];
        float[] hastaFin = new float[n];
        for (int i = 0; i < n; i++)
        {
            if (!visible[i]) { desdeInicio[i] = 0.0f; continue; }
            desdeInicio[i] = (i > 0 && visible[i - 1]) ? desdeInicio[i - 1] + (distAcumulada[i] - distAcumulada[i - 1]) : 0.0f;
        }
        for (int i = n - 1; i >= 0; i--)
        {
            if (!visible[i]) { hastaFin[i] = 0.0f; continue; }
            hastaFin[i] = (i < n - 1 && visible[i + 1]) ? hastaFin[i + 1] + (distAcumulada[i + 1] - distAcumulada[i]) : 0.0f;
        }
        int tramos = 0;
        for (int i = 0; i < n; i++)
        {
            if (!visible[i]) { alphaZona[i] = 0.0f; continue; }
            if (i == 0 || !visible[i - 1]) tramos++;
            float borde = Mathf.Min(desdeInicio[i], hastaFin[i]);
            alphaZona[i] = metrosFadeCurva > 0.01f ? Mathf.Clamp01(borde / metrosFadeCurva) : 1.0f;
        }
        Debug.Log("TrayectoriaTanuki: " + tramos + " tramos de curva con linea visible.");
    }

    // Que hizo el TanukiBien en cada punto: Frenar (amarillo) > Derrapar (rojo) > Normal (verde).
    // El freno y el derrape se adelantan unos metros para que el jugador alcance a reaccionar.
    private void CalcularAcciones()
    {
        List<Muestra> ms = datos.muestras;
        int n = ms.Count;
        Accion[] cruda = new Accion[n];
        for (int i = 0; i < n; i++)
        {
            if (ms[i].acelerador <= umbralFreno) cruda[i] = Accion.Frenar;
            else if (ms[i].drift) cruda[i] = Accion.Derrapar;
            else cruda[i] = Accion.Normal;
        }

        // Quita tramos muy cortos (menos de 'metrosMinimosAccion'), salvo los de freno
        int inicio = 0;
        for (int i = 1; i <= n; i++)
        {
            if (i < n && cruda[i] == cruda[inicio]) continue;
            int fin = i - 1;
            bool corto = distAcumulada[fin] - distAcumulada[inicio] < metrosMinimosAccion;
            if (corto && cruda[inicio] != Accion.Frenar && inicio > 0)
            {
                Accion anterior = cruda[inicio - 1];
                for (int k = inicio; k <= fin; k++) cruda[k] = anterior;
            }
            inicio = i;
        }

        // Aviso anticipado: si unos metros adelante el Tanuki freno o empezo a derrapar, se pinta desde antes
        accionPunto = new Accion[n];
        int adelante = 0;
        for (int i = 0; i < n; i++)
        {
            Accion a = cruda[i];
            if (adelante < i) adelante = i;
            float aviso = Mathf.Max(metrosAvisoFreno, metrosAvisoDerrape);
            while (adelante < n - 1 && distAcumulada[adelante + 1] - distAcumulada[i] <= aviso) adelante++;
            for (int k = i + 1; k <= adelante; k++)
            {
                float d = distAcumulada[k] - distAcumulada[i];
                if (cruda[k] == Accion.Frenar && d <= metrosAvisoFreno) { a = Accion.Frenar; break; }
                if (cruda[k] == Accion.Derrapar && a < Accion.Derrapar && d <= metrosAvisoDerrape) a = Accion.Derrapar;
            }
            accionPunto[i] = a;
        }

        colorPunto = new Color[n];
        for (int i = 0; i < n; i++) colorPunto[i] = ColorDeAccion(accionPunto[i]);
    }

    private Color ColorDeAccion(Accion a)
    {
        switch (a)
        {
            case Accion.Frenar: return colorAmarilloFrenar;
            case Accion.Derrapar: return colorRojoDerrapar;
            default: return colorVerdeNormal;
        }
    }

    private void CrearMalla()
    {
        if (datos == null) return;

        objMalla = new GameObject("LineaGuiaTanukiEntrenado");
        objMalla.layer = LayerMask.NameToLayer("Ignore Raycast") != -1 ? LayerMask.NameToLayer("Ignore Raycast") : 2;

        MeshFilter mf = objMalla.AddComponent<MeshFilter>();
        meshRenderer = objMalla.AddComponent<MeshRenderer>();
        malla = new Mesh { name = "MallaLineaGuiaTanuki" };
        malla.MarkDynamic();
        mf.sharedMesh = malla;

        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null) shader = Shader.Find("Unlit/Color");
        material = new Material(shader) { name = "MaterialLineaGuiaTanuki" };
        meshRenderer.sharedMaterial = material;
        meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        meshRenderer.receiveShadows = false;
        meshRenderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        meshRenderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
    }

    private void Update()
    {
        // Se hace en Update (antes del LateUpdate de TrazadaLinea) porque RoadGenerator la vuelve a activar
        // cada vez que genera un segmento.
        if (modo == Modo.Mostrar && ocultarLineaGenerica && datos != null && TrazadaLinea.Instance != null)
        {
            TrazadaLinea.Instance.mostrarLinea = false;
        }
    }

    private void LateUpdate()
    {
        if (modo != Modo.Mostrar || datos == null || malla == null) return;

        ActualizarIndiceActual();
        ConstruirMallaVisible();
    }

    private void ActualizarIndiceActual()
    {
        List<Muestra> ms = datos.muestras;
        int n = ms.Count;
        Vector3 pos = transform.position;

        // Busqueda local cerca del ultimo indice (rapida)
        int desde = Mathf.Max(0, indiceActual - 20);
        int hasta = Mathf.Min(n - 1, indiceActual + 200);
        int mejor = indiceActual;
        float mejorDist = float.MaxValue;
        for (int i = desde; i <= hasta; i++)
        {
            float d = (ms[i].suelo - pos).sqrMagnitude;
            if (d < mejorDist) { mejorDist = d; mejor = i; }
        }

        // Si quedo lejos (reinicio o se salto la pista) busca en toda la trayectoria
        if (mejorDist > 15.0f * 15.0f)
        {
            for (int i = 0; i < n; i++)
            {
                float d = (ms[i].suelo - pos).sqrMagnitude;
                if (d < mejorDist) { mejorDist = d; mejor = i; }
            }
        }
        indiceActual = mejor;
    }

    private void ConstruirMallaVisible()
    {
        List<Muestra> ms = datos.muestras;
        int n = ms.Count;

        float dInicio = distAcumulada[indiceActual] + metrosOcultosAdelante;
        float dFin = dInicio + metrosVisiblesAdelante;

        vertices.Clear();
        colores.Clear();
        triangulos.Clear();

        float medio = anchoLinea * 0.5f;
        bool conectarConAnterior = false;
        for (int i = indiceActual; i < n; i++)
        {
            float d = distAcumulada[i];
            if (d < dInicio) continue;
            if (d > dFin) break;

            // Fuera de curva: no se dibuja y se corta la cinta para no unir una curva con la siguiente
            if (alphaZona != null && alphaZona[i] <= 0.0f)
            {
                conectarConAnterior = false;
                continue;
            }

            Vector3 prev = ms[Mathf.Max(0, i - 1)].suelo;
            Vector3 next = ms[Mathf.Min(n - 1, i + 1)].suelo;
            Vector3 normal = ms[i].normal.sqrMagnitude > 0.01f ? ms[i].normal.normalized : Vector3.up;
            Vector3 tangente = Vector3.ProjectOnPlane(next - prev, normal);
            if (tangente.sqrMagnitude < 1e-6f) continue;
            tangente.Normalize();
            Vector3 derecha = Vector3.Cross(normal, tangente).normalized;

            Vector3 centro = ms[i].suelo + normal * alturaSobrePista;

            float alpha = 1.0f;
            if (metrosFadeEntrada > 0.01f) alpha *= Mathf.Clamp01((d - dInicio) / metrosFadeEntrada);
            if (metrosFadeSalida > 0.01f) alpha *= Mathf.Clamp01((dFin - d) / metrosFadeSalida);
            if (alphaZona != null) alpha *= alphaZona[i];

            Color c = colorPunto[i];
            c.a *= alpha;

            int baseIdx = vertices.Count;
            vertices.Add(centro - derecha * medio);
            vertices.Add(centro + derecha * medio);
            colores.Add(c);
            colores.Add(c);

            if (conectarConAnterior && baseIdx >= 2)
            {
                triangulos.Add(baseIdx - 2); triangulos.Add(baseIdx); triangulos.Add(baseIdx - 1);
                triangulos.Add(baseIdx - 1); triangulos.Add(baseIdx); triangulos.Add(baseIdx + 1);
            }
            conectarConAnterior = true;
        }

        malla.Clear();
        if (vertices.Count < 4)
        {
            meshRenderer.enabled = false;
            return;
        }
        malla.SetVertices(vertices);
        malla.SetColors(colores);
        malla.SetTriangles(triangulos, 0);
        malla.RecalculateBounds();
        meshRenderer.enabled = true;
    }

    private void OnDestroy()
    {
        if (objMalla != null) Destroy(objMalla);
        if (malla != null) Destroy(malla);
        if (material != null) Destroy(material);
    }

    private void OnDrawGizmosSelected()
    {
        if (datos == null || datos.muestras == null) return;
        Gizmos.color = Color.cyan;
        for (int i = 1; i < datos.muestras.Count; i++)
        {
            Gizmos.DrawLine(datos.muestras[i - 1].suelo, datos.muestras[i].suelo);
        }
    }
}
