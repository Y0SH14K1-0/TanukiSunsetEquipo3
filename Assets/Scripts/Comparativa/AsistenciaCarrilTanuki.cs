using UnityEngine;

// Asistencia de carril minima para el Sistema B.
// No calcula ninguna trayectoria: solo corrige el error de rumbo acumulado del modelo
// empujando suavemente la direccion hacia el centro del asfalto, usando raycasts a los bordes.
[DefaultExecutionOrder(-100)]
[RequireComponent(typeof(LongBoardControls))]
public class AsistenciaCarrilTanuki : MonoBehaviour
{
    [Tooltip("Ganancia de la correccion. Valores altos corrigen mas agresivo.")]
    public float ganancia = 0.10f;
    [Tooltip("Correccion maxima que puede sumar a la direccion del modelo.")]
    public float correccionMaxima = 0.32f;
    [Tooltip("Distancia lateral de sondeo a cada lado para encontrar los bordes del asfalto.")]
    public float distanciaSondeo = 3.5f;
    [Tooltip("Solo corrige por encima de esta velocidad.")]
    public float velocidadMinima = 4.0f;

    private LongBoardControls lbc;
    private Rigidbody rb;

    private void Awake()
    {
        lbc = GetComponent<LongBoardControls>();
        rb = GetComponent<Rigidbody>();
    }

    private void FixedUpdate()
    {
        if (lbc == null || rb == null) return;
        if (!lbc.TakingInput || !lbc.grounded) return;
        if (rb.linearVelocity.magnitude < velocidadMinima) return;

        Vector3 pos = transform.position + Vector3.up * 1.0f;
        Vector3 der = transform.right;

        // Buscar el borde derecho e izquierdo del asfalto
        bool hayDer = Physics.Raycast(pos, der, out RaycastHit hitDer, 14f, ~0, QueryTriggerInteraction.Ignore) && EsPista(hitDer);
        bool hayIzq = Physics.Raycast(pos, -der, out RaycastHit hitIzq, 14f, ~0, QueryTriggerInteraction.Ignore) && EsPista(hitIzq);

        float bordeDer = hayDer ? hitDer.distance : distanciaSondeo * 2f;
        float bordeIzq = hayIzq ? hitIzq.distance : distanciaSondeo * 2f;

        // Centro del asfalto respecto al vehiculo (positivo = el centro esta a la derecha)
        float centroRelativo = (bordeDer - bordeIzq) * 0.5f;

        // Si no hay borde a un lado (salida de pista), empujar hacia el lado con asfalto
        if (!hayDer && !hayIzq) return;

        float correccion = Mathf.Clamp(centroRelativo * ganancia, -correccionMaxima, correccionMaxima);
        lbc.myHorizontal = Mathf.Clamp(lbc.myHorizontal + correccion, -1f, 1f);
    }

    private bool EsPista(RaycastHit hit)
    {
        return hit.collider != null && (hit.collider.CompareTag("Road") || hit.collider.gameObject.layer == 6);
    }
}
