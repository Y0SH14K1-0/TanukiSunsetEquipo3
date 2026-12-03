# Comparativa Experimental: Sistema A (Trazada Geometrica) vs. Sistema B (Trazada Basada en Entrenamiento Tanuki.onnx)

## 1. Resumen de Branches y Configuracion

| Branch | Commit / Estado | Contenido |
|---|---|---|
| `tagEnd` | Actualizada en `origin/tagEnd` | Sistema de entrenamiento con metricas TensorBoard, meta (`capaMeta`), tags `Car`/`Obstacle`, trazada base y modelo `Assets/Tanuki.onnx` vinculado nativamente en `Assets/Tanuki.prefab` (`fileID: 5022602860645237092, guid: 429783a9fb9ffba448fe6e7338b51ea3`). |
| `tagEnd-tanuki03-line` | Publicada en `origin/tagEnd-tanuki03-line` | Implementacion completa de la comparativa experimental: **Sistema A** (`TrazadaLinea` + `ConductorTrazadaGeometrica` en `Comparativa_A_Geometrica.unity`) vs. **Sistema B** (`TrazadaEntrenamientoTanuki` + inferencia `Tanuki.onnx` en `Comparativa_B_Tanuki03.unity`), junto con `RegistroComparativa` (cronometro F4/F5/F6 y exportacion CSV). |
| `trazada-linea-proximidad` | Intacta (`0420553`) | Rama original del sistema geometrico conservada sin modificaciones. |

---

## 2. Comparacion Tecnica: Sistema A vs. Sistema B

| Aspecto | Sistema A: Trazada Geometrica (`TrazadaLinea.cs`) | Sistema B: Trazada por Entrenamiento (`TrazadaEntrenamientoTanuki.cs`) |
|---|---|---|
| **Escena de Unity** | `Assets/Scenes/Comparativa_A_Geometrica.unity` | `Assets/Scenes/Comparativa_B_Tanuki03.unity` |
| **Principio de generacion** | **Matematico / Geometrico**: Interpola una curva *Cubic Hermite* por los 3 `Waypoints` de cada curva, proyecta sobre el `MeshCollider` de la pista y resuelve una malla de 41 carriles por Programacion Dinamica (Viterbi) para esquivar obstaculos. | **Rollout Neuronal del Modelo Entrenado (`Tanuki.onnx`)**: Carga la red neuronal en `Unity.InferenceEngine.Worker` y simula el avance de una sonda virtual a traves de la secuencia de `Waypoints` de entrenamiento. En cada paso lanza los 49 rayos de `RayPerceptionSensor` (`obs_0`), arma los tensores apilados (`obs_1`, `obs_2`, `obs_3`) y ejecuta `worker.Schedule()` para que la red neuronal decida `steer`, `accel` y `drift`. |
| **Determinacion de colores (Verde / Amarillo / Rojo)** | Calculada a partir de la curvatura geometrica anticipada ($d\theta/ds$) y la diferencia entre la velocidad actual y la velocidad limite teorica de la curva. | Calculada **directamente de las acciones predichas por la red neuronal `Tanuki.onnx`** en cada punto del rollout: **Verde** cuando la red ordena acelerar (`accelIA > 0`), **Amarillo** cuando modula direccion/acelerador, y **Rojo** cuando la red ordena frenar (`accelIA < 0`), activar `driftIA == true` o girar a fondo. |
| **Seguimiento de la trayectoria** | `ConductorTrazadaGeometrica.cs` conduce el Tanuki siguiendo exclusivamente los puntos y velocidades optimas de `TrazadaLinea` (con `TanukiAgent` desactivado). | `TanukiAgent` ejecuta el modelo `Tanuki.onnx` en modo `InferenceOnly` combinado con el seguimiento activo de la trazada neuronal en `TrazadaEntrenamientoTanuki.FixedUpdate()` (con `TrazadaLinea` completamente desactivado). |
| **Tiempo de inicializacion (verificado en motor Unity 6)** | **0.000 ms** (no requiere cargar pesos neuronales). | **90.368 ms** (carga de `Assets/Tanuki.onnx` con `ModelLoader.Load`, creacion de `Worker` en CPU y 1 inferencia de calentamiento *warm-up*). |
| **Tiempo de generacion de trazada inicial (7 curvas, verificado en Unity 6)** | **18.837 ms** (splines de Hermite + raycasts + programacion dinamica). | **96.285 ms** (**378 inferencias ONNX** ejecutadas con `RayPerceptionSensor.Perceive` de 49 rayos por punto para generar los **378 puntos** de las 7 curvas). |

