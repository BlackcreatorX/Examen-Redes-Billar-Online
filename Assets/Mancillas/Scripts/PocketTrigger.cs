using Unity.Netcode;
using UnityEngine;

public class PocketTrigger : MonoBehaviour
{
    private void OnTriggerEnter(Collider other)
    {
        // Solo el servidor procesa las bolas que caen
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;

        if (other.TryGetComponent(out PoolBall ball))
        {
            ObstaclePoolManager.Instance.OnBallPocketed(ball);
        }
    }
}