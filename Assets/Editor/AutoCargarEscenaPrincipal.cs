#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

[InitializeOnLoad]
public static class AutoCargarEscenaPrincipal
{
    private const string RutaEscenaPrincipal = "Assets/Scenes/Gameplay_ITESM_Retos.unity";

    static AutoCargarEscenaPrincipal()
    {
        EditorApplication.delayCall += VerificarYCargarEscenaPrincipal;
    }

    private static void VerificarYCargarEscenaPrincipal()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode || Application.isBatchMode)
        {
            return;
        }

        AsegurarEscenaEnBuildSettings();

        // Si Unity abrio una escena vacia "Untitled" (comun al clonar o cambiar de rama tras un force-update),
        // cargar automaticamente la escena principal del proyecto.
        Scene escenaActiva = SceneManager.GetActiveScene();
        if (string.IsNullOrEmpty(escenaActiva.path) || !File.Exists(escenaActiva.path))
        {
            if (File.Exists(RutaEscenaPrincipal))
            {
                Debug.Log("[AutoCargarEscenaPrincipal] Cargando automaticamente " + RutaEscenaPrincipal);
                EditorSceneManager.OpenScene(RutaEscenaPrincipal, OpenSceneMode.Single);
            }
        }
    }

    private static void AsegurarEscenaEnBuildSettings()
    {
        if (!File.Exists(RutaEscenaPrincipal)) return;

        var escenas = EditorBuildSettings.scenes;
        for (int i = 0; i < escenas.Length; i++)
        {
            if (escenas[i].path == RutaEscenaPrincipal)
            {
                if (!escenas[i].enabled)
                {
                    escenas[i].enabled = true;
                    EditorBuildSettings.scenes = escenas;
                }
                return;
            }
        }

        var nuevaLista = new EditorBuildSettingsScene[escenas.Length + 1];
        nuevaLista[0] = new EditorBuildSettingsScene(RutaEscenaPrincipal, true);
        for (int i = 0; i < escenas.Length; i++)
        {
            nuevaLista[i + 1] = escenas[i];
        }
        EditorBuildSettings.scenes = nuevaLista;
    }

    [MenuItem("Tanuki Sunset/Abrir Escena Principal (Gameplay_ITESM_Retos)")]
    public static void MenuAbrirEscenaPrincipal()
    {
        if (File.Exists(RutaEscenaPrincipal))
        {
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                EditorSceneManager.OpenScene(RutaEscenaPrincipal, OpenSceneMode.Single);
            }
        }
        else
        {
            Debug.LogError("No se encontro la escena en: " + RutaEscenaPrincipal);
        }
    }

    [MenuItem("Tanuki Sunset/Generar Ejecutable (.exe) para Entrenamiento")]
    public static void MenuGenerarEjecutable()
    {
        ConstruirEjecutableInterno("Build/TanukiSunsetEquipo3.exe");
    }

    public static void ConstruirEjecutableBatch()
    {
        AsegurarEscenaEnBuildSettings();

        // Abrir y guardar la escena con el serializador nativo de Unity para garantizar compatibilidad total
        if (File.Exists(RutaEscenaPrincipal))
        {
            Scene escena = EditorSceneManager.OpenScene(RutaEscenaPrincipal, OpenSceneMode.Single);
            RoadGenerator rg = Object.FindFirstObjectByType<RoadGenerator>();
            if (rg != null)
            {
                TrazadaLinea tl = rg.GetComponent<TrazadaLinea>();
                if (tl == null)
                {
                    tl = rg.gameObject.AddComponent<TrazadaLinea>();
                }
                rg.trazadaLinea = tl;
                rg.activarTrazadaLinea = true;
                EditorUtility.SetDirty(rg);
                EditorUtility.SetDirty(tl);
            }
            EditorSceneManager.MarkSceneDirty(escena);
            EditorSceneManager.SaveScene(escena);
            AssetDatabase.SaveAssets();
        }

        bool exito = ConstruirEjecutableInterno("Build/TanukiSunsetEquipo3.exe");
        if (!exito)
        {
            EditorApplication.Exit(1);
        }
    }

    private static bool ConstruirEjecutableInterno(string rutaSalida)
    {
        string carpeta = Path.GetDirectoryName(rutaSalida);
        if (!string.IsNullOrEmpty(carpeta) && !Directory.Exists(carpeta))
        {
            Directory.CreateDirectory(carpeta);
        }

        BuildPlayerOptions opciones = new BuildPlayerOptions
        {
            scenes = new[] { RutaEscenaPrincipal },
            locationPathName = rutaSalida,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        };

        Debug.Log("[AutoCargarEscenaPrincipal] Iniciando compilacion de " + rutaSalida + "...");
        BuildReport reporte = BuildPipeline.BuildPlayer(opciones);
        BuildSummary resumen = reporte.summary;

        if (resumen.result == BuildResult.Succeeded)
        {
            Debug.Log("[AutoCargarEscenaPrincipal] Build exitoso: " + Path.GetFullPath(rutaSalida) + " (" + resumen.totalSize + " bytes)");
            return true;
        }
        else
        {
            Debug.LogError("[AutoCargarEscenaPrincipal] Error en Build: " + resumen.result + " (Errores: " + resumen.totalErrors + ")");
            return false;
        }
    }
}
#endif
