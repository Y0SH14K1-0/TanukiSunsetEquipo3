# Sistema de trazada optima de Tanuki (branch tagEnd)

Este documento describe como funciona el sistema de trazada, que componentes participan, como se relaciona con el entrenamiento de ML-Agents y como reconstruirlo a mano en otra branch sin depender de OpenCode.

Leyenda de estado:
- **[Existe]** ya estaba en el proyecto antes de esta integracion.
- **[Integrado]** llego desde la branch `trazada-linea-proximidad` y se unio a `tagEnd`.
- **[Recomendado]** propuesta que NO esta implementada.

---

## 1. Integracion realizada en tagEnd

| Elemento | Origen | Estado |
|---|---|---|
| `Assets/Scripts/RoadGenerator/TrazadaLinea.cs` (+ `.meta`) | trazada-linea-proximidad | [Integrado] |
| `Assets/Scripts/RoadGenerator/RoadGenerator.cs` (campos y `ActualizarTrazadaLinea`) | trazada-linea-proximidad | [Integrado] |
| `Assets/Scripts/LongBoardControls.cs` (grounded en FixedUpdate, giro 180 sobre la normal) | trazada-linea-proximidad | [Integrado] |
| `Assets/TanukiAgent.cs` (recompensa de trazada + auto-conexion del .exe) | trazada-linea-proximidad | [Integrado] (fusion manual) |
| `Assets/Editor/AutoCargarEscenaPrincipal.cs` | trazada-linea-proximidad | [Integrado] |
| `Assets/Scenes/Gameplay_ITESM_Retos.unity` (componente `TrazadaLinea` en RoadGenerator) | trazada-linea-proximidad | [Integrado] |
| `ProjectSettings/EditorBuildSettings.asset`, `UnityConnectSettings.asset` | trazada-linea-proximidad | [Integrado] |

Conservado de tagEnd sin cambios: metricas de TensorBoard `Tanuki/...`, deteccion de meta (layer `end`), tag `Obstacle`, tags `Car`/`Obstacle` en el sensor del Tanuki, `Straight_TT_Finish.prefab`.

Unico conflicto: `Assets/TanukiAgent.cs`. Se resolvio conservando **ambas** funciones (`EsMeta` de tagEnd y `AplicarRecompensaTrazadaLinea` de la otra branch). Conflicto en `Gameplay_ITESM_Retos_timers.json` (archivo generado por ML-Agents): se tomo la version de tagEnd.

Commits: `4acdbe3` (merge) sobre `c8f57cb` de tagEnd. `git diff c8f57cb HEAD` no elimina ningun archivo.

---

## 2. Como funciona el sistema

### 2.1 Respuestas directas

**Como se genera la trazada?** Es **geometrica**. `TrazadaLinea` no lee ningun modelo ni dato de entrenamiento. Usa:
1. Las posiciones de los 3 `Waypoint` de cada curva (entrada, apex, salida).
2. Raycasts hacia abajo contra la capa/tag `Road` para proyectar sobre el asfalto.
3. Los colliders de obstaculos (tag `Car` o capa `Obstacle`) dentro de la curva.
4. Los datos del personaje en tiempo real (posicion, velocidad, input de giro, acelerador, drift) **solo** para elegir colores y severidad.

Verificado en codigo: `TrazadaLinea.cs` no contiene ninguna referencia a `Unity.MLAgents`, `Academy`, `Policy` ni modelos ONNX.

**La trazada es estatica o puede cambiar?** La **forma** (la curva sobre el asfalto y el esquive de obstaculos) es **estatica por curva**: se calcula al construir el segmento. Lo que **si cambia en tiempo real** es:
- el color de cada punto (Verde / Amarillo / Rojo), segun velocidad, desvio lateral, angulo de error respecto al apex, acelerador y drift;
- un ligero desplazamiento lateral de la cinta hacia la posicion actual del personaje, que se desvanece en ~9 m (`factorConvergenciaEntrada`).

Es decir: **la trazada no se re-optimiza a partir de como maneja el jugador**. Esto es una limitacion real frente a lo que pediste originalmente (ver seccion 6).

**Como identifica el personaje el recorrido?** No lo "identifica" por aprendizaje. Usa `objetivoVisualizacion` (el transform del Tanuki que se ve en la escena) y su `Rigidbody` y `LongBoardControls`. Si no esta asignado, `AsegurarObjetivoVisualizacion()` busca primero un `TanukiAgent` con `visualizar = true`, luego `TanukiTestRoot.longBoardControls`, y como ultimo recurso el primer `TanukiAgent`.

