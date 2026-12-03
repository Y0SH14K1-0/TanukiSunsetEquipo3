using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

// Registro comparativo independiente del metodo de trazada (sistema A geometrico o B Tanuki03).
// Solo observa al personaje: no calcula ni modifica ninguna trayectoria.
public class RegistroComparativa : MonoBehaviour
{
    public enum Sistema { A_Geometrica, B_Tanuki03 }

    [Header("Identificacion")]
    public Sistema sistema = Sistema.A_Geometrica;
    public int numeroCorrida = 1;

    [Header("Cronometro manual (teclas)")]
    public KeyCode teclaIniciar = KeyCode.F5;
    public KeyCode teclaDetener = KeyCode.F6;
    public KeyCode teclaReiniciar = KeyCode.F4;

    [Header("Registro")]
    [Tooltip("Cada cuantos segundos de simulacion se guarda una muestra.")]
    public float intervaloMuestreo = 0.1f;
    [Tooltip("Tiempo real maximo de una corrida antes de cortarla.")]
    public float tiempoMaximoCorrida = 180.0f;
    public bool dibujarTrayectoria = true;
    public Color colorTrayectoria = Color.cyan;
    [Tooltip("Carpeta dentro de persistentDataPath donde se guardan los CSV.")]
    public string carpetaSalida = "Comparativa";

    private Rigidbody rb;
    private LongBoardControls lbc;
    private TanukiAgent agente;
    private Vector3 posInicial;
    private Quaternion rotInicial;
    private float tiempoInicioEscena;
    private int capaObstaculo;
    private int capaMeta;

    private bool corriendo;
    private float tiempoRealInicio;
    private float tiempoSimulado;
    private float proximaMuestra;
    private float tiempoEnAire;
    private float distancia;
    private float sumaDesvio;
    private int muestrasDesvio;
    private float desvioMaximo;
    private int colisiones;
    private int caidasPropias;
    private int metasPropias;
    private int caidasInicio;
    private int metasInicio;
    private float tiempoPruebaReal;
    private float tiempoPruebaSimulado;
    private string motivoFin = "";
    private bool completo;
    private bool contactoObstaculo;
    private readonly List<Vector3> trayectoria = new List<Vector3>(2048);
    private readonly List<string> filasMuestras = new List<string>(2048);
    private Transform[] waypoints = new Transform[0];
    private float proximoRefresco;
    private LineRenderer linea;
    private string mensaje = "COMPARATIVA: F4 reinicia - F5 INICIA cronometro - F6 DETIENE";

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        lbc = GetComponent<LongBoardControls>();
        agente = GetComponent<TanukiAgent>();
        capaObstaculo = LayerMask.NameToLayer("Obstacle");
        capaMeta = LayerMask.NameToLayer("end");
        tiempoInicioEscena = Time.realtimeSinceStartup;
        posInicial = transform.position;
        rotInicial = transform.rotation;

