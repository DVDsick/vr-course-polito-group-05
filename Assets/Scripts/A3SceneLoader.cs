using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

public class A3SceneLoader : MonoBehaviour
{
    [SerializeField] private string[] additiveScenes = { "A2-Environment", "A2-Lighting" };
    [SerializeField] private string activeLightingScene = "A2-Lighting";

    private IEnumerator Start()
    {
        foreach (string sceneName in additiveScenes)
        {
            if (string.IsNullOrWhiteSpace(sceneName))
                continue;

            Scene existing = SceneManager.GetSceneByName(sceneName);
            if (!existing.IsValid() || !existing.isLoaded)
            {
                AsyncOperation loadOp = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Additive);
                if (loadOp != null)
                {
                    while (!loadOp.isDone)
                        yield return null;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(activeLightingScene))
        {
            Scene lightingScene = SceneManager.GetSceneByName(activeLightingScene);
            if (lightingScene.IsValid() && lightingScene.isLoaded)
            {
                SceneManager.SetActiveScene(lightingScene);
            }
        }
    }
}