**Que informacion usa para calcular puntos?**
- `Transform.position` de los hijos con tag `Waypoint`.
- `RoadSegment.transform` y `RoadSegment.endPosition` (hijo `RoadEnd`) para saber inicio y fin del segmento.
- `Physics.RaycastAll` (distancia 28 m) contra la mascara de pista (capas 0 y 6).
- Colliders de obstaculos: `BoxCollider` (distancia OBB) y `MeshCollider` convexo (`ClosestPoint`).

**Que funcion cumple el entrenamiento?** **Ninguna en la generacion de la trazada.** El entrenamiento consume la trazada: `TanukiAgent.AplicarRecompensaTrazadaLinea` le da recompensa por seguir la linea, girar hacia el apex y responder al color. El agente aprende a obedecer la trazada; la trazada no aprende nada.

**Sin entrenamiento previo, el sistema funciona?** **Si.** La linea, los colores, el esquive y el dibujo funcionan con el personaje manejado a mano (`Heuristic` o teclado). El entrenamiento solo es necesario para que el **agente** siga la linea; no es requisito para que el **jugador** la vea.

Limitacion importante del "sin entrenamiento": `TanukiAgent` se ejecuta como agente pero, sin modelo, la linea sigue dibujandose igual porque depende de `TanukiTestRoot` o del transform asignado, no del modelo.

### 2.2 Flujo de ejecucion

1. `RoadGenerator.Start()` crea la pista inicial y llama `ActualizarTrazadaLinea()`.
2. Cada vez que `SegmentStartTrigger` genera un segmento nuevo, `RoadGenerator.GenerateNextSegment()` vuelve a llamar `ActualizarTrazadaLinea()`.
3. `ActualizarTrazadaLinea()` llama `TrazadaLinea.ReconstruirTrazada(roadQueue)` (todos los segmentos activos, hasta 16).
4. `ReconstruirTrazada`:
   a. Para cada segmento, `EsSegmentoDeCurva` decide si es curva: `RoadEnd` se desvia mas de 10 m en X local **o** gira mas de 20 grados, y tiene al menos 2 waypoints. Las rectas se descartan.
   b. Ordena los waypoints por cercania encadenada desde el inicio del segmento (entrada, apex, salida).
   c. `ConstruirTramoCurva` genera la linea: punto previo a `distanciaAntesDeCurva` metros hacia atras, spline Hermite por los waypoints y un cierre de 2 m.
   d. `ProyectarPuntosCurvaSobrePista` proyecta cada punto sobre el asfalto y lo aleja de los bordes (`margenBordePista`).
   e. `EsquivarObstaculosEnCurva` (si hay obstaculos): mide los limites de asfalto, resuelve un camino optimo con programacion dinamica sobre 41 carriles (+-7.5 m, paso 0.375 m), suaviza y reproyecta, y reposiciona los waypoints afectados (ver riesgo R1).
   f. `CalcularMetricasTramoCurva` calcula distancia acumulada, apex, curvatura local, curvatura anticipada (ventana de 24 m) y velocidad optima (entre `velocidadMaximaRecta` = 45 y `velocidadMinimaCurva` = 15.5).
5. Cada frame, `TrazadaLinea.LateUpdate()`:
   a. `AsegurarObjetivoVisualizacion()` resuelve el personaje a seguir.
   b. `SincronizarDistanciaPreCurva()` reconcilia `distanciaAntesDeCurva`, `distanciaInicioVisualizacion`, `RoadGenerator.distanciaInicioTrazada` y `TanukiAgent.distanciaVisualizacionLinea`; si cambian, reconstruye.
   c. `ActualizarProyeccionCurvaCercana()` busca la curva activa con `IntentarObtenerCurvaEnRango`, arma la malla de cinta con `EvaluarColorPuntoCurvaSegunConduccion` y la muestra.
6. `TanukiAgent.OnActionReceived` llama `AplicarRecompensaTrazadaLinea`, que usa `TrazadaLinea.EvaluarAgente` (misma logica de activacion y color, pero devolviendo numeros para la recompensa).

### 2.3 Variables de distancia: CUIDADO

Verificado en codigo, hay dos distancias distintas:

