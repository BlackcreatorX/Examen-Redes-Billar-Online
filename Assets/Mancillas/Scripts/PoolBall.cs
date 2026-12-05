// PoolBall.cs -> Colocar en cada bola 3D (con Rigidbody, SphereCollider, NetworkObject y NetworkTransform)
using Unity.Netcode;

public class PoolBall : NetworkBehaviour
{
    public BallType Type;
}