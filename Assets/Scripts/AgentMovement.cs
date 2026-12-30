using UnityEngine;
using UnityEngine.AI;

public class AgentMovement : MonoBehaviour
{
    [SerializeField] private Transform destination;

    private NavMeshAgent agent;

    void Start()
    {
        agent = GetComponent<NavMeshAgent>();

        if (agent == null)
        {
            Debug.LogError("NavMeshAgent non trovato!");
            return;
        }

        if (destination == null)
        {
            Debug.LogError("Destinazione non assegnata!");
            return;
        }

        agent.SetDestination(destination.position);
    }
}