| Variable | Donde esta | Que controla |
|---|---|---|
| `distanciaAntesDeCurva` (15 m) | TrazadaLinea | **Donde empieza** la geometria de la linea sobre la recta previa. |
| `distanciaAnticipacionAparicion` (18 m) | TrazadaLinea | **Cuando aparece**: el personaje debe estar a <= 18 m del punto de inicio (`rangoPreInicio`). |

Consecuencia: subir solo `distanciaAntesDeCurva` alarga la linea hacia atras, pero no la hace aparecer antes si el personaje sigue fuera de los 18 m. **Para que se vea X metros antes de la curva, sube `distanciaAnticipacionAparicion` al menos a `distanciaAntesDeCurva` + margen.**

Los valores sincronizados (`distanciaVisualizacionLinea` del `TanukiAgent`, `distanciaInicioTrazada` del `RoadGenerator`) solo se copian a `distanciaAntesDeCurva`.

---

## 3. Inventario de componentes

| Componente / script | Ubicacion del archivo | Funcion | Objeto Unity donde va | Dependencias | Configuracion clave |
|---|---|---|---|---|---|
| `RoadGenerator` [Existe + modificado] | `Assets/Scripts/RoadGenerator/RoadGenerator.cs` | Genera segmentos, mantiene `roadQueue`, dispara `ReconstruirTrazada` | GameObject `RoadGenerator` (escena) | `RoadSegment`, `RoadLibrary`, `TrazadaLinea` | `activarTrazadaLinea = 1`, `distanciaInicioTrazada = 15`, `trazadaLinea` asignado |
| `TrazadaLinea` [Integrado] | `Assets/Scripts/RoadGenerator/TrazadaLinea.cs` | Construye la trazada, esquiva obstaculos, colorea, dibuja la malla | Mismo GameObject que `RoadGenerator` (si falta, `ObtenerOCrear` lo agrega) | `RoadSegment`, `TanukiAgent`, `TanukiTestRoot`, `LongBoardControls`, capa Road, capa Obstacle | `distanciaAntesDeCurva = 15`, `distanciaAnticipacionAparicion = 18`, `esquivarObstaculos = true`, `mascaraObstaculos = capa 8`, `objetivoVisualizacion = Tanuki` |
| `RoadSegment` [Existe] | `Assets/Scripts/RoadSegment.cs` | Expone `endPosition` (hijo `RoadEnd`) | Raiz de cada prefab de pista (R_Turn, L_Turn, R_Curve, L_Curve, Straight) | Ninguna | `endPosition` apunta a `RoadEnd` |
| `Waypoint` (prefab) [Existe] | `Assets/Waypoint.prefab` | Cubo invisible que marca entrada/apex/salida | Hijos de cada prefab de curva (3 por curva) | Tag `Waypoint` | Tag `Waypoint`, layer `Ignore Raycast`, BoxCollider `IsTrigger`, MeshRenderer desactivado |
| `SegmentStartTrigger` [Existe] | `Assets/Scripts/SegmentStartTrigger.cs` | Al pasar el Tanuki, pide la siguiente pieza | Hijo de cada pieza de pista | `TanukiTestRoot`, `RoadGenerator` | Tag del Tanuki = `Player` |
| `TanukiTestRoot` [Existe] | `Assets/Scripts/TanukiTestRoot.cs` | Referencias globales (`longBoardControls`, `RoadGenerator`) | GameObject `_ROOT` (escena) | `LongBoardControls`, `RoadGenerator` | Asignar `longBoardControls` y `RoadGenerator` |
| `TanukiAgent` [Existe + modificado] | `Assets/TanukiAgent.cs` | Agente de ML-Agents: observaciones, acciones, recompensas (incluye trazada) | Raiz de `Tanuki.prefab` (y sus instancias `Tanuki (N)`) | `LongBoardControls`, `TrazadaLinea`, `BehaviorParameters` | `distanciaVisualizacionLinea = 15`, `radioToleranciaLinea = 4.5`, `recompensaSeguimientoLinea = 0.006`, `recompensaColorLinea = 0.005` |
| `LongBoardControls` [Existe + modificado] | `Assets/Scripts/LongBoardControls.cs` | Fisica y control de la tabla, `grounded`, giro 180 | Raiz de `Tanuki.prefab` | `Rigidbody`, puntos `fTracksPoint`/`bTracksPoint` | Ruedas en +-0.6 m de raycast |
| `Rigidbody` [Existe] | En `Tanuki.prefab` | Fisica del personaje | Raiz del Tanuki | — | Masa 120, damping lineal 0.01 |
| `DecisionRequester` [Existe] | En `Tanuki.prefab` | Pide decisiones al cerebro cada 5 pasos | Raiz del Tanuki | ML-Agents | `DecisionPeriod = 5` |
| `BehaviorParameters` [Existe] | En `Tanuki.prefab` | Define el comportamiento ML | Raiz del Tanuki | ML-Agents | `m_BehaviorName = Tanuki`, `VectorObservationSize = 6`, 2 acciones continuas |
| `RayPerceptionSensorComponent3D` [Existe] | Hijo `SensoresSphereCast` del Tanuki | Sensores de pista para el agente | Hijo del Tanuki | ML-Agents | `m_DetectableTags = Road, Car, Obstacle`, 24 rayos |
| `AutoCargarEscenaPrincipal` [Integrado] | `Assets/Editor/AutoCargarEscenaPrincipal.cs` | Editor: abre la escena principal y compila el .exe | Solo editor (no es componente) | Ninguna | Menu `Tanuki Sunset` |
| Obstaculos de curva (`Car_4`, `Bus_2`, `Truck`, `SM_Prop_Barrier_01`, `rock_b`, `rock_f`) [Existe] | Prefabs de nivel en `Prefab/Road Segments/Prefs/Levels/Drift/` y `Worlds/Tutorial/Drift/` | Obstaculos que TrazadaLinea esquiva | Hijos de los prefabs de curva | Colliders no trigger | Tag `Car` (vehiculos) y layer `Obstacle` (8) |
| Tags y capas [Existe + ampliado] | `ProjectSettings/TagManager.asset` | Identificacion | — | — | Tags: `Road`, `Waypoint`, `Car`, `Ramp`, `Crab`, `Obstacle`. Capas: 6 `Road`, 7 `Agente`, 8 `Obstacle`, 9 `end` |
| `LineSmoother` [Existe, NO usado] | `Assets/Scripts/LevelSelection/LineSmoother.cs` | Suavizado antiguo sin referencias | — | — | No se usa; se puede eliminar en una limpieza futura |

