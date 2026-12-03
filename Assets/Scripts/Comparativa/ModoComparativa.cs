using UnityEngine;
using Unity.MLAgents.Policies;

// Selecciona el sistema de la comparativa al iniciar la escena.
// modo A (0): Sistema A (trazada geometrica TrazadaLinea + ConductorTrazadaGeometrica).
// modo B (1): Sistema B (trazada generada por rollout neuronal de Tanuki.onnx con TrazadaEntrenamientoTanuki + conduccion ONNX).
public class ModoComparativa : MonoBehaviour
{
    public enum Modo { A_Geometrica = 0, B_Tanuki03 = 1 }

    public Modo modo = Modo.A_Geometrica;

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

            TrazadaEntrenamientoTanuki trazadaIA = rg != null ? rg.GetComponent<TrazadaEntrenamientoTanuki>() : null;
            if (trazadaIA != null)
            {
                trazadaIA.mostrarLinea = false;
                trazadaIA.enabled = false;
            }

            if (agente != null) agente.usarTrazadaGeometrica = true;

            ConductorTrazadaGeometrica conductor = tanuki.GetComponent<ConductorTrazadaGeometrica>();
            if (conductor == null) conductor = tanuki.AddComponent<ConductorTrazadaGeometrica>();
            conductor.enabled = true;
            registro.sistema = RegistroComparativa.Sistema.A_Geometrica;
        }
        else
        {
            if (rg != null) rg.activarTrazadaLinea = false;
            if (trazadaGeom != null)
            {
                trazadaGeom.mostrarLinea = false;
                trazadaGeom.enabled = false;
            }

            // Activar el generador de trazada basado en el modelo entrenado Tanuki.onnx (Sistema B)
            if (rg != null)
            {
                TrazadaEntrenamientoTanuki trazadaIA = rg.GetComponent<TrazadaEntrenamientoTanuki>();
                if (trazadaIA == null) trazadaIA = rg.gameObject.AddComponent<TrazadaEntrenamientoTanuki>();
                trazadaIA.objetivoVisualizacion = tanuki.transform;
                if (comportamiento != null && comportamiento.Model != null)
                {
                    trazadaIA.modeloOnnx = comportamiento.Model;
                }
                trazadaIA.enabled = true;
                trazadaIA.mostrarLinea = true;
            }

            if (agente != null)
            {
                agente.usarTrazadaGeometrica = false;
                agente.enabled = true;
            }

            ConductorTrazadaGeometrica conductor = tanuki.GetComponent<ConductorTrazadaGeometrica>();
            if (conductor != null) conductor.enabled = false;
            if (comportamiento != null) comportamiento.BehaviorType = BehaviorType.InferenceOnly;
            registro.sistema = RegistroComparativa.Sistema.B_Tanuki03;
        }
    }
}
