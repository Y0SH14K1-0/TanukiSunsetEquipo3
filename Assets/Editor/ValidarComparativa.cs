using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Unity.InferenceEngine;

public static class ValidarComparativa
{
    public static void EjecutarBatch()
    {
        // 1. Escenas de la comparativa
        foreach (string ruta in new[] { "Assets/Scenes/Comparativa_A_Geometrica.unity", "Assets/Scenes/Comparativa_B_Tanuki03.unity" })
        {
            Scene e = EditorSceneManager.OpenScene(ruta, OpenSceneMode.Single);
            int perdidos = 0;
            foreach (GameObject go in e.GetRootGameObjects())
                foreach (Component c in go.GetComponentsInChildren<Component>(true))
                    if (c == null) perdidos++;
            Debug.Log("[Validar] " + ruta + " | componentes perdidos: " + perdidos);
        }

        // 2. Modelo del Sistema B
        ModelAsset mRes = Resources.Load<ModelAsset>("TanukiBien");
        Debug.Log("[Validar] Resources/TanukiBien -> " + (mRes != null ? mRes.name : "NULL"));

        ModelAsset mPath = AssetDatabase.LoadAssetAtPath<ModelAsset>("Assets/Resources/TanukiBien.onnx");
        Debug.Log("[Validar] Assets/Resources/TanukiBien.onnx -> " + (mPath != null ? mPath.name : "NULL"));

        ModelAsset mOld = AssetDatabase.LoadAssetAtPath<ModelAsset>("Assets/Tanuki.onnx");
        Debug.Log("[Validar] Assets/Tanuki.onnx -> " + (mOld != null ? mOld.name : "NULL"));

        // 3. Inferencia real con Unity InferenceEngine
        var pruebas = new System.Collections.Generic.List<(string nombre, ModelAsset modelo)>
        {
            ("TanukiBien", mRes),
            ("Tanuki", mOld)
        };
        foreach (var par in pruebas)
        {
            ModelAsset m = par.modelo;
            if (m == null) { Debug.Log("[Validar] " + par.nombre + ": SIN MODELO"); continue; }
            try
            {
                var modelo = ModelLoader.Load(m);
                using var worker = new Worker(modelo, BackendType.CPU);
                using var o0 = new Tensor<float>(new TensorShape(1, 245));
                using var o1 = new Tensor<float>(new TensorShape(1, 96));
                using var o2 = new Tensor<float>(new TensorShape(1, 8));
                using var o3 = new Tensor<float>(new TensorShape(1, 8));
                using var mk = new Tensor<float>(new TensorShape(1, 2), new float[] { 1f, 1f });
                worker.SetInput("obs_0", o0);
                worker.SetInput("obs_1", o1);
                worker.SetInput("obs_2", o2);
                worker.SetInput("obs_3", o3);
                worker.SetInput("action_masks", mk);
                worker.Schedule();
                var cont = worker.PeekOutput("continuous_actions") as Tensor<float>;
                var disc = worker.PeekOutput("discrete_actions") as Tensor<int>;
                if (cont != null) cont.CompleteAllPendingOperations();
                if (disc != null) disc.CompleteAllPendingOperations();
                Debug.Log(string.Format("[Validar] {0}: INFERENCIA OK | steer={1:F3} accel={2:F3} drift={3}",
                    par.nombre, cont != null ? cont[0, 0] : 0f, cont != null ? cont[0, 1] : 0f, disc != null ? disc[0, 0] : -1));
            }
            catch (Exception ex)
            {
                Debug.LogError("[Validar] " + par.nombre + ": FALLO -> " + ex.Message);
            }
        }

        // 4. Modo de la escena B
        Scene eb = EditorSceneManager.OpenScene("Assets/Scenes/Comparativa_B_Tanuki03.unity", OpenSceneMode.Single);
        ModoComparativa[] modos = UnityEngine.Object.FindObjectsByType<ModoComparativa>(FindObjectsSortMode.None);
        foreach (var mc in modos)
            Debug.Log("[Validar] Escena B -> ModoComparativa.modo = " + mc.modo + " | modeloB = " + (mc.modeloB != null ? mc.modeloB.name : "null (usa Resources)"));

        Debug.Log("[Validar] FIN");
    }
}