### 3.1 Respuestas a los puntos 1-8 del pedido

| Funcion | Componente responsable |
|---|---|
| 1. Detectar/interpretar la geometria | `TrazadaLinea.EsSegmentoDeCurva`, `ProyectarPuntosCurvaSobrePista`, `IntentarRaycastPista`, `EsquivarObstaculosEnCurva` |
| 2. Generar waypoints/referencias | Los `Waypoint` de los prefabs (manuales); `TrazadaLinea.ReconstruirTrazada` los ordena |
| 3. Construir la trayectoria | `TrazadaLinea.ConstruirTramoCurva` (Hermite) + `EsquivarObstaculosEnCurva` |
| 4. Direccion y seguimiento | `TrazadaLinea.EvaluarAgente` (angulo de error, tangente objetivo) |
| 5. Controlar el movimiento | `LongBoardControls` (fisica, giro, acelerador); `TanukiAgent.OnActionReceived` (acciones) |
| 6. Evaluar desviaciones | `TrazadaLinea.EvaluarAgente` (`distanciaLateral`, `anguloErrorConduccion`) y `TanukiAgent.AplicarRecompensaTrazadaLinea` |
| 7. Informacion del entrenamiento | `TanukiAgent` (recompensas, `Tanuki/...` en TensorBoard); la trazada **no** la usa como entrada |
| 8. Comunicacion con otros sistemas | `RoadGenerator` -> `TrazadaLinea` (lista de segmentos); `TanukiAgent` -> `TrazadaLinea.Instance`; `TrazadaLinea` -> `LongBoardControls` (solo lectura) |

---

## 4. Guia de implementacion manual (para otra branch)

Requisitos: Unity `6000.3.28f1` (ProjectSettings/ProjectVersion.txt), paquete `com.unity.ml-agents 4.2.0`, Rewired (ya en el proyecto).

**Orden recomendado (no saltarse pasos):**