        if (dibujarTrayectoria)
        {
            GameObject go = new GameObject("TrayectoriaRegistrada");
            go.transform.SetParent(null);
            linea = go.AddComponent<LineRenderer>();
            linea.startWidth = 0.18f;
            linea.endWidth = 0.18f;
            linea.material = new Material(Shader.Find("Sprites/Default"));
            linea.startColor = colorTrayectoria;
            linea.endColor = colorTrayectoria;
            linea.positionCount = 0;
        }
    }

    private void Update()
    {
        if (Input.GetKeyDown(teclaIniciar) && !corriendo) IniciarPrueba();
        if (Input.GetKeyDown(teclaDetener) && corriendo) TerminarPrueba("manual");
        if (Input.GetKeyDown(teclaReiniciar)) Reiniciar();
    }

    private void IniciarPrueba()
    {
        corriendo = true;
        tiempoRealInicio = Time.realtimeSinceStartup;
        tiempoSimulado = 0.0f;
        proximaMuestra = 0.0f;
        tiempoEnAire = 0.0f;
        distancia = 0.0f;
        sumaDesvio = 0.0f;
        muestrasDesvio = 0;
        desvioMaximo = 0.0f;
        colisiones = 0;
        contactoObstaculo = false;
        caidasInicio = agente != null ? agente.contadorCaidas : 0;
        metasInicio = agente != null ? agente.contadorMetas : 0;
        caidasPropias = 0;
        metasPropias = 0;
        motivoFin = "";
        completo = false;
        trayectoria.Clear();
        filasMuestras.Clear();
        if (linea != null) linea.positionCount = 0;
        RefrescarWaypoints();
        mensaje = "CRONOMETRO EN CURSO - F6 detiene";
    }

    private void FixedUpdate()
    {
        if (!corriendo) return;

        float dt = Time.fixedDeltaTime;
        tiempoSimulado += dt;
        distancia += rb.linearVelocity.magnitude * dt;

        if (Time.realtimeSinceStartup - proximoRefresco > 1.0f) RefrescarWaypoints();

        if (tiempoSimulado >= proximaMuestra)
        {
            proximaMuestra += intervaloMuestreo;
            Muestrear();
        }

        // Caida: si el agente esta activo usa su contador (es el que reinicia el episodio); si no, el propio.
        if (!lbc.grounded) tiempoEnAire += dt; else tiempoEnAire = 0.0f;
        bool cayo = tiempoEnAire > 0.25f;
        if (agente != null && agente.enabled)
        {
            if (agente.contadorCaidas > caidasInicio) cayo = true;
        }
        if (cayo)
        {
            caidasPropias++;
            TerminarPrueba("caida");
            return;
        }

        if (agente != null && agente.enabled && agente.contadorMetas > metasInicio)
        {
            TerminarPrueba("meta");
            return;
        }

        if (Time.realtimeSinceStartup - tiempoRealInicio > tiempoMaximoCorrida)
        {
            TerminarPrueba("tiempo maximo");
        }
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (!corriendo) return;
        if (capaObstaculo >= 0 && collision.gameObject.layer == capaObstaculo && !contactoObstaculo)
        {
            contactoObstaculo = true;
            colisiones++;
        }
    }

    private void OnCollisionExit(Collision collision)
    {
        if (collision.gameObject.layer == capaObstaculo) contactoObstaculo = false;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (!corriendo) return;
        if (capaMeta >= 0 && other.gameObject.layer == capaMeta && (agente == null || !agente.enabled))
        {
            metasPropias++;
            TerminarPrueba("meta");
        }
    }

    private void RefrescarWaypoints()
    {
        GameObject[] objs = GameObject.FindGameObjectsWithTag("Waypoint");
        waypoints = new Transform[objs.Length];
        for (int i = 0; i < objs.Length; i++) waypoints[i] = objs[i].transform;
        proximoRefresco = Time.realtimeSinceStartup;
    }

    // Distancia horizontal al waypoint mas cercano: referencia neutral, igual para A y B.
    private float DistanciaAlWaypointMasCercano(Vector3 p)
    {
        float mejor = float.MaxValue;
        for (int i = 0; i < waypoints.Length; i++)
        {
            if (waypoints[i] == null) continue;
            Vector3 d = waypoints[i].position - p;
            d.y = 0.0f;
            float m = d.magnitude;
            if (m < mejor) mejor = m;
        }
        return mejor < float.MaxValue ? mejor : -1.0f;
    }

    private void Muestrear()
    {
        Vector3 p = transform.position;
        trayectoria.Add(p);
        float v = rb.linearVelocity.magnitude;
        float desvio = DistanciaAlWaypointMasCercano(p);
        if (desvio >= 0.0f)
        {
            sumaDesvio += desvio;
            muestrasDesvio++;
            if (desvio > desvioMaximo) desvioMaximo = desvio;
        }
        filasMuestras.Add(string.Join(";",
            F(tiempoSimulado), F(p.x), F(p.y), F(p.z), F(v), F(desvio)));

        if (linea != null)
        {
            linea.positionCount = trayectoria.Count;
            linea.SetPositions(trayectoria.ToArray());
        }
    }

    private void TerminarPrueba(string motivo)
    {
        corriendo = false;
        motivoFin = motivo;
        completo = motivo == "meta";
        tiempoPruebaReal = Time.realtimeSinceStartup - tiempoRealInicio;
        tiempoPruebaSimulado = tiempoSimulado;
        int caidas = (agente != null && agente.enabled) ? (agente.contadorCaidas - caidasInicio) : caidasPropias;
        if (caidas < 0) caidas = 0;

        GuardarCSV(caidas);
        mensaje = "CORRIDA TERMINADA (" + motivo + ") tiempo real " + F(tiempoPruebaReal) + " s - F4 reinicia";
        Debug.Log("[RegistroComparativa] " + mensaje + " | " + sistema + " corrida " + numeroCorrida);
    }

    private void Reiniciar()
    {
        if (corriendo) TerminarPrueba("reinicio");
        if (agente != null && agente.enabled)
        {
            agente.EndEpisode();
        }
        else
        {
            transform.position = posInicial;
            transform.rotation = rotInicial;
            rb.position = posInicial;
            rb.rotation = rotInicial;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            lbc.myHorizontal = 0.0f;
            lbc.myVertical = 0.0f;
            lbc.myDrift = false;
            lbc.EnableGameplay();
        }
        Physics.SyncTransforms();
        if (linea != null) linea.positionCount = 0;
        mensaje = "REINICIADO - F5 INICIA cronometro";
    }

    private float TiempoInicializacion()
    {
        if (sistema == Sistema.B_Tanuki03)
        {
            if (TrazadaEntrenamientoTanuki.Instance != null && TrazadaEntrenamientoTanuki.Instance.tiempoInicializacionModeloMs > 0.0)
            {
                return (float)(TrazadaEntrenamientoTanuki.Instance.tiempoInicializacionModeloMs / 1000.0);
            }
            if (agente != null && agente.tiempoPrimeraAccion > 0.0f)
            {
                return agente.tiempoPrimeraAccion - tiempoInicioEscena;
            }
        }
        return 0.0f;
    }

    private double TiempoGeneracionMs()
    {
        if (sistema == Sistema.A_Geometrica && TrazadaLinea.Instance != null)
        {
            return TrazadaLinea.Instance.ultimoTiempoGeneracionMs;
        }
        if (sistema == Sistema.B_Tanuki03 && TrazadaEntrenamientoTanuki.Instance != null)
        {
            return TrazadaEntrenamientoTanuki.Instance.ultimoTiempoGeneracionMs;
        }
        return 0.0;
    }

    private void GuardarCSV(int caidas)
    {
        string carpeta = Path.Combine(Application.persistentDataPath, carpetaSalida);
        Directory.CreateDirectory(carpeta);
        string stamp = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");

        float velMedia = tiempoPruebaSimulado > 0.0f ? distancia / tiempoPruebaSimulado : 0.0f;
        float desvioMedio = muestrasDesvio > 0 ? sumaDesvio / muestrasDesvio : 0.0f;

        string resumen = Path.Combine(carpeta, "resultados_comparativa.csv");
        bool nuevo = !File.Exists(resumen);
        StringBuilder sb = new StringBuilder();
        if (nuevo)
        {
            sb.AppendLine("fecha;sistema;corrida;motivo;completo;tiempo_inicializacion_s;tiempo_generacion_ms;tiempo_real_s;tiempo_simulado_s;distancia_m;velocidad_media_ms;desvio_medio_m;desvio_max_m;colisiones_obstaculo;caidas;muestras");
        }
        sb.AppendLine(string.Join(";",
            stamp, sistema.ToString(), numeroCorrida, motivoFin, completo ? 1 : 0,
            F(TiempoInicializacion()), F((float)TiempoGeneracionMs()),
            F(tiempoPruebaReal), F(tiempoPruebaSimulado), F(distancia), F(velMedia),
            F(desvioMedio), F(desvioMaximo), colisiones, caidas, filasMuestras.Count));
        File.AppendAllText(resumen, sb.ToString());

        StringBuilder tr = new StringBuilder();
        tr.AppendLine("t_simulado_s;x;y;z;velocidad_ms;desvio_waypoint_m");
        foreach (string f in filasMuestras) tr.AppendLine(f);
        File.WriteAllText(Path.Combine(carpeta, "trayectoria_" + sistema + "_c" + numeroCorrida + "_" + stamp + ".csv"), tr.ToString());
    }

    private static string F(float v)
    {
        return v.ToString("F3", CultureInfo.InvariantCulture);
    }

    private void OnGUI()
    {
        GUI.Box(new Rect(10, 10, 760, 60), "");
        GUI.Label(new Rect(20, 18, 740, 40), "[" + sistema + "  corrida " + numeroCorrida + "]  " + mensaje);
    }
}
