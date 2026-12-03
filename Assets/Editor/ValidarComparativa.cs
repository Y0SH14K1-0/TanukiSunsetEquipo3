using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Unity.MLAgents.Policies;

public static class ValidarComparativa
{
    private static readonly string[] Escenas =
    {
        "Assets/Scenes/Comparativa_A_Geometrica.unity",
        "Assets/Scenes/Comparativa_B_Tanuki03.unity"
    };

    public static void EjecutarBatch()
    {
        foreach (string ruta in Escenas)
        {
            Scene escena = EditorSceneManager.OpenScene(ruta, OpenSceneMode.Single);
            int perdidos = 0;
            foreach (GameObject go in escena.GetRootGameObjects())
            {
                foreach (Component c in go.GetComponentsInChildren<Component>(true))
                {
                    if (c == null) perdidos++;
                }
            }
            Debug.Log("[ValidarComparativa] " + ruta + " abierta | componentes perdidos: " + perdidos);
        }

        // Prueba real en motor de Unity de la generacion de trazada del Sistema A vs Sistema B (Tanuki.onnx)
        ProbarGeneracionEnMotor();
    }

    private static void ProbarGeneracionEnMotor()
    {
        var modelAsset = AssetDatabase.LoadAssetAtPath<Unity.InferenceEngine.ModelAsset>("Assets/Tanuki.onnx");
        if (modelAsset != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(modelAsset, out string guidReal, out long localIdReal))
        {
            Debug.Log("[ValidarComparativa] Tanuki.onnx cargado con exito -> GUID: " + guidReal + " | localFileID: " + localIdReal);
        }

        // Asignar ModelAsset nativamente al prefab Assets/Tanuki.prefab
        GameObject prefabRoot = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Tanuki.prefab");
        if (prefabRoot != null && modelAsset != null)
        {
            BehaviorParameters bpPrefab = prefabRoot.GetComponent<BehaviorParameters>();
            if (bpPrefab != null)
            {
                bpPrefab.Model = modelAsset;
                EditorUtility.SetDirty(bpPrefab);
                EditorUtility.SetDirty(prefabRoot);
                PrefabUtility.SavePrefabAsset(prefabRoot);
                AssetDatabase.SaveAssets();
            }
        }

        Scene escena = EditorSceneManager.OpenScene("Assets/Scenes/Comparativa_B_Tanuki03.unity", OpenSceneMode.Single);
        RoadGenerator rg = Object.FindFirstObjectByType<RoadGenerator>();
        TanukiAgent agente = Object.FindFirstObjectByType<TanukiAgent>();
        if (rg == null || agente == null)
        {
            Debug.LogError("[ValidarComparativa] No se encontro RoadGenerator o TanukiAgent.");
            return;
        }

        BehaviorParameters bp = agente.GetComponent<BehaviorParameters>();
        Debug.Log("[ValidarComparativa] Modelo asignado en TanukiAgent: " + (bp != null && bp.Model != null ? bp.Model.name : "NULL"));

        // Generar los segmentos de pista iniciales igual que en RoadGenerator.Start()
        var listaSegmentos = new System.Collections.Generic.List<RoadSegment>();
        if (rg.startRoadSegment != null) listaSegmentos.Add(rg.startRoadSegment);
        Transform anchor = rg.startRoadSegment.endPosition.transform;

        if (rg.levelRoadLibraries != null && rg.levelRoadLibraries.Count > 0 && rg.levelRoadLibraries[0].roadSegmentEvents.Count > 0)
        {
            var prefabs = rg.levelRoadLibraries[0].roadSegmentEvents[0].roadPrefab;
            int limite = Mathf.Min(8, prefabs.Count);
            for (int i = 0; i < limite; i++)
            {
                GameObject inst = Object.Instantiate(prefabs[i], anchor.position, anchor.rotation);
                RoadSegment seg = inst.GetComponent<RoadSegment>();
                if (seg != null)
                {
                    listaSegmentos.Add(seg);
                    anchor = seg.endPosition.transform;
                }
            }
        }
        Physics.SyncTransforms();

        // 1. Medir Sistema A (TrazadaLinea geometrica) sobre los mismos segmentos
        TrazadaLinea trazadaA = rg.GetComponent<TrazadaLinea>();
        if (trazadaA == null) trazadaA = rg.gameObject.AddComponent<TrazadaLinea>();
        trazadaA.objetivoVisualizacion = agente.transform;
        trazadaA.ReconstruirTrazada(listaSegmentos);
        Debug.Log(string.Format(
            "[ValidarComparativa] SISTEMA A (Geometrica) -> Tiempo generacion: {0:F3} ms | TieneTrazadaValida: {1}",
            trazadaA.ultimoTiempoGeneracionMs,
            trazadaA.TieneTrazadaValida
        ));

        // 2. Medir Sistema B (TrazadaEntrenamientoTanuki con modelo Tanuki.onnx) sobre los mismos segmentos
        TrazadaEntrenamientoTanuki trazadaB = rg.GetComponent<TrazadaEntrenamientoTanuki>();
        if (trazadaB == null) trazadaB = rg.gameObject.AddComponent<TrazadaEntrenamientoTanuki>();
        trazadaB.objetivoVisualizacion = agente.transform;
        if (bp != null) trazadaB.modeloOnnx = bp.Model;
        trazadaB.InicializarModeloYSensor();

        // Inyectar los segmentos en RoadGenerator mediante reflexion para probar ReconstruirTrazadaConModelo
        var fieldQueue = typeof(RoadGenerator).GetField("roadQueue", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        if (fieldQueue != null)
        {
            var q = new System.Collections.Generic.Queue<RoadSegment>(listaSegmentos);
            fieldQueue.SetValue(rg, q);
        }

        trazadaB.ReconstruirTrazadaConModelo();
        Debug.Log(string.Format(
            "[ValidarComparativa] SISTEMA B (Tanuki.onnx) -> Inicializacion ONNX: {0:F3} ms | Tiempo generacion rollout IA: {1:F3} ms | Inferencias ONNX ejecutadas: {2} | Curvas generadas: {3} | Puntos totales IA: {4}",
            trazadaB.tiempoInicializacionModeloMs,
            trazadaB.ultimoTiempoGeneracionMs,
            trazadaB.inferenciasEjecutadasEnGeneracion,
            trazadaB.CantidadTramosGenerados,
            trazadaB.ObtenerTotalPuntosGenerados()
        ));
    }
}
