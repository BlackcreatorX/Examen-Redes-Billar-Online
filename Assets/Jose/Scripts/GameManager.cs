using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

namespace BolaCaliente
{
    /// <summary>
    /// Menu de conexion (Host / Cliente / Servidor), limite de 8 jugadores,
    /// vidas, temporizador y mensajes. Va en el mismo GameObject que el NetworkManager.
    /// </summary>
    public class GameManager : MonoBehaviour
    {
        public const int MaxPlayers = 8;

        static readonly List<string> messages = new List<string>();

        string ip = "127.0.0.1";
        string port = "7777";
        string status = "";

        public static void AddMessage(string msg)
        {
            messages.Add(msg);
            if (messages.Count > 5) messages.RemoveAt(0);
        }

        void Start()
        {
            var nm = NetworkManager.Singleton;
            nm.NetworkConfig.ConnectionApproval = true;      // necesario para limitar jugadores
            nm.ConnectionApprovalCallback = ApprovalCheck;
            nm.OnClientDisconnectCallback += OnClientDisconnect;
        }

        // El servidor decide si acepta a quien se conecta.
        void ApprovalCheck(NetworkManager.ConnectionApprovalRequest request,
                           NetworkManager.ConnectionApprovalResponse response)
        {
            bool hayLugar = NetworkManager.Singleton.ConnectedClientsIds.Count < MaxPlayers;
            response.Approved = hayLugar;
            response.CreatePlayerObject = hayLugar;
            response.Pending = false;
        }

        void OnClientDisconnect(ulong clientId)
        {
            var nm = NetworkManager.Singleton;
            // Si soy cliente y me desconectaron (p. ej. partida llena)
            if (!nm.IsServer && clientId == nm.LocalClientId)
                status = "Desconectado (¿la partida está llena o el host se fue?)";
        }

        void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, 300, 400));
            var nm = NetworkManager.Singleton;

            bool conectado = nm.IsClient || nm.IsServer;
            if (!conectado)
                ConnectionButtons(nm);
            else
                InGameUI(nm);

            GUILayout.EndArea();

            if (conectado) Banner(nm);
        }

        void ConnectionButtons(NetworkManager nm)
        {
            GUILayout.Label("IP del host:");
            ip = GUILayout.TextField(ip);
            GUILayout.Label("Puerto:");
            port = GUILayout.TextField(port);

            if (GUILayout.Button("Host (jugar y hospedar)")) { SetAddress(nm); nm.StartHost(); }
            if (GUILayout.Button("Cliente (unirse)"))        { SetAddress(nm); nm.StartClient(); status = ""; }
            if (GUILayout.Button("Servidor (sin jugar)"))    { SetAddress(nm); nm.StartServer(); }

            if (status != "") GUILayout.Label(status);
        }

        void SetAddress(NetworkManager nm)
        {
            ushort p = ushort.TryParse(port, out var parsed) ? parsed : (ushort)7777;
            // "0.0.0.0" = el host/servidor escucha en todas las interfaces (útil en LAN)
            nm.GetComponent<UnityTransport>().SetConnectionData(ip, p, "0.0.0.0");
        }

        void InGameUI(NetworkManager nm)
        {
            string modo = nm.IsHost ? "Host" : nm.IsServer ? "Servidor" : "Cliente";
            GUILayout.Label($"Modo: {modo}   Jugadores: {BallPlayer.All.Count}/{MaxPlayers}");

            // Lista de jugadores con sus vidas
            foreach (var p in BallPlayer.All)
            {
                string vidas = p.IsAlive.Value ? $"Vidas: {p.Lives.Value}" : "Espectador";
                string extra = (p.IsOwner ? " (tú)" : "") + (p.IsHot ? "  <- BOLA CALIENTE" : "");
                GUILayout.Label($"{p.DisplayName}: {vidas}{extra}");
            }

            var game = HotBallGame.Instance;
            if (game != null && nm.IsServer)
            {
                if (game.CanStart && GUILayout.Button(
                        game.State.Value == GameState.GameOver ? "Nueva partida" : "Iniciar partida"))
                    game.StartMatch();
                else if (BallPlayer.All.Count < 2)
                    GUILayout.Label("Se necesitan al menos 2 jugadores para empezar");
            }

            if (GUILayout.Button("Desconectar"))
            {
                nm.Shutdown();
                messages.Clear();
            }

            GUILayout.Space(10);
            foreach (var m in messages) GUILayout.Label(m);
        }

        // Texto grande arriba al centro: temporizador y estado de la ronda
        void Banner(NetworkManager nm)
        {
            var game = HotBallGame.Instance;
            if (game == null) return;

            string texto;
            switch (game.State.Value)
            {
                case GameState.Playing:
                    texto = $"{game.TimeLeft.Value:0.0}\nBola caliente: {BallPlayer.NameOf(game.HotPlayerId.Value)}";
                    break;
                case GameState.Exploded:
                    texto = "¡BOOM!";
                    break;
                case GameState.GameOver:
                    texto = game.WinnerId.Value != HotBallGame.NoPlayer
                        ? $"¡Gana {BallPlayer.NameOf(game.WinnerId.Value)}!"
                        : "Fin de la partida";
                    break;
                default:
                    texto = "Esperando a que el host inicie la partida...";
                    break;
            }

            var local = nm.LocalClient?.PlayerObject?.GetComponent<BallPlayer>();
            if (local != null && !local.IsAlive.Value && game.State.Value != GameState.Waiting)
                texto += "\n(Modo espectador)";

            var style = new GUIStyle(GUI.skin.label)
            {
                fontSize = 28, alignment = TextAnchor.UpperCenter, fontStyle = FontStyle.Bold
            };
            GUI.Label(new Rect(0, 10, Screen.width, 120), texto, style);
        }
    }
}