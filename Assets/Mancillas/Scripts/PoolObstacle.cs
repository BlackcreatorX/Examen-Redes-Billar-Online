// PoolObstacle.cs -> Colocar en el Prefab del obstáculo 3D (con Collider y NetworkObject)
using Unity.Netcode;

public class PoolObstacle : NetworkBehaviour
{
    private int remainingTurns;

    public void Initialize(int durationTurns)
    {
        remainingTurns = durationTurns;
    }

    public bool TickTurn()
    {
        remainingTurns--;
        return remainingTurns <= 0;
    }
}