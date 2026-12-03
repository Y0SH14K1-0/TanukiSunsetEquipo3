using UnityEngine;
using Unity.InferenceEngine;
using Unity.MLAgents.Policies;

// Selecciona el sistema de la comparativa al iniciar la escena.
// modo A (0): Sistema A (trazada geometrica TrazadaLinea + ConductorTrazadaGeometrica).
// modo B (1): Sistema B (el modelo entrenado conduce y TrazadaEntrenamientoTanuki graba/dibuja su recorrido).
public class ModoComparativa : MonoBehaviour
{
    public enum Modo { A_Geometrica = 0, B_Tanuki03 = 1 }

    public Modo modo = Modo.A_Geometrica;

    [Tooltip("Modelo entrenado para el Sistema B. Si queda vacio se usa Resources/TanukiBien.")]
    public ModelAsset modeloB;

    [Tooltip("Solo para pruebas: no reiniciar el episodio al chocar en el Sistema B.")]
    public bool noTerminarPorChoqueEnB = false;

    private void Awake()
    {
        LongBoardControls jugador = TanukiTestRoot.Instance != null ? TanukiTestRoot.Instance.longBoardControls : null;
        if (jugador == null)
        {
            Debug.LogError("[ModoComparativa] TanukiTestRoot.longBoardControls no esta asignado.");
            return;
        }
        GameObject tanuki = jugador.gameObject;

        TanukiAgent[] todos = FindObjectsByType<TanukiAgent>(FindObjectsSortMode.None);
        foreach (TanukiAgent a in todos)
        {
            if (a.gameObject != tanuki) a.gameObject.SetActive(false);
        }

        RoadGenerator rg = FindFirstObjectByType<RoadGenerator>();
        TrazadaLinea trazadaGeom = rg != null ? rg.GetComponent<TrazadaLinea>() : FindFirstObjectByType<TrazadaLinea>();
        TanukiAgent agente = tanuki.GetComponent<TanukiAgent>();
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

            if (agente != null)
            {
                agente.usarTrazadaGeometrica = true;
                agente.terminarEpisodioAlChocar = true;
            }

            ConductorTrazadaGeometrica conductor = tanuki.GetComponent<ConductorTrazadaGeometrica>();
            if (conductor == null) conductor = tanuki.AddComponent<ConductorTrazadaGeometrica>();
            conductor.enabled = true;
            registro.sistema = RegistroComparativa.Sistema.A_Geometrica;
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

            if (comportamiento != null)
            {
                ModelAsset modelo = modeloB != null ? modeloB : Resources.Load<ModelAsset>("TanukiBien");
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

            if (agente != null)
            {
                agente.usarTrazadaGeometrica = false;
                agente.diagnosticoComparativa = true;
                agente.terminarEpisodioAlChocar = !noTerminarPorChoqueEnB;
                // Reinicializar la politica del agente para que tome el modelo nuevo
                agente.enabled = false;
                agente.enabled = true;
            }

            if (rg != null)
            {
                TrazadaEntrenamientoTanuki trazadaIA = rg.GetComponent<TrazadaEntrenamientoTanuki>();
                if (trazadaIA == null) trazadaIA = rg.gameObject.AddComponent<TrazadaEntrenamientoTanuki>();
                trazadaIA.objetivoVisualizacion = tanuki.transform;
                trazadaIA.modeloOnnx = comportamiento != null ? comportamiento.Model : modeloB;
                trazadaIA.mostrarLinea = true;
                trazadaIA.enabled = true;
                trazadaIA.ReconstruirTrazadaConModelo();
            }

            registro.sistema = RegistroComparativa.Sistema.B_Tanuki03;
        }
    }
}
