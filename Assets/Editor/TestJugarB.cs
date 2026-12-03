using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Unity.MLAgents;

public static class TestJugarB
{
    private static double t0;
    private static double lastLog;
    private static float caidasPrev;
    private static float metasPrev;
    private static TanukiAgent agente;

    public static void EjecutarBatch()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/Comparativa_B_Tanuki03.unity", OpenSceneMode.Single);
        EditorApplication.update += Tick;
        t0 = 0;
        lastLog = -1;
        EditorApplication.isPlaying = true;
        Debug.Log("[TestPlay] Entrando en Play...");
    }

    private static void Tick()
    {
        if (!EditorApplication.isPlaying) return;
        if (t0 <= 0) t0 = Time.realtimeSinceStartup;
        double t = Time.realtimeSinceStartup - t0;
        if (t - lastLog < 2.0) return;
        lastLog = t;

        if (agente == null) agente = Object.FindFirstObjectByType<TanukiAgent>();
        if (agente == null) { Debug.Log("[TestPlay] sin agente"); return; }

        Rigidbody rb = agente.GetComponent<Rigidbody>();
        float v = rb != null ? rb.linearVelocity.magnitude : -1f;
        float caidas = agente.contadorCaidas;
        float metas = agente.contadorMetas;
        Debug.Log(string.Format("[TestPlay] t={0:F1} pos=({1:F1},{2:F1},{3:F1}) v={4:F1} caidas={5} metas={6}",
            t, agente.transform.position.x, agente.transform.position.y, agente.transform.position.z, v, caidas, metas));

        if (t > 60.0)
        {
            Debug.Log("[TestPlay] FIN caidas=" + caidas + " metas=" + metas);
            EditorApplication.update -= Tick;
            EditorApplication.isPlaying = false;
            EditorApplication.delayCall += () => EditorApplication.Exit(0);
        }
    }
}