---

## 3. Arquitectura del Modelo `Assets/Tanuki.onnx` (Verificada)

- **Productor:** PyTorch 2.5.1 (Exportado por ML-Agents 4.2.0, IR v4, Opset 9, 53 nodos en el grafo).
- **Asignacion en Unity:** `m_Model: {fileID: 5022602860645237092, guid: 429783a9fb9ffba448fe6e7338b51ea3, type: 3}`.
- **Entradas del modelo:**
  - `obs_0` (`FLOAT [batch, 245]`): 49 rayos de `SensoresSphereCast` $\times$ 5 valores por rayo (3 tags detectables: `Road`, `Car`, `Obstacle` + flag de miss + fraccion de distancia).
  - `obs_1` (`FLOAT [batch, 96]`): 6 observaciones vectoriales (`sueloIzq`, `sueloDer`, `angularY`, `steerAnterior`, `drifting`, `driftVal`) $\times$ 16 stacks temporales.
  - `obs_2` (`FLOAT [batch, 8]`): `speedZ` normalizada apilada 8 pasos.
  - `obs_3` (`FLOAT [batch, 8]`): `speedX` normalizada apilada 8 pasos.
  - `action_masks` (`FLOAT [batch, 2]`): mascara de la accion discreta de drift.
- **Salidas del modelo:**
  - `continuous_actions` / `deterministic_continuous_actions` (`FLOAT [batch, 2]`): `[0] = steer` (direccion $\in [-1, 1]$), `[1] = accel` (acelerador/freno $\in [-1, 1]$).
  - `discrete_actions` / `deterministic_discrete_actions` (`INT64 [batch, 1]`): `[0] = drift` ($0$ o $1$).

---

## 4. Procedimiento de Medicion Manual con Cronometro y Exportacion CSV

Ambas escenas (`Comparativa_A_Geometrica.unity` y `Comparativa_B_Tanuki03.unity`) comparten exactamente la misma pista, posicion inicial, fisica del vehiculo y el componente `RegistroComparativa.cs`, que muestra un banner en la parte superior izquierda de la pantalla:

1. **Abrir la escena a evaluar:**
   - Para el **Sistema A (Geometrico):** abrir `Assets/Scenes/Comparativa_A_Geometrica.unity` y presionar **Play**.
   - Para el **Sistema B (Entrenamiento Tanuki.onnx):** abrir `Assets/Scenes/Comparativa_B_Tanuki03.unity` y presionar **Play**.
2. **Preparar el inicio (`F4`):**
   - Presionar **`F4`** para colocar al Tanuki exactamente en la posicion de salida con velocidad inicial limpia. El banner mostrara: `REINICIADO - F5 INICIA cronometro`.
3. **Iniciar cronometro manual y registro (`F5`):**
   - Presionar **`F5`** al mismo tiempo que se inicia el cronometro manual. El banner cambiara a: `CRONOMETRO EN CURSO - F6 detiene`.
4. **Finalizacion automatica o manual (`F6`):**
   - El registro se detiene automaticamente al cruzar la **Meta** (capa `end`), al sufrir una **Caida** (> 0.25 s fuera de pista), o manualmente al presionar **`F6`**.
   - El banner mostrara en pantalla el motivo de fin y el tiempo real exacto en segundos (`CORRIDA TERMINADA (...) tiempo real X.XXX s`).
5. **Archivos CSV generados automaticamente:**
   - Ruta: `C:\Users\<usuario>\AppData\LocalLow\DefaultCompany\Retos ITESM 2023\Comparativa\`
   - `resultados_comparativa.csv`: acumula una fila por corrida con todas las metricas de la tabla comparativa (`tiempo_inicializacion_s`, `tiempo_generacion_ms`, `tiempo_real_s`, `tiempo_simulado_s`, `distancia_m`, `velocidad_media_ms`, `desvio_medio_m`, `desvio_max_m`, `colisiones_obstaculo`, `caidas`).
   - `trayectoria_<sistema>_c<corrida>_<fecha>.csv`: contiene todos los puntos $(t, x, y, z, v, \text{desvio})$ muestreados cada `0.1 s`.
