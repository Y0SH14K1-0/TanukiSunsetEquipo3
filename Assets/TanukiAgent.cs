using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Sensors;
using Unity.MLAgents.Actuators;
using UnityEngine.UI;
using Unity.MLAgents.Sensors.Reflection;
using System.Collections.Generic;



public class TanukiAgent : Agent
{
#if !UNITY_EDITOR && UNITY_STANDALONE
    private static bool verificoPuertoMLAgents = false;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
    private static void AutoConectarEjecutableAMLAgents()
    {
        if (verificoPuertoMLAgents) return;
        verificoPuertoMLAgents = true;

        try
        {
            string[] args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--mlagents-port")
                {
                    // Ya fue lanzado con puerto explicito (ej. via --env o reinicio automatico)
                    return;
                }
            }

            // Verificar si mlagents-learn esta esperando conexion en el puerto 5004 (como en el Editor)
            var propiedadesRed = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties();
            var escuchasActivas = propiedadesRed.GetActiveTcpListeners();
            bool puerto5004Activo = false;
            for (int i = 0; i < escuchasActivas.Length; i++)
            {
                if (escuchasActivas[i].Port == 5004)
                {
                    puerto5004Activo = true;
                    break;
                }
            }

            if (puerto5004Activo && args.Length > 0 && System.IO.File.Exists(args[0]))
            {
                var info = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = args[0],
                    Arguments = "--mlagents-port 5004",
                    UseShellExecute = false
                };
                System.Diagnostics.Process.Start(info);
                Application.Quit();
            }
        }
        catch (System.Exception)
        {
            // Ignorar si el sistema operativo restringe la consulta de puertos
        }
    }
