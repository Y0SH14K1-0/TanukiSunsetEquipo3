using UnityEditor;
using UnityEngine;
using Unity.InferenceEngine;
using Unity.MLAgents.Policies;

public static class AsignarModeloTanuki
{
    public static void EjecutarBatch()
    {
        ModelAsset bueno = AssetDatabase.LoadAssetAtPath<ModelAsset>("Assets/Resources/TanukiBien.onnx");
        if (bueno == null) { Debug.LogError("[AsignarModelo] No se encontro TanukiBien.onnx"); return; }

        AssetDatabase.TryGetGUIDAndLocalFileIdentifier(bueno, out string guid, out long localId);
        Debug.Log("[AsignarModelo] TanukiBien -> guid=" + guid + " localId=" + localId);

        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Tanuki.prefab");
        if (prefab != null)
        {
            BehaviorParameters bp = prefab.GetComponent<BehaviorParameters>();
            if (bp != null)
            {
                bp.Model = bueno;
                bp.BehaviorType = BehaviorType.Default;
                EditorUtility.SetDirty(bp);
                EditorUtility.SetDirty(prefab);
                PrefabUtility.SavePrefabAsset(prefab);
                Debug.Log("[AsignarModelo] Prefab actualizado -> " + (bp.Model != null ? bp.Model.name : "NULL"));
            }
        }

        foreach (string escena in new[] { "Assets/Scenes/Comparativa_B_Tanuki03.unity", "Assets/Scenes/Comparativa_A_Geometrica.unity" })
        {
            var s = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(escena, UnityEditor.SceneManagement.OpenSceneMode.Single);
            ModoComparativa[] modos = Object.FindObjectsByType<ModoComparativa>(FindObjectsSortMode.None);
            foreach (var m in modos) { m.modeloB = bueno; EditorUtility.SetDirty(m); }
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(s);
            UnityEditor.SceneManagement.EditorSceneManager.SaveScene(s);
            Debug.Log("[AsignarModelo] Escena " + escena + " guardada con modeloB=" + (modos.Length > 0 ? modos[0].modeloB?.name : "sin ModoComparativa"));
        }

        AssetDatabase.SaveAssets();
        Debug.Log("[AsignarModelo] FIN");
    }
}
