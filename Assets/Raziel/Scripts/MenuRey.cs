using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

namespace ReyDeLaMesa
{
    public class MenuRey : MonoBehaviour
    {
        public int maxJugadores = 8;
        public ushort puerto = 7777;

        string ip = "127.0.0.1";
        GUIStyle estiloGanador;

        void Start()
        {
            NetworkManager.Singleton.ConnectionApprovalCallback = Aprobar;
        }

        void OnDestroy()
        {
            if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.ConnectionApprovalCallback = null;
            }
        }

        void Aprobar(NetworkManager.ConnectionApprovalRequest solicitud, NetworkManager.ConnectionApprovalResponse respuesta)
        {
            int conectados = NetworkManager.Singleton.ConnectedClientsIds.Count;
            respuesta.Approved = conectados < maxJugadores;
            respuesta.CreatePlayerObject = true;

            float angulo = conectados * Mathf.PI * 2f / maxJugadores;
            respuesta.Position = new Vector3(Mathf.Cos(angulo) * 4f, 0.5f, Mathf.Sin(angulo) * 2.5f);
            respuesta.Rotation = Quaternion.identity;

            if (!respuesta.Approved)
            {
                respuesta.Reason = "Sala llena";
            }
        }

        void OnGUI()
        {
            var red = NetworkManager.Singleton;
            if (red == null) return;

            GUILayout.BeginArea(new Rect(10, 10, 260, 400));

            if (!red.IsClient && !red.IsServer)
            {
                GUILayout.Label("Rey de la Mesa");
                GUILayout.Label("IP del host:");
                ip = GUILayout.TextField(ip);

                if (GUILayout.Button("Crear partida"))
                {
                    red.GetComponent<UnityTransport>().SetConnectionData(ip, puerto, "0.0.0.0");
                    red.StartHost();
                }

                if (GUILayout.Button("Unirse"))
                {
                    red.GetComponent<UnityTransport>().SetConnectionData(ip, puerto);
                    red.StartClient();
                }
            }
            else
            {
                GUILayout.Label("WASD: moverse   Espacio: embestida");

                foreach (var jugador in JugadorRey.Todos)
                {
                    string estado = jugador.eliminado.Value ? "eliminado" : jugador.vidas.Value + " vidas";
                    GUILayout.Label("Jugador " + (jugador.OwnerClientId + 1) + ": " + estado);
                }

                var partida = PartidaRey.Instancia;
                if (red.IsServer && partida != null && GUILayout.Button("Reiniciar"))
                {
                    partida.Reiniciar();
                }

                if (GUILayout.Button("Salir"))
                {
                    red.Shutdown();
                }
            }

            GUILayout.EndArea();

            var p = PartidaRey.Instancia;
            if (p != null && p.IsSpawned && !p.ganador.Value.IsEmpty)
            {
                if (estiloGanador == null)
                {
                    estiloGanador = new GUIStyle(GUI.skin.label) { fontSize = 40, alignment = TextAnchor.MiddleCenter };
                    estiloGanador.normal.textColor = Color.white;
                }
                GUI.Label(new Rect(0, 0, Screen.width, Screen.height), p.ganador.Value.ToString(), estiloGanador);
            }
        }
    }
}