#endif

    [Observable(numStackedObservations: 8)]
    public float speedZ = 0.0f;

    [Observable(numStackedObservations: 8)]
    public float speedX = 0.0f;

    [Header("Configuracion de Pista y Sensores")]
    public LayerMask capaPista;
    public LayerMask capaObstaculos;
    [Tooltip("Capa del trigger de la meta (por defecto la capa 'end')")]
    public LayerMask capaMeta;
    public float distanciaSensorLateral = 2.0f;

    [Header("Parametros de Recompensa")]
    public float recompensaWaypoint = 0.5f;
    public float recompensaDrift = 0.004f;
    public float penalizacionObstaculo = -2.0f;
    public bool terminarEpisodioAlChocar = true;
    public float recompensaMeta = 2.0f;
    public bool terminarEpisodioEnMeta = true;

    [Header("Trazada de Curva por Proximidad (Forza / ACC)")]
    [Tooltip("Metros ANTES de llegar a una curva donde empieza a dibujarse y evaluarse la trazada optima (no alarga la salida).")]
    public float distanciaVisualizacionLinea = 15.0f;
    [Tooltip("Radio lateral en metros dentro del cual se considera que el agente sigue la trazada optima de la curva.")]
    public float radioToleranciaLinea = 4.5f;
    [Tooltip("Recompensa continua por seguir la trazada optima de la curva hacia el apex.")]
    public float recompensaSeguimientoLinea = 0.006f;
    [Tooltip("Recompensa por obedecer el color dinamico de la curva: Verde (acelerar), Amarillo (soltar), Rojo (frenar/drift).")]
    public float recompensaColorLinea = 0.005f;

    [Header("Recompensa por Rapidez")]
    [Tooltip("Premio por velocidad en cada decision cuando va al maximo (maxSpeed). Crece con el cuadrado de la velocidad.")]
    public float recompensaVelocidad = 0.008f;
    [Tooltip("Bono extra maximo al llegar a la meta en tiempoObjetivoMeta o menos.")]
    public float bonoRapidezMeta = 3.0f;
    [Tooltip("A partir de este tiempo (s) ya no hay bono de rapidez.")]
    public float tiempoReferenciaMeta = 70.0f;
    [Tooltip("Con este tiempo (s) o menos se gana el bono completo.")]
    public float tiempoObjetivoMeta = 50.0f;

    [Header("Debug")]
    public bool driftActivo = false;
    public bool enRangoDeCurva = false;
    public bool esquivandoObstaculoEnCurva = false;
    public TrazadaLinea.ZonaVelocidad zonaLineaActual = TrazadaLinea.ZonaVelocidad.Verde_Acelerar;
    public float distanciaLateralLinea = 0.0f;

    [Header("Comparativa A vs B (Tanuki03)")]
    [Tooltip("Si esta desactivado, el agente no usa la trazada geometrica para recompensar (sistema B).")]
    public bool usarTrazadaGeometrica = true;
    [Tooltip("Muestra en consola motivo de fin de episodio y estado periodico (para diagnostico).")]
    public bool diagnosticoComparativa = false;
    [HideInInspector] public float tiempoPrimeraAccion = -1.0f;
    [HideInInspector] public int contadorCaidas = 0;
    [HideInInspector] public int contadorMetas = 0;


    LongBoardControls lbc;
    Vector3 initialPosition;
    Quaternion initialRotation;
    public bool visualizar = false;
    public Slider girar;
    public Image frenar;
    public Image acelerar;
    private Rigidbody rb;
    private float timer = 0.0f;
    private float tiempoEnAire = 0.0f;
    private float tiempoSinAvanzar = 0.0f;
    private float steerAnterior = 0.0f;
    private int indiceNodoTrazada = 0;
    private HashSet<Collider> waypointsVisitados = new HashSet<Collider>();

    // ---- Metricas de tiempo (se ven en TensorBoard) ----
    private StatsRecorder stats;
    private bool episodioEnCurso = false;
    private string motivoFin = "MaxStep";
    private float tiempoPrimerWaypoint = -1.0f;
    private float tiempoUltimoWaypoint = -1.0f;
    private float tiempoMeta = -1.0f;
    private float tiempoDrifteando = 0.0f;
    private float distanciaRecorrida = 0.0f;
    private float Norm(float current, float min, float max)
    {
        float normalizedValue = (current - min) / (max - min);
        if (normalizedValue > 1.0f) normalizedValue = 1.0f;
        if (normalizedValue < -1.0f) normalizedValue = -1.0f;
        return normalizedValue;
    }

    public override void Initialize()
    {  // Es como el método Start del agente
        initialPosition = transform.position;
        initialRotation = transform.rotation;
        rb = GetComponent<Rigidbody>();
        lbc = GetComponent<LongBoardControls>();
        stats = Academy.Instance.StatsRecorder;

        if (capaObstaculos.value == 0)
        {
            int obstacleLayer = LayerMask.NameToLayer("Obstacle");
            if (obstacleLayer != -1)
            {
                capaObstaculos = 1 << obstacleLayer;
            }
        }

        if (capaMeta.value == 0)
        {
            int metaLayer = LayerMask.NameToLayer("end");
            if (metaLayer != -1)
            {
                capaMeta = 1 << metaLayer;
            }
            else
            {
                Debug.LogWarning("TanukiAgent: no existe la capa 'end', no se va a detectar la meta.");
            }
        }
    }

    public override void OnEpisodeBegin()
    {  // Acciones a realizar al inicio de un episodio de entrenamiento
        // Registra las metricas del episodio anterior (cubre choques, caidas, meta y MaxStep)
        if (episodioEnCurso)
        {
            RegistrarMetricasEpisodio();
        }

        transform.position = initialPosition;
        transform.rotation = initialRotation;
        rb.position = initialPosition;
        rb.rotation = initialRotation;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;

        lbc.myHorizontal = 0.0f;
        lbc.myVertical = 0.0f;
        lbc.myDrift = false;
        driftActivo = false;
        lbc.lStickInputLerped = Vector2.zero;
        lbc.grounded = true;

        waypointsVisitados.Clear();
        timer = 0.0f;
        tiempoEnAire = 0.0f;
        tiempoSinAvanzar = 0.0f;
        steerAnterior = 0.0f;
        indiceNodoTrazada = 0;
        enRangoDeCurva = false;
        esquivandoObstaculoEnCurva = false;
        zonaLineaActual = TrazadaLinea.ZonaVelocidad.Verde_Acelerar;
        distanciaLateralLinea = 0.0f;

        episodioEnCurso = true;
        motivoFin = "MaxStep";
        tiempoPrimerWaypoint = -1.0f;
        tiempoUltimoWaypoint = -1.0f;
        tiempoMeta = -1.0f;
        tiempoDrifteando = 0.0f;
        distanciaRecorrida = 0.0f;

        Physics.SyncTransforms();
        lbc.EnableGameplay();
    }

    public override void CollectObservations(VectorSensor sensor)
    {  // Recolecta observaciones y arma el vector
        Vector3 localVel = transform.InverseTransformDirection(rb.linearVelocity);
        float velAvance = (lbc.dirDot < -0.1f || lbc.doOneEighty) ? Mathf.Abs(localVel.z) : localVel.z;
        speedZ = Norm(velAvance, 0.0f, 50.0f);
        speedX = Mathf.Clamp(localVel.x / 50.0f, -1.0f, 1.0f);

        // Sensores de vacio en los costados (ignoran triggers como Waypoints)
        bool sueloIzq = Physics.Raycast(
            transform.position - transform.right * distanciaSensorLateral + Vector3.up,
            Vector3.down,
            4f,
            capaPista,
            QueryTriggerInteraction.Ignore
        );
        bool sueloDer = Physics.Raycast(
            transform.position + transform.right * distanciaSensorLateral + Vector3.up,
            Vector3.down,
            4f,
            capaPista,
            QueryTriggerInteraction.Ignore
        );
        sensor.AddObservation(sueloIzq ? 1.0f : 0.0f);
        sensor.AddObservation(sueloDer ? 1.0f : 0.0f);

        // Velocidad de rotacion en Y
        float angularY = Mathf.Clamp(rb.angularVelocity.y / 5.0f, -1.0f, 1.0f);
        sensor.AddObservation(angularY);

        // Ayuda a suavizar la conduccion
        sensor.AddObservation(steerAnterior);

        // Estado actual de drifteo y deslizamiento lateral
        sensor.AddObservation(lbc.drifting ? 1.0f : 0.0f);
        sensor.AddObservation(Mathf.Clamp(lbc.driftVal, -1.0f, 1.0f));
    }

    public override void OnActionReceived(ActionBuffers actionBuffers)
    {   // Ejecuta las acciones recibidas
        float steer = Mathf.Clamp(actionBuffers.ContinuousActions[0], -1.0f, 1.0f);
        float accel = Mathf.Clamp(actionBuffers.ContinuousActions[1], -1.0f, 1.0f);
        bool drift = false;
        if (actionBuffers.DiscreteActions.Length > 0)
        {
            drift = actionBuffers.DiscreteActions[0] == 1;
        }
        else if (actionBuffers.ContinuousActions.Length > 2)
        {
            drift = actionBuffers.ContinuousActions[2] > 0.0f;
        }

        lbc.myHorizontal = steer;
        lbc.myVertical = accel;
        lbc.myDrift = drift;
        driftActivo = drift;
        if (tiempoPrimeraAccion < 0.0f) tiempoPrimeraAccion = Time.realtimeSinceStartup;

        Vector3 localVel = transform.InverseTransformDirection(rb.linearVelocity);
        float velAvance = (lbc.dirDot < -0.1f || lbc.doOneEighty) ? Mathf.Abs(localVel.z) : localVel.z;
        float maxSpd = lbc.maxSpeed > 0.1f ? lbc.maxSpeed : 50.0f;

        // Velocidad util: si se mueve hacia donde apunta la tabla (de frente o en Fakie) o derrapando
        // (hasta ~70 grados), cuenta la velocidad real del movimiento, asi derrapar no le quita premio.
        // Si va muy de lado, solo cuenta lo que avanza a lo largo de la tabla (velAvance, que ya incluye Fakie).
        Vector3 velPlano = new Vector3(rb.linearVelocity.x, 0.0f, rb.linearVelocity.z);
        float velocidadUtil = lbc.dirDotABS > 0.35f ? velPlano.magnitude : Mathf.Max(0.0f, velAvance);
        float speedNorm = Mathf.Clamp01(velocidadUtil / maxSpd);

        // Recompensa por velocidad al cuadrado: sumada en toda la pista premia mas ir rapido
        // (con la lineal, ir lento o rapido daba casi el mismo total porque solo premiaba distancia).
        AddReward(recompensaVelocidad * speedNorm * speedNorm);

        // Recompensa por drifteo controlado avanzando sobre la pista
        if (lbc.drifting && lbc.grounded && lbc.dirDotABS > 0.35f && lbc.dirDotABS < 0.92f && rb.linearVelocity.magnitude > 10.0f)
        {
            AddReward(recompensaDrift * Mathf.Abs(lbc.driftVal));
        }

        // Recompensa basada en el seguimiento de la trazada optima y su codigo de colores (Verde, Amarillo, Rojo)
        if (usarTrazadaGeometrica) AplicarRecompensaTrazadaLinea(steer, accel, drift);

        if (visualizar)
        {
            if (girar != null) girar.value = steer;
            if (acelerar != null) acelerar.color = accel > 0.1f ? Color.green : Color.white;
            if (frenar != null) frenar.color = accel < -0.1f ? Color.red : Color.white;
        }

        // Ligera penalizacion por paso para incentivar velocidad
        AddReward(-0.001f);

        // Penalizacion por cambios bruscos de direccion
        float cambioGiro = Mathf.Abs(steer - steerAnterior);
        AddReward(-0.002f * cambioGiro);
        steerAnterior = steer;
    }

    // 0 si tarda tiempoReferenciaMeta o mas, bonoRapidezMeta completo si tarda tiempoObjetivoMeta o menos.
    private float CalcularBonoRapidez(float tiempo)
    {
        float rango = tiempoReferenciaMeta - tiempoObjetivoMeta;
        if (rango <= 0.0f) return 0.0f;
        return bonoRapidezMeta * Mathf.Clamp01((tiempoReferenciaMeta - tiempo) / rango);
    }

    private bool EsMeta(GameObject obj)
    {
        if (obj == null) return false;
        return (capaMeta.value & (1 << obj.layer)) != 0;
    }

    private void AplicarRecompensaTrazadaLinea(float steer, float accel, bool drift)
    {
        if (TrazadaLinea.Instance == null || !TrazadaLinea.Instance.TieneTrazadaValida)
        {
            return;
        }

        float velocidadActual = rb.linearVelocity.magnitude;
        TrazadaLinea.EvaluacionAgenteTrazada eval = TrazadaLinea.Instance.EvaluarAgente(
            transform.position,
            rb.linearVelocity,
            transform.forward,
            steer,
            accel,
            drift && lbc.grounded,
            distanciaVisualizacionLinea,
            ref indiceNodoTrazada
        );

        if (!eval.valido || !eval.enRangoCurva)
        {
            enRangoDeCurva = false;
            esquivandoObstaculoEnCurva = false;
            zonaLineaActual = TrazadaLinea.ZonaVelocidad.Verde_Acelerar;
            distanciaLateralLinea = 0.0f;
            return;
        }

        enRangoDeCurva = true;
        esquivandoObstaculoEnCurva = eval.esquivandoObstaculo;
        zonaLineaActual = eval.zona;
        distanciaLateralLinea = eval.distanciaLateral;

        // 1. Recompensa por seguir la trazada optima de la curva (que ya esquiva obstaculos hacia el apex)
        float tolerancia = eval.esquivandoObstaculo
            ? Mathf.Max(0.5f, radioToleranciaLinea * 0.78f)
            : Mathf.Max(0.5f, radioToleranciaLinea);
        float factorCercania = Mathf.Clamp01(1.0f - (eval.distanciaLateral / tolerancia));
        Vector3 dirMovimiento = rb.linearVelocity.sqrMagnitude > 4.0f
            ? rb.linearVelocity.normalized
            : (lbc.dirDot < -0.1f ? -transform.forward : transform.forward);
        float alineacionConCurva = Vector3.Dot(dirMovimiento, eval.tangenteObjetivo);

        float multiplicadorEsquive = eval.esquivandoObstaculo ? 1.35f : 1.0f;
        if (alineacionConCurva > 0.2f)
        {
            AddReward(recompensaSeguimientoLinea * multiplicadorEsquive * factorCercania * alineacionConCurva);
        }

        // Recompensa por apuntar el giro (steer) hacia la trazada optima y esquivar obstaculos
        if (eval.anguloErrorConduccion > 3.5f)
        {
            float signoFakie = lbc.dirDot < -0.1f ? -1.0f : 1.0f;
            float giroDeseado = Mathf.Clamp((eval.anguloErrorSigno * signoFakie) / 28.0f, -1.0f, 1.0f);
            float concordanciaGiro = 1.0f - Mathf.Clamp01(Mathf.Abs(steer - giroDeseado));
            AddReward(0.0028f * multiplicadorEsquive * concordanciaGiro);
        }

        if (eval.distanciaLateral > tolerancia)
        {
            float excesoLateral = Mathf.Clamp01((eval.distanciaLateral - tolerancia) / tolerancia);
            AddReward(-0.0018f * multiplicadorEsquive * excesoLateral);
        }

        // 2. Recompensa por responder al color dinamico de la curva (Verde, Amarillo, Rojo) segun como va el Tanuki
        switch (eval.zona)
        {
            case TrazadaLinea.ZonaVelocidad.Verde_Acelerar:
                // Verde: Salida de la curva tras el apex o velocidad controlada -> Acelerar
                if (accel > 0.15f)
                {
                    AddReward(recompensaColorLinea * accel * Mathf.Lerp(0.5f, 1.0f, factorCercania));
                }
                else if (accel < -0.2f)
                {
                    AddReward(-0.5f * recompensaColorLinea);
                }
                break;

            case TrazadaLinea.ZonaVelocidad.Amarillo_SoltarAcelerador:
                // Amarillo: Aproximacion o transicion en el apex -> Dejar de acelerar / mantener velocidad optima
                if (accel >= -0.35f && accel <= 0.35f)
                {
                    float cercaniaVel = 1.0f - Mathf.Clamp01(Mathf.Abs(velocidadActual - eval.velocidadOptima) / 15.0f);
                    AddReward(recompensaColorLinea * Mathf.Lerp(0.6f, 1.0f, cercaniaVel));
                }
                else if (accel > 0.75f && velocidadActual > eval.velocidadOptima + 2.5f)
                {
                    AddReward(-0.4f * recompensaColorLinea);
                }
                break;

            case TrazadaLinea.ZonaVelocidad.Rojo_FrenarODrift:
                // Rojo: Entrada a la curva con velocidad alta -> Frenar y/o hacer Drift para dar la curva por el apex
                bool frenaODriftea = (accel < -0.05f) || (drift && lbc.grounded);
                if (frenaODriftea)
                {
                    float intensidad = 0.0f;
                    if (accel < -0.05f) intensidad += Mathf.Abs(accel) * 0.7f;
                    if (drift && lbc.grounded) intensidad += 0.65f;
                    AddReward(recompensaColorLinea * Mathf.Clamp01(intensidad) * Mathf.Lerp(0.5f, 1.0f, factorCercania));
                }
                else if (accel > 0.4f && velocidadActual > eval.velocidadOptima + 3.0f)
                {
                    AddReward(-0.65f * recompensaColorLinea);
                }
                break;
        }
    }

    private bool EsObstaculo(GameObject obj)
    {
        if (obj == null) return false;
        return (capaObstaculos.value & (1 << obj.layer)) != 0;
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (EsObstaculo(collision.gameObject) || EsObstaculo(collision.collider.gameObject))
        {
            AddReward(penalizacionObstaculo);
            if (terminarEpisodioAlChocar)
            {
                motivoFin = "Choque";
                if (diagnosticoComparativa) Debug.Log("[B-Diag] FIN Choque | t=" + timer.ToString("F1") + " | pos=" + transform.position + " | v=" + rb.linearVelocity.magnitude.ToString("F1"));
                EndEpisode();
            }
        }
    }

    private void OnTriggerEnter(Collider other)
    {
        if (EsMeta(other.gameObject))
        {
            if (tiempoMeta < 0.0f)
            {
                tiempoMeta = timer;
                contadorMetas++;
                AddReward(recompensaMeta + CalcularBonoRapidez(timer));
                if (terminarEpisodioEnMeta)
                {
                    motivoFin = "Meta";
                    EndEpisode();
                }
            }
            return;
        }

        if (other.CompareTag("Waypoint") && !waypointsVisitados.Contains(other))
        {
            waypointsVisitados.Add(other);
            AddReward(recompensaWaypoint);

            if (tiempoPrimerWaypoint < 0.0f) tiempoPrimerWaypoint = timer;
            tiempoUltimoWaypoint = timer;
        }
        else if (EsObstaculo(other.gameObject))
        {
            AddReward(penalizacionObstaculo);
            if (terminarEpisodioAlChocar)
            {
                motivoFin = "Choque";
                if (diagnosticoComparativa) Debug.Log("[B-Diag] FIN Choque | t=" + timer.ToString("F1") + " | pos=" + transform.position + " | v=" + rb.linearVelocity.magnitude.ToString("F1"));
                EndEpisode();
            }
        }
    }

    public override void Heuristic(in ActionBuffers actionsOut)
    {
        var continuousActions = actionsOut.ContinuousActions;
        continuousActions[0] = Input.GetAxis("Horizontal"); // A/D o Flechas
        continuousActions[1] = Input.GetAxis("Vertical");   // W/S o Flechas

        bool driftInput = Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.LeftShift) ||
                          (RewindInput.Instance != null && RewindInput.Instance.GetButton(RewindInputActions.DRIFT));

        var discreteActions = actionsOut.DiscreteActions;
        if (discreteActions.Length > 0)
        {
            discreteActions[0] = driftInput ? 1 : 0;
        }
        else if (continuousActions.Length > 2)
        {
            continuousActions[2] = driftInput ? 1.0f : -1.0f;
        }
    }

    private void FixedUpdate()
    {
        timer += Time.fixedDeltaTime;
        if (diagnosticoComparativa && Mathf.Abs(timer - Mathf.Round(timer)) < Time.fixedDeltaTime * 0.5f)
        {
            Debug.Log("[B-Diag] t=" + timer.ToString("F0") + " v=" + rb.linearVelocity.magnitude.ToString("F1") + " accel=" + lbc.myVertical.ToString("F2") + " steer=" + lbc.myHorizontal.ToString("F2") + " drift=" + lbc.myDrift + " pos=" + transform.position);
        }
        distanciaRecorrida += rb.linearVelocity.magnitude * Time.fixedDeltaTime;
        if (lbc.drifting) tiempoDrifteando += Time.fixedDeltaTime;

        int maskSuelo = ~(1 << gameObject.layer);
        bool ruedasEnPista = lbc.grounded &&
                             Physics.Raycast(lbc.fTracksPoint.position, -transform.up, 0.65f, maskSuelo, QueryTriggerInteraction.Ignore) &&
                             Physics.Raycast(lbc.bTracksPoint.position, -transform.up, 0.65f, maskSuelo, QueryTriggerInteraction.Ignore);

        if (!ruedasEnPista)
        {
            lbc.grounded = false;
            tiempoEnAire += Time.fixedDeltaTime;
        }
        else
        {
            tiempoEnAire = 0.0f;
        }

        // Termina el episodio si lleva mas de 0.25s fuera de la pista o en caida libre
        if (timer > 0.5f && (tiempoEnAire > 0.25f || (!ruedasEnPista && rb.linearVelocity.y < -9.5f)))
        {
            AddReward(-2.0f);
            motivoFin = "Caida";
            contadorCaidas++;
            if (diagnosticoComparativa) Debug.Log("[B-Diag] FIN Caida | t=" + timer.ToString("F1") + " | pos=" + transform.position + " | v=" + rb.linearVelocity.magnitude.ToString("F1"));
            EndEpisode();
            return;
        }

        // Termina el episodio si se queda atascado (soportando cuando avanza de espaldas / Fakie tras un 180)
        Vector3 localVel = transform.InverseTransformDirection(rb.linearVelocity);
        float forwardSpeed = (lbc.dirDot < -0.1f || lbc.doOneEighty) ? Mathf.Abs(localVel.z) : localVel.z;
        if (timer > 1.0f && forwardSpeed < 1.0f)
        {
            tiempoSinAvanzar += Time.fixedDeltaTime;
            if (tiempoSinAvanzar > 2.0f)
            {
                AddReward(-1.0f);
                motivoFin = "Atascado";
                if (diagnosticoComparativa) Debug.Log("[B-Diag] FIN Atascado | t=" + timer.ToString("F1") + " | pos=" + transform.position + " | v=" + rb.linearVelocity.magnitude.ToString("F1"));
                EndEpisode();
                return;
            }
        }
        else
        {
            tiempoSinAvanzar = 0.0f;
        }
    }

    // Envia las metricas de tiempo del episodio a TensorBoard (seccion "Tanuki/...").
    // Los tiempos son en segundos de simulacion, no dependen del time_scale.
    private void RegistrarMetricasEpisodio()
    {
        episodioEnCurso = false;
        if (stats == null || timer <= 0.0f) return;

        int visitados = waypointsVisitados.Count;

        // Tiempo
        stats.Add("Tanuki/Tiempo/Duracion Episodio (s)", timer);
        stats.Add("Tanuki/Tiempo/Porcentaje en Drift", tiempoDrifteando / timer);
        if (tiempoPrimerWaypoint >= 0.0f)
            stats.Add("Tanuki/Tiempo/Primer Waypoint (s)", tiempoPrimerWaypoint);
        if (visitados > 1)
            stats.Add("Tanuki/Tiempo/Promedio entre Waypoints (s)",
                      (tiempoUltimoWaypoint - tiempoPrimerWaypoint) / (visitados - 1));
        if (tiempoMeta >= 0.0f)
            stats.Add("Tanuki/Tiempo/Llegada a Meta (s)", tiempoMeta);

        // Progreso
        stats.Add("Tanuki/Progreso/Waypoints Visitados", visitados);
        stats.Add("Tanuki/Progreso/Waypoints por Segundo", visitados / timer);
        stats.Add("Tanuki/Progreso/Velocidad Promedio (m/s)", distanciaRecorrida / timer);

        // Como termino el episodio (el promedio da la tasa de cada motivo)
        stats.Add("Tanuki/Fin/Choque", motivoFin == "Choque" ? 1.0f : 0.0f);
        stats.Add("Tanuki/Fin/Caida", motivoFin == "Caida" ? 1.0f : 0.0f);
        stats.Add("Tanuki/Fin/Atascado", motivoFin == "Atascado" ? 1.0f : 0.0f);
        stats.Add("Tanuki/Fin/MaxStep", motivoFin == "MaxStep" ? 1.0f : 0.0f);
        stats.Add("Tanuki/Fin/Llego a Meta", tiempoMeta >= 0.0f ? 1.0f : 0.0f);
    }
}
