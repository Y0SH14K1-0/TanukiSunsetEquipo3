using UnityEngine;
using Unity.MLAgents.Policies;

// Selecciona el sistema de la comparativa al iniciar la escena.
// modo A (0): conduce ConductorTrazadaGeometrica con la trazada geometrica, sin agente ML.
// modo B (1): el agente ML usa el modelo Tanuki.onnx (InferenceOnly), sin trazada geometrica.
// Solo deja activo un Tanuki (el jugador de TanukiTestRoot) para que ambas escenas sean iguales.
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
        TanukiAgent agente = tanuki.GetComponent<TanukiAgent>();
        BehaviorParameters comportamiento = tanuki.GetComponent<BehaviorParameters>();

        RegistroComparativa registro = tanuki.GetComponent<RegistroComparativa>();
        if (registro == null) registro = tanuki.AddComponent<RegistroComparativa>();

        if (modo == Modo.A_Geometrica)
        {
            if (rg != null) rg.activarTrazadaLinea = true;
            if (agente != null) agente.usarTrazadaGeometrica = true;

            ConductorTrazadaGeometrica conductor = tanuki.GetComponent<ConductorTrazadaGeometrica>();
            if (conductor == null) conductor = tanuki.AddComponent<ConductorTrazadaGeometrica>();
            conductor.enabled = true;
            registro.sistema = RegistroComparativa.Sistema.A_Geometrica;
        }
        else
        {
            if (rg != null) rg.activarTrazadaLinea = false;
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
