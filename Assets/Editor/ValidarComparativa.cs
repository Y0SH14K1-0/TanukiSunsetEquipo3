using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Validacion en modo batch: abre cada escena de la comparativa y reporta componentes perdidos.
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
    }
}
