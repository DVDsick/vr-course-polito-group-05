using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

public class A3SceneLoader : MonoBehaviour
{
    [SerializeField] private string[] additiveScenes = { "A2-Environment", "A2-Lighting" };
    [SerializeField] private string activeLightingScene = "A2-Lighting";

    private readonly List<CharacterController> suspendedControllers = new List<CharacterController>();

    private void Awake()
    {
        // If any required scene is not yet loaded, temporarily pause CharacterControllers
        // so the player cannot fall through the floor before A2-Environment finishes loading.
        if (NeedsAnySceneLoad())
        {
            foreach (CharacterController cc in FindObjectsByType<CharacterController>(FindObjectsSortMode.None))
            {
                if (cc != null && cc.enabled)
                {
                    cc.enabled = false;
                    suspendedControllers.Add(cc);
                }
            }
        }
    }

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

        Physics.SyncTransforms();

        foreach (CharacterController cc in suspendedControllers)
        {
            if (cc != null)
            {
                cc.enabled = true;
            }
        }
        suspendedControllers.Clear();
    }

    private bool NeedsAnySceneLoad()
    {
        if (additiveScenes == null) return false;
        foreach (string sceneName in additiveScenes)
        {
            if (string.IsNullOrWhiteSpace(sceneName)) continue;
            Scene existing = SceneManager.GetSceneByName(sceneName);
            if (!existing.IsValid() || !existing.isLoaded) return true;
        }
        return false;
    }
}