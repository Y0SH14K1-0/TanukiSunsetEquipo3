# Comparativa de trazadas: A (geometrica) vs B (Tanuki03 / ONNX)

Rama de trabajo: `tagEnd-tanuki03-line` (creada desde `tagEnd`).

Leyenda: **[Verificado]** comprobado con herramientas en esta sesion. **[Pendiente]** requiere Unity/ejecucion. **[Decision]** elegida para el experimento, revisar.

---

## 1. Estado de Git

| Rama | Commit | Contenido |
|---|---|---|
| `main` | 9dccff1 | Base del proyecto |
| `trazada-linea-proximidad` | 0420553 | Sistema A original (no modificada en esta etapa) |
| `tagEnd` | 29152e6 | Entrenamiento + sistema A integrado (incluye `Tanuki.onnx`, `Tanuki 1.onnx`, `Prefab/Tanuki.onnx` de NatAvvi, commit 1996865) |
| `tagEnd-tanuki03-line` | nueva | Sistema B experimental + herramientas de medicion |

- `tagEnd` se actualizo con fast-forward desde `origin/tagEnd` (no se reescribio historial).
- Los cambios locales sin commit (`.vscode/settings.json`) se conservaron. Un stash (`stash@{0}`) guarda una copia del JSON de timers que puede borrarse.

---

## 2. Analisis de los modelos ONNX

### 2.1 Donde estan

**[Verificado]** `tanuki03.onnx` **no existe** en ninguna rama, ni en el historial de git, ni en Documentos/Descargas/Escritorio. Los modelos disponibles son:

| Archivo en tagEnd | SHA-256 (inicio) | Notas |
|---|---|---|
| `Assets/Tanuki.onnx` | d668a999613fe1c0 | Candidato por defecto (nombre mas cercano) |
| `Assets/Tanuki 1.onnx` | cc03b72331232a38 | Pesos distintos al anterior |
| `Assets/Prefab/Tanuki.onnx` | d4c1aabce8456e1d | Pesos distintos a los dos anteriores |

**[Verificado]** El prefab `Assets/Tanuki.prefab` tiene `m_Model: {fileID: 0}`: **ningun modelo esta asignado**, y tampoco hay referencias en la escena. No hay YAML de configuracion de entrenamiento ni carpeta `results/` en el repositorio, asi que los hiperparametros y el run-id de estos modelos son desconocidos.

> **Pregunta abierta:** confirma cual de los tres archivos corresponde a `tanuki03.onnx` (o pasame el archivo). Mientras tanto, la guia usa `Assets/Tanuki.onnx` como ejemplo.

### 2.2 Entradas y salidas

**[Verificado]** Inspeccion con `onnx` (Python) y ejecucion con `onnxruntime` (CPU) de los tres archivos:

| Tensor | Forma | Interpretacion |
|---|---|---|
| `obs_0` | [batch, 245] | RayPerceptionSensor: 49 rayos x (3 tags + 2). Coincide con `m_DetectableTags = Road, Car, Obstacle` (24 rayos por lado + 1) |
| `obs_1` | [batch, 96] | Vector de 6 observaciones x 16 apilamientos (`NumStackedVectorObservations = 16`) |
| `obs_2` | [batch, 8] | `speedZ` apilado 8 veces |
| `obs_3` | [batch, 8] | `speedX` apilado 8 veces |
| `action_masks` | [batch, 2] | Rama discreta de tamano 2 (drift on/off) |
| `continuous_actions` | [batch, 2] | Direccion y aceleracion |
| `discrete_actions` | [batch, 1] int64 | Drift (0/1) |

**[Verificado]** Los tres modelos cargan en ONNX Runtime y devuelven las formas esperadas. Con entrada en cero dan acciones distintas entre si, lo que confirma que son checkpoints diferentes.

Conclusion: la arquitectura del modelo coincide con el `TanukiAgent` actual de `tagEnd` (observaciones y sensores). **Cualquier cambio en esos sensores o en el numero de tags invalida el modelo.**

