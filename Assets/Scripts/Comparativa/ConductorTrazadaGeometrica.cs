using UnityEngine;
using Unity.MLAgents;

// Sistema A: conduce al personaje usando SOLO la trazada geometrica de TrazadaLinea.
// Desactiva el agente de ML-Agents para que el control venga unicamente de la geometria.
public class ConductorTrazadaGeometrica : MonoBehaviour
{
    [Tooltip("Aceleracion cuando no hay curva delante o la velocidad esta por debajo de la optima.")]
    public float aceleracion = 0.8f;
    [Tooltip("Freno cuando la velocidad supera la optima de la trazada.")]
    public float frenado = -0.8f;
    [Tooltip("Activar drift cuando la trazada marca zona Roja.")]
    public bool driftEnRojo = true;
    [Tooltip("Grados de error que equivalen a giro completo (igual escala que TanukiAgent).")]
    public float gradosGiroCompleto = 28.0f;

    private LongBoardControls lbc;
    private Rigidbody rb;
    private int indiceCache;

    private void Awake()
    {
        lbc = GetComponent<LongBoardControls>();
        rb = GetComponent<Rigidbody>();
        TanukiAgent agente = GetComponent<TanukiAgent>();
        if (agente != null) agente.enabled = false;
        DecisionRequester pedidor = GetComponent<DecisionRequester>();
        if (pedidor != null) pedidor.enabled = false;
    }

    private void FixedUpdate()
    {
        if (lbc == null || !lbc.TakingInput) return;
        TrazadaLinea tz = TrazadaLinea.Instance;
        if (tz == null || !tz.TieneTrazadaValida)
        {
            lbc.myHorizontal = 0.0f;
            lbc.myVertical = aceleracion;
            lbc.myDrift = false;
            return;
        }

        TrazadaLinea.EvaluacionAgenteTrazada ev = tz.EvaluarAgente(
            transform.position,
            rb.linearVelocity,
            transform.forward,
            0.0f,
            0.0f,
            false,
            tz.distanciaAntesDeCurva,
            ref indiceCache
        );

        if (!ev.valido || !ev.enRangoCurva)
        {
            lbc.myHorizontal = 0.0f;
            lbc.myVertical = aceleracion;
            lbc.myDrift = false;
            return;
        }

        float giro = Mathf.Clamp(ev.anguloErrorSigno / gradosGiroCompleto, -1.0f, 1.0f);
        float velocidad = rb.linearVelocity.magnitude;
        float accel = velocidad > ev.velocidadOptima + 1.5f ? frenado : aceleracion;

        lbc.myHorizontal = giro;
        lbc.myVertical = accel;
        lbc.myDrift = driftEnRojo && ev.zona == TrazadaLinea.ZonaVelocidad.Rojo_FrenarODrift && lbc.grounded;
    }
}