1. **Tags y capas.** Project Settings > Tags and Layers. Tags: `Waypoint`, `Car`, `Obstacle` (si se usa). Capas: 6 `Road`, 7 `Agente`, 8 `Obstacle`, 9 `end`.
2. **Waypoint.prefab.** Cubo vacio; quitar `MeshRenderer` (o desactivarlo); BoxCollider con `Is Trigger` activo; tag `Waypoint`; layer `Ignore Raycast`.
3. **Prefabs de curva** (R_Turn_02/03/05, L_Turn_01/03/05, R_Curve_01, L_Curve_01 y sus variantes de nivel). Colocar 3 hijos `Waypoint` (entrada, apex, salida) en el orden de avance. Verificar que el orden por cercania desde el inicio sea entrada -> apex -> salida.
4. **RoadSegment.** En la raiz de cada prefab de pista: componente `RoadSegment`; `endPosition` = hijo `RoadEnd` al final del segmento.
5. **Obstaculos.** En prefabs de curva con obstaculos: vehiculos con tag `Car`; todos en layer `Obstacle`; colliders NO trigger.
6. **Copiar TrazadaLinea.cs.** Desde la branch `tagEnd`: `git checkout origin/tagEnd -- Assets/Scripts/RoadGenerator/TrazadaLinea.cs Assets/Scripts/RoadGenerator/TrazadaLinea.cs.meta`. Si no hay OpenCode, este archivo ya contiene toda la logica (ver seccion 2.2).
7. **RoadGenerator.cs.** Agregar:
   - campos: `public bool activarTrazadaLinea = true;`, `public float distanciaInicioTrazada = 15f;`, `public TrazadaLinea trazadaLinea;`
   - en `Start()`, despues de `GenerateInitialRoad()`: `ActualizarTrazadaLinea();`
   - al final de `GenerateNextSegment()` (si no se esta generando la pista inicial): `ActualizarTrazadaLinea();`
   - metodo `ObtenerSegmentosActivos()` que devuelva `roadQueue`
   - metodo `ActualizarTrazadaLinea()` que, si `trazadaLinea` es nulo, llama `TrazadaLinea.ObtenerOCrear(this)`, y luego `ReconstruirTrazada(roadQueue)`.
8. **TanukiAgent.cs.** Agregar:
   - campos de trazada: `distanciaVisualizacionLinea = 15f`, `radioToleranciaLinea = 4.5f`, `recompensaSeguimientoLinea = 0.006f`, `recompensaColorLinea = 0.005f`
   - metodo `AplicarRecompensaTrazadaLinea(steer, accel, drift)` (copiar de tagEnd)
   - en `OnActionReceived`: llamar `AplicarRecompensaTrazadaLinea` despues del drift.
   - en `FixedUpdate`: la comprobacion de ruedas en pista (`ruedasEnPista`) y la caida libre `rb.linearVelocity.y < -9.5f` (copiar de tagEnd).
   - Mantener la funcion `EsMeta` y las metricas de tagEnd.
9. **LongBoardControls.cs.** Agregar la actualizacion de `grounded` dentro de `FixedUpdate` (dos raycasts de 0.6 m con `~(1 << gameObject.layer)`) y la alineacion de `DoOneEighty` con la normal del suelo.
10. **Escena.** En el GameObject `RoadGenerator`: agregar el componente `TrazadaLinea` y asignarlo al campo `trazadaLinea` de `RoadGenerator`.
    - `objetivoVisualizacion` de `TrazadaLinea` = transform del Tanuki de la escena (opcional; si esta vacio se resuelve solo).
    - `mascaraObstaculos` = capa `Obstacle`.
    - `mascaraPista` = capas `Default` y `Road`.
11. **Tanuki.prefab.** En la raiz: `TanukiAgent` (ya existe), con los campos del paso 8. En `RayPerceptionSensorComponent3D` agregar tags `Car` y `Obstacle` a `m_DetectableTags`.
12. **Editor (opcional).** Copiar `Assets/Editor/AutoCargarEscenaPrincipal.cs`.

### 4.1 Parametros que deben quedar configurados

| Parametro | Valor recomendado | Donde |
|---|---|---|
| `distanciaAntesDeCurva` | 15 | TrazadaLinea |
| `distanciaAnticipacionAparicion` | >= distanciaAntesDeCurva + 3 (18 por defecto) | TrazadaLinea |
| `esquivarObstaculos` | true | TrazadaLinea |
| `mascaraObstaculos` | capa 8 (`Obstacle`) | TrazadaLinea |
| `margenSeguridadObstaculo` | 2.45 | TrazadaLinea |
| `velocidadMaximaRecta` / `velocidadMinimaCurva` | 45 / 15.5 | TrazadaLinea |
| `curvaturaMaximaFrenado` | 1.65 | TrazadaLinea |
| `distanciaVisualizacionLinea` | 15 (debe coincidir con `distanciaAntesDeCurva`) | TanukiAgent |
| `radioToleranciaLinea` | 4.5 | TanukiAgent |
| `recompensaSeguimientoLinea` / `recompensaColorLinea` | 0.006 / 0.005 | TanukiAgent |