**[Verificado parcial]** Esto se verifico en Python, no dentro de Unity. Que Unity Inference Engine importe y ejecute el modelo sigue **[Pendiente]**.

### 2.3 Que comportamiento produce el modelo

- El modelo **controla directamente** el vehiculo: recibe observaciones y devuelve direccion, aceleracion y drift. **No produce coordenadas ni waypoints.**
- Por eso la trayectoria de B debe **registrarse** a partir de las posiciones que el vehiculo recorre al ejecutar el modelo. No se calcula de antemano.
- La funcion de recompensa con la que se entreno **no se puede confirmar**: el codigo actual de `TanukiAgent` puede ser una version posterior al entrenamiento de estos checkpoints. Esto debe confirmarse con quien los entreno.

---

## 3. Sistema A: trazada geometrica (referencia, sin cambios de comportamiento)

El algoritmo no se modifico. Esta descrito en `Docs/SistemaTrazada_Tanuki.md` (seccion 2). Resumen de lo que usa:

- Waypoints de cada curva, geometria de la pista (raycasts), obstaculos de la curva y velocidades optimas por curvatura.
- **Solo genera trazada en curvas.** En rectas no existe linea: el diseno geometrico no define rectas.

Para que A pueda *seguir* su trazada de forma autonoma, se agrego `ConductorTrazadaGeometrica`. **[Decision]** Es un controlador minimo que usa unicamente `TrazadaLinea.EvaluarAgente` (giro hacia el punto objetivo, aceleracion/frenado segun la velocidad optima y drift en zona roja). No optimiza la trazada.

---

## 4. Sistema B: trayectoria generada por el modelo

- El agente se ejecuta en modo `InferenceOnly` con el modelo asignado. ML-Agents le pide decisiones y el vehiculo se mueve con esas acciones.
- `RegistroComparativa` guarda las posiciones que el vehiculo recorre (muestreo cada 0.1 s de simulacion). Esa lista es la trayectoria de B.
- B no usa `TrazadaLinea`: se desactiva con `RoadGenerator.activarTrazadaLinea = false` y `TanukiAgent.usarTrazadaGeometrica = false`.
- La **visualizacion** de B es la linea que dibuja `RegistroComparativa` (color `colorTrayectoria`), independiente de la trazada geometrica.

---

## 5. Scripts nuevos y cambios en scripts existentes

| Archivo | Tipo | Funcion |
|---|---|---|
| `Assets/Scripts/Comparativa/RegistroComparativa.cs` | Nuevo, compartido | Cronometro con teclas, muestreo de posiciones, CSV. No calcula trayectorias. |
| `Assets/Scripts/Comparativa/ConductorTrazadaGeometrica.cs` | Nuevo, **solo A** | Conduce con la trazada geometrica. Desactiva el agente ML en su objeto. |
| `Assets/TanukiAgent.cs` | Modificado (compatible) | `usarTrazadaGeometrica` (por defecto `true`), `tiempoPrimeraAccion`, `contadorCaidas`, `contadorMetas`. Sin cambios de comportamiento si no se tocan los valores. |
| `Assets/Scripts/RoadGenerator/TrazadaLinea.cs` | Modificado (compatible) | `ultimoTiempoGeneracionMs`: tiempo de generacion de la trazada geometrica. |

> **[Decision]** `ConductorTrazadaGeometrica` esta en esta rama porque la comparacion se ejecuta desde aqui. Si quieres que A permanezca aislado, muevelo a una rama separada antes de publicar.

---

## 6. Condiciones de comparacion

Ambas escenas deben ser identicas salvo la configuracion de la seccion 7.

