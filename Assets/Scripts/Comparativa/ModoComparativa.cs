using UnityEngine;
using Unity.InferenceEngine;
using Unity.MLAgents.Policies;

// Selecciona el sistema de la comparativa al iniciar la escena.
// modo A (0): Sistema A (trazada geometrica TrazadaLinea + ConductorTrazadaGeometrica).
// modo B (1): Sistema B (el modelo entrenado conduce y TrazadaEntrenamientoTanuki graba/dibuja su recorrido).
//
// Se ejecuta en Start con orden tardio para garantizar que TanukiTestRoot y los agentes
// ya esten inicializados, y no depende del singleton para encontrar al jugador.
[DefaultExecutionOrder(10000)]
public class ModoComparativa : MonoBehaviour
{
    public enum Modo { A_Geometrica = 0, B_Tanuki03 = 1 }

    public Modo modo = Modo.A_Geometrica;

    [Tooltip("Modelo entrenado para el Sistema B. Si queda vacio se usa Resources/TanukiBien.")]
    public ModelAsset modeloB;

    [Tooltip("Solo para pruebas: no reiniciar el episodio al chocar en el Sistema B.")]
    public bool noTerminarPorChoqueEnB = false;

    private void Start()
    {
        Configurar();
    }

    public void Configurar()
    {
        TanukiAgent agente = BuscarJugador(out LongBoardControls jugador);
        if (agente == null)
        {
            Debug.LogError("[ModoComparativa] No se encontro el Tanuki jugador (TanukiAgent).");
            return;
        }

        GameObject tanuki = agente.gameObject;
        Debug.Log("[ModoComparativa] Jugador: " + tanuki.name + " | modo=" + modo);

        TanukiAgent[] todos = FindObjectsByType<TanukiAgent>(FindObjectsSortMode.None);
        foreach (TanukiAgent a in todos)
        {
            if (a.gameObject != tanuki) a.gameObject.SetActive(false);
        }

        RoadGenerator rg = FindFirstObjectByType<RoadGenerator>();
        TrazadaLinea trazadaGeom = rg != null ? rg.GetComponent<TrazadaLinea>() : FindFirstObjectByType<TrazadaLinea>();
        BehaviorParameters comportamiento = tanuki.GetComponent<BehaviorParameters>();

        RegistroComparativa registro = tanuki.GetComponent<RegistroComparativa>();
        if (registro == null) registro = tanuki.AddComponent<RegistroComparativa>();

        if (modo == Modo.A_Geometrica)
        {
            if (rg != null) rg.activarTrazadaLinea = true;
            if (trazadaGeom != null)
            {
                trazadaGeom.enabled = true;
                trazadaGeom.mostrarLinea = true;
            }

            if (rg != null)
            {
                TrazadaEntrenamientoTanuki trazadaIA = rg.GetComponent<TrazadaEntrenamientoTanuki>();
                if (trazadaIA != null)
                {
                    trazadaIA.mostrarLinea = false;
                    trazadaIA.enabled = false;
                }
            }

            agente.usarTrazadaGeometrica = true;
            agente.diagnosticoComparativa = false;
            agente.terminarEpisodioAlChocar = true;

            ConductorTrazadaGeometrica conductor = tanuki.GetComponent<ConductorTrazadaGeometrica>();
            if (conductor == null) conductor = tanuki.AddComponent<ConductorTrazadaGeometrica>();
            conductor.enabled = true;

            AsistenciaCarrilTanuki asistenciaA = tanuki.GetComponent<AsistenciaCarrilTanuki>();
            if (asistenciaA != null) asistenciaA.enabled = false;

            registro.sistema = RegistroComparativa.Sistema.A_Geometrica;
            Debug.Log("[ModoComparativa] Sistema A activo (geometrico).");
        }
        else
        {
            // Sistema B: sin trazada geometrica. El modelo conduce y se graba su recorrido.
            if (rg != null) rg.activarTrazadaLinea = false;
            if (trazadaGeom != null)
            {
                trazadaGeom.mostrarLinea = false;
                trazadaGeom.enabled = false;
            }

            ConductorTrazadaGeometrica conductor = tanuki.GetComponent<ConductorTrazadaGeometrica>();
            if (conductor != null) conductor.enabled = false;

            ModelAsset modelo = modeloB != null ? modeloB : Resources.Load<ModelAsset>("TanukiBien");
            if (comportamiento != null)
            {
                if (modelo != null)
                {
                    comportamiento.Model = modelo;
                    Debug.Log("[ModoComparativa] Sistema B usando modelo: " + modelo.name);
                }
                else
                {
                    Debug.LogError("[ModoComparativa] No se encontro el modelo ONNX del Sistema B.");
                }
                comportamiento.BehaviorType = BehaviorType.InferenceOnly;
            }
            else
            {
                Debug.LogWarning("[ModoComparativa] El jugador no tiene BehaviorParameters.");
            }

            agente.usarTrazadaGeometrica = false;
            agente.diagnosticoComparativa = true;
            agente.terminarEpisodioAlChocar = !noTerminarPorChoqueEnB;
            if (!agente.enabled) agente.enabled = true;

            if (rg != null)
            {
                TrazadaEntrenamientoTanuki trazadaIA = rg.GetComponent<TrazadaEntrenamientoTanuki>();
                if (trazadaIA == null) trazadaIA = rg.gameObject.AddComponent<TrazadaEntrenamientoTanuki>();
                trazadaIA.objetivoVisualizacion = tanuki.transform;
                trazadaIA.modeloOnnx = modelo;
                trazadaIA.mostrarLinea = true;
                trazadaIA.enabled = true;
                trazadaIA.ReconstruirTrazadaConModelo();
            }

            AsistenciaCarrilTanuki asistencia = tanuki.GetComponent<AsistenciaCarrilTanuki>();
            if (asistencia == null) asistencia = tanuki.AddComponent<AsistenciaCarrilTanuki>();
            asistencia.enabled = true;

            registro.sistema = RegistroComparativa.Sistema.B_Tanuki03;
            Debug.Log("[ModoComparativa] Sistema B activo (modelo entrenado + asistencia de carril).");
        }
    }

    private TanukiAgent BuscarJugador(out LongBoardControls jugador)
    {
        jugador = null;

        if (TanukiTestRoot.Instance != null && TanukiTestRoot.Instance.longBoardControls != null)
        {
            jugador = TanukiTestRoot.Instance.longBoardControls;
            TanukiAgent ag = jugador.GetComponent<TanukiAgent>();
            if (ag != null) return ag;
        }

        // Buscar por tag Player
        LongBoardControls[] todos = FindObjectsByType<LongBoardControls>(FindObjectsSortMode.None);
        foreach (LongBoardControls l in todos)
        {
            if (l != null && l.gameObject.CompareTag("Player"))
            {
                TanukiAgent ag = l.GetComponent<TanukiAgent>();
                if (ag != null) { jugador = l; return ag; }
            }
        }

        // Ultimo recurso: cualquier TanukiAgent activo con LongBoardControls
        TanukiAgent[] agentes = FindObjectsByType<TanukiAgent>(FindObjectsSortMode.None);
        foreach (TanukiAgent ag in agentes)
        {
            if (ag != null && ag.gameObject.activeInHierarchy)
            {
                LongBoardControls l = ag.GetComponent<LongBoardControls>();
                if (l != null) { jugador = l; return ag; }
            }
        }

        return null;
    }
}