### 4.2 Como comprobar que funciona

1. **Compilacion:** Consola sin errores rojos tras compilar.
2. **Sin entrenamiento:** Play, maneja a mano hacia una curva. Debe aparecer la cinta sobre el asfalto unos metros antes de la curva; en rectas no debe aparecer nada.
3. **Esquive:** en una curva con `Car_4`/`Bus_2`/`Truck`, la cinta debe rodear el obstaculo (en la vista Scene, los Gizmos muestran la linea).
4. **Colores:** entrar rapido y sin frenar debe dar Rojo; soltar y acelerar al salir debe dar Verde.
5. **Caidas:** salirse de la pista debe reiniciar el episodio en ~0.25 s (con el entrenamiento activo).
6. **Entrenamiento:** `mlagents-learn` y en TensorBoard revisar `Tanuki/Fin/Caida`, `Tanuki/Progreso/Waypoints Visitados` y las recompensas de trazada.

---

## 5. Validacion de esta integracion

| Verificacion | Resultado |
|---|---|
| Merge sin archivos eliminados vs tagEnd | Verificado (`git diff --diff-filter=D` vacio) |
| Conflictos de marcadores en el codigo | Ninguno (verificado) |
| Compilacion C# (`dotnet build Assembly-CSharp.csproj`) | Verificado: 0 errores |
| Dependencias de ML-Agents en TrazadaLinea.cs | Ninguna (verificado) |
| Metricas, meta y tags de tagEnd presentes | Verificado por lectura de codigo y `git grep` |
| Escena y prefabs de tagEnd intactos | Verificado (`git diff` sin cambios en esos archivos) |
| Build de Unity (player) en batch | **No verificado**: Unity Editor estaba abierto con el proyecto (PID 26076) y el modo batch no puede abrirlo. Pendiente de cerrar el Editor y repetir. |
| Ejecucion en Play y entrenamiento completo | **No verificado** en esta sesion. Requiere ejecutar Unity con la escena y `mlagents-learn`. |

---

## 6. Riesgos detectados y recomendaciones (NO implementadas)

- **R1 (importante): acumulacion del esquive sobre los waypoints.** `EsquivarObstaculosEnCurva` mueve `Transform` de los `Waypoint` (paso 7). `ReconstruirTrazada` se llama cada vez que aparece un segmento nuevo y vuelve a leer esas posiciones ya movidas. Por lectura de codigo, el desplazamiento podria acumularse entre reconstrucciones. **No verificado en Unity.** Recomendacion: guardar las posiciones originales la primera vez (diccionario por waypoint) o no mover el transform real y usar objetos auxiliares.
- **R2: los rewards usan los mismos colliders movidos.** Como los `Waypoint` son triggers de recompensa, al moverlos cambia donde el agente recibe `recompensaWaypoint`. Es coherente con el esquive, pero debe decidirse a proposito.
- **R3: la trazada no aprende de la conduccion.** Solo cambian colores y un pequeno desplazamiento. Si se quiere que la linea se adapte al estilo del jugador, hay que recalcular a partir de trayectorias reales (propuesta, no implementada).
- **R4: distancias desacopladas.** Ver seccion 2.3.
- **R5: costo de CPU.** Cada reconstruccion recorre hasta 16 segmentos y, con obstaculos, ejecuta la programacion dinamica (41 carriles) por cada punto. Podria afectar el `timeScale` de entrenamiento; medir antes de aumentar la cantidad de curvas.
- **R6: heuristica de curva.** `EsSegmentoDeCurva` usa umbrales fijos (10 m y 20 grados). Un prefab nuevo con geometria distinta puede clasificarse mal.
- **R7: `LineSmoother.cs` sin uso.** Se puede retirar en una limpieza.

---

## 7. Estado de la compilacion con Unity

- Intento realizado: build en modo batch (`Tanuki Sunset > Generar Ejecutable`) sobre `tagEnd`.
- Resultado: no ejecutado. Unity salio con codigo 1 sin llegar a compilar porque el proyecto ya estaba abierto en el Editor (PID 26076).
- Para completar la validacion: cerrar Unity, guardar cambios pendientes y ejecutar de nuevo el menu o el comando batch. Si el build termina sin errores, la compilacion de Unity queda verificada.
