using Unity.Collections;
using Unity.Netcode;

namespace ReyDeLaMesa
{
    public class PartidaRey : NetworkBehaviour
    {
        public static PartidaRey Instancia;

        public NetworkVariable<FixedString64Bytes> ganador = new NetworkVariable<FixedString64Bytes>();

        void Awake()
        {
            Instancia = this;
        }

        void Update()
        {
            if (!IsSpawned || !IsServer || !ganador.Value.IsEmpty) return;
            if (JugadorRey.Todos.Count < 2) return;

            int vivos = 0;
            JugadorRey ultimo = null;
            foreach (var jugador in JugadorRey.Todos)
            {
                if (!jugador.eliminado.Value)
                {
                    vivos++;
                    ultimo = jugador;
                }
            }

            if (vivos == 1)
            {
                ganador.Value = "Gana el Jugador " + (ultimo.OwnerClientId + 1);
            }
            else if (vivos == 0)
            {
                ganador.Value = "Empate";
            }
        }

        public void Reiniciar()
        {
            if (!IsServer) return;

            ganador.Value = default;
            foreach (var jugador in JugadorRey.Todos)
            {
                jugador.Reiniciar();
            }
        }
    }
}