- Misma pista (`Gameplay_ITESM_Retos`) y mismo punto de partida (posicion inicial del Tanuki).
- Mismo prefab `Tanuki.prefab`, misma fisica (mismo `Rigidbody` y `LongBoardControls`), mismo `timeScale` (1.0 en ejecucion manual).
- Mismos parametros de `TrazadaLinea` para la referencia de medicion (`mostrarLinea` solo afecta al dibujo).

**Tiempos separados:**
- **Generacion de trayectoria:** A = tiempo medido de `ReconstruirTrazada` (ms). B = no hay generacion previa; la trayectoria surge al conducir.
- **Inicializacion:** B = tiempo desde el inicio de la escena hasta la primera accion del modelo (`tiempoPrimeraAccion`). A = 0.
- **Recorrido:** tiempo real con el cronometro manual (F5 a F6 o meta), y tiempo simulado en el CSV.

---

## 7. Configuracion en Unity [Pendiente de aplicar]

No se modificaron escenas ni prefabs de esta rama: eso requiere Unity abierto y ejecutar la prueba. Los valores exactos son:

### 7.1 Escena A (geometrico)
1. GameObject `RoadGenerator`: `TrazadaLinea` activo, `activarTrazadaLinea = true`.
2. Tanuki (instancia en escena):
   - `TanukiAgent`: **desactivado** (el controlador lo desactiva en `Awake`; tambien conviene desmarcarlo en el Inspector).
   - Agregar `ConductorTrazadaGeometrica` (aceleracion 0.8, frenado -0.8, drift en rojo activo).
   - Agregar `RegistroComparativa`: `sistema = A_Geometrica`.
3. `TrazadaLinea`: `mostrarLinea = true` (para verla durante la prueba) o `false` si se quiere ocultar.

### 7.2 Escena B (Tanuki03)
1. GameObject `RoadGenerator`: `activarTrazadaLinea = false` (B no genera trazada geometrica).
2. Tanuki (instancia en escena):
   - `TanukiAgent`: `usarTrazadaGeometrica = false`; `BehaviorType = InferenceOnly`; `Model = <modelo elegido>`.
   - `BehaviorParameters`: `VectorObservationSize = 6`, `NumStackedVectorObservations = 16`, 2 acciones continuas, rama discreta de tamano 2. **No cambiar** la configuracion de `RayPerceptionSensorComponent3D` (`m_DetectableTags`, 24 rayos).
   - `DecisionRequester`: `DecisionPeriod = 5` (igual que en entrenamiento).
   - Agregar `RegistroComparativa`: `sistema = B_Tanuki03`.
   - **No** agregar `ConductorTrazadaGeometrica`.

### 7.3 Parametros de `RegistroComparativa` (ambas escenas)
| Parametro | Valor |
|---|---|
| `teclaIniciar` / `teclaDetener` / `teclaReiniciar` | F5 / F6 / F4 |
| `intervaloMuestreo` | 0.1 s |
| `tiempoMaximoCorrida` | 180 s |
| `numeroCorrida` | Cambiar en cada repeticion (1 a 5) |

---

## 8. Procedimiento de prueba (cronometro manual)

1. Abrir la escena (A o B). Esperar a que termine la carga.
2. **F4** para reiniciar desde el punto de partida.
3. Preparar el cronometro. **F5** inicia la corrida y el registro al mismo tiempo.
4. Dejar correr hasta la meta, una caida o el tiempo maximo. Para detener manualmente: **F6**.
5. Anotar el tiempo del cronometro y comparar con `tiempo_real_s` del CSV.
6. Repetir 5 veces por sistema, cambiando `numeroCorrida` (1 a 5). Alternar A y B para no sesgar por cansancio.

**Donde quedan los resultados:** `C:\Users\<usuario>\AppData\LocalLow\DefaultCompany\Retos ITESM 2023\Comparativa\`
- `resultados_comparativa.csv`: una fila por corrida (separador `;`, decimales con punto).
- `trayectoria_<sistema>_c<n>_<fecha>.csv`: una fila por muestra (tiempo, x, y, z, velocidad, desvio).

### Columnas de `resultados_comparativa.csv`
`fecha; sistema; corrida; motivo; completo; tiempo_inicializacion_s; tiempo_generacion_ms; tiempo_real_s; tiempo_simulado_s; distancia_m; velocidad_media_ms; desvio_medio_m; desvio_max_m; colisiones_obstaculo; caidas; muestras`

- `motivo`: `meta`, `caida`, `manual`, `tiempo maximo` o `reinicio`.
- `desvio`: distancia horizontal al waypoint mas cercano. Es la **misma referencia para A y B** (no usa `TrazadaLinea`).

---

## 9. Validacion realizada y pendiente

| Verificacion | Estado |
|---|---|
| Modelos ONNX presentes y con la forma de entrada/salida esperada | **[Verificado]** (Python, onnx) |
| Modelos cargan y ejecutan en ONNX Runtime | **[Verificado]** (CPU, entrada cero) |
| El prefab tiene algun modelo asignado | **[Verificado]**: ninguno |
| Compilacion C# de los scripts nuevos y modificados | **[Verificado]** (`dotnet build`, 0 errores) |
| El modelo se importa en Unity (Inference Engine) | **[Pendiente]** |
| Las observaciones del agente coinciden con las del modelo en runtime | **[Pendiente]** (solo verificado por forma de tensores) |
| Tanuki ejecuta las acciones del modelo y registra posiciones | **[Pendiente]** |
| Trayectoria visualizada = recorrido real | **[Pendiente]** |
| Build/prueba de cronometro en Unity | **[Pendiente]**: Unity tenia el proyecto abierto (PID 26076) |
| Escena A y B configuradas | **[Pendiente]** (seccion 7) |

**No se afirma que los sistemas funcionen** hasta completar la prueba en Unity.

---

## 10. Riesgos y prerequisitos para una comparacion valida

- **R1 (bloqueante): el esquive de la trazada A mueve los transforms de los `Waypoint`.** Como `desvio` usa esos waypoints como referencia, en A el propio algoritmo cambia la referencia de medicion entre corridas. Antes de comparar hay que corregirlo (guardar posiciones originales una vez, o usar objetos auxiliares). Esto aun no esta implementado.
- **R2:** el modelo no fue entrenado (que sepamos) con la misma funcion de recompensa actual. Si la version cambio, B puede comportarse distinto a lo que se espera.
- **R3:** `ConductorTrazadaGeometrica` solo conduce hacia adelante (no contempla Fakie) y no esta optimizado. Es un controlador de referencia, no el mejor posible para A.
- **R4:** la caida en B se toma del contador de `TanukiAgent`. Si el agente reinicia el episodio en el mismo frame, el registro depende del orden de ejecucion de Unity. Por eso se usa el contador y no un temporizador propio.
- **R5:** A y B se miden con la misma referencia (waypoints) pero solo A tiene trazada que seguir en curvas. En rectas, A no tiene referencia geometrica.
- **R6:** mientras B use el modelo, el tiempo de inicializacion incluye la carga del modelo: se mide por separado, pero no es comparable con el de A.

---

## 11. Conclusiones preliminares (sin datos aun)

- **Posible ventaja de A:** es determinista, no depende de un modelo, y la trazada es explicable. Limitacion: solo cubre curvas y no aprende de la conduccion.
- **Posible ventaja de B:** puede aprender comportamientos que una geometria fija no captura (correccion de direccion, uso del ancho de la pista). Limitacion: depende de la version del entrenamiento, no genera una trayectoria de referencia explicita y es sensible a cualquier cambio en sensores u observaciones.
- **Pruebas que faltan:** (1) corregir R1 y repetir la medicion de referencia; (2) 5 corridas por sistema en la misma pista; (3) confirmar cual es `tanuki03.onnx` y su funcion de recompensa; (4) comparar tiempo de vuelta, caidas y colisiones con promedio y dispersion (no una sola corrida).
