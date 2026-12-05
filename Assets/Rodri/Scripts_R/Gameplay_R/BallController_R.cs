using UnityEngine;
using Unity.Netcode;

public class BallController_R : NetworkBehaviour
{
    public enum TipoBola
    {
        Blanca,
        Color
    }

    [Header("Configuración de la bola")]
    [SerializeField] private TipoBola tipoBola;

    // Solo el servidor la usa, para devolver la bola a la mesa si se cae.
    private ReaparicionBolas_R reaparicion;

    public TipoBola Tipo
    {
        get { return tipoBola; }
    }

    public bool EsBlanca
    {
        get { return tipoBola == TipoBola.Blanca; }
    }

    public override void OnNetworkSpawn()
    {
        if (IsServer)
        {
            reaparicion = FindFirstObjectByType<ReaparicionBolas_R>();
        }
    }

    private void Update()
    {
        if (!IsServer || !IsSpawned || reaparicion == null)
        {
            return;
        }

        // Si la bola cae por debajo de la mesa, vuelve al juego.
        if (transform.position.y < reaparicion.UmbralCaida)
        {
            reaparicion.Reaparecer(this);
        }
    }

    // Retira la bola de la partida.
    // Solo el servidor puede ejecutar esta acción.
    public void RetirarBola()
    {
        if (!IsServer)
        {
            return;
        }

        if (!IsSpawned)
        {
            return;
        }

        NetworkObject.Despawn(true);
    }
}