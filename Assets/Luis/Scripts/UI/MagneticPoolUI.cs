using System.Collections.Generic;
using System.Text;
using TMPro;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace CaosMagnetico
{
    public class MagneticPoolUI : MonoBehaviour
    {
        public static bool IsLocalInputBlocked { get; private set; }

        [Header("Red")]
        [SerializeField] int maxPlayers = MagneticPalette.MaxPlayers;
        [SerializeField] ushort defaultPort = 7777;
        [SerializeField] string defaultAddress = "127.0.0.1";

        [Header("Panel de Conexión")]
        [SerializeField] GameObject connectionPanel;
        [SerializeField] TMP_InputField addressInput;
        [SerializeField] TMP_InputField portInput;
        [SerializeField] Button hostButton;
        [SerializeField] Button clientButton;
        [SerializeField] TMP_Text connectionStatusText;

        [Header("HUD")]
        [SerializeField] GameObject hudPanel;
        [SerializeField] TMP_Text timerText;
        [SerializeField] TMP_Text remainingBallsText;
        [SerializeField] Slider energySlider;
        [SerializeField] Image energyFill;
        [SerializeField] TMP_Text energyText;
        [SerializeField] TMP_Text[] scoreRows = new TMP_Text[MagneticPalette.MaxPlayers];
        [SerializeField] TMP_Text announcementText;
        [SerializeField] TMP_Text respawnText;
        [SerializeField] Color energyReadyColor = new Color(0f, 0.9f, 1f);
        [SerializeField] Color energyLowColor = new Color(1f, 0.3f, 0.15f);

        [Header("Lobby (estado Esperando)")]
        [SerializeField] GameObject lobbyPanel;
        [SerializeField] TMP_Text lobbyInfoText;
        [SerializeField] Button startMatchButton;

        [Header("Resultados (estado Finalizada)")]
        [SerializeField] GameObject resultsPanel;
        [SerializeField] TMP_Text winnerText;
        [SerializeField] TMP_Text finalScoresText;
        [SerializeField] Button resultsRestartButton;
        [SerializeField] Button resultsLobbyButton;
        [SerializeField] Button resultsLeaveButton;
        [SerializeField] TMP_Text resultsWaitingText;

        [Header("Menú de Pausa")]
        [SerializeField] GameObject pausePanel;
        [SerializeField] Button resumeButton;
        [SerializeField] Button pauseRestartButton;
        [SerializeField] Button pauseLeaveButton;
        [SerializeField] TMP_Text pauseHintText;

        [Header("Avisos")]
        [SerializeField] int maxAnnouncementLines = 4;
        [SerializeField] float announcementLifetime = 3.5f;

        struct AnnouncementLine
        {
            public string Text;
            public float Time;
        }

        readonly List<AnnouncementLine> announcements = new List<AnnouncementLine>();
        readonly StringBuilder builder = new StringBuilder(256);

        NetworkManager network;
        bool paused;
        bool subscribed;
        float nextScoreboardRefresh;

        // ------------------------------------------------------------------
        // Ciclo de vida
        // ------------------------------------------------------------------

        void Start()
        {
            network = NetworkManager.Singleton;

            if (addressInput != null) addressInput.text = defaultAddress;
            if (portInput != null) portInput.text = defaultPort.ToString();

            AddListener(hostButton, StartHost);
            AddListener(clientButton, StartClient);
            AddListener(startMatchButton, RequestStartMatch);
            AddListener(resultsRestartButton, RequestStartMatch);
            AddListener(resultsLobbyButton, RequestReturnToLobby);
            AddListener(resultsLeaveButton, Leave);
            AddListener(resumeButton, () => SetPaused(false));
            AddListener(pauseRestartButton, () =>
            {
                RequestStartMatch();
                SetPaused(false);
            });
            AddListener(pauseLeaveButton, Leave);

            if (network == null)
            {
                SetStatus("ERROR: no hay NetworkManager en la escena.");
                return;
            }

            network.ConnectionApprovalCallback = ApproveConnection;
            network.OnClientStopped += HandleStopped;
            network.OnServerStopped += HandleStopped;
            network.OnClientConnectedCallback += HandleClientConnected;
            subscribed = true;

            ShowConnectionPanel("Elige Host para crear la mesa o Client para unirte.");
        }

        void OnEnable()
        {
            MagneticPoolGameManager.Announcement += PushAnnouncement;
        }

        void OnDisable()
        {
            MagneticPoolGameManager.Announcement -= PushAnnouncement;
        }

        void OnDestroy()
        {
            IsLocalInputBlocked = false;
            if (!subscribed || network == null) return;

            if (network.ConnectionApprovalCallback == ApproveConnection) network.ConnectionApprovalCallback = null;
            network.OnClientStopped -= HandleStopped;
            network.OnServerStopped -= HandleStopped;
            network.OnClientConnectedCallback -= HandleClientConnected;
        }

        static void AddListener(Button button, UnityEngine.Events.UnityAction action)
        {
            if (button != null) button.onClick.AddListener(action);
        }

        // ------------------------------------------------------------------
        // Conexión
        // ------------------------------------------------------------------

        void StartHost()
        {
            if (!ConfigureTransport(true)) return;
            if (network.StartHost())
            {
                SetStatus("Host iniciado.");
            }
            else
            {
                SetStatus("No se pudo iniciar el Host (¿puerto ocupado?).");
            }
        }

        void StartClient()
        {
            if (!ConfigureTransport(false)) return;
            if (network.StartClient())
            {
                SetStatus("Conectando a " + GetAddress() + "...");
                SetConnectionButtonsInteractable(false);
            }
            else
            {
                SetStatus("No se pudo iniciar el cliente.");
            }
        }

        bool ConfigureTransport(bool asHost)
        {
            if (network == null) return false;

            var transport = network.GetComponent<UnityTransport>();
            if (transport == null)
            {
                SetStatus("ERROR: el NetworkManager necesita un UnityTransport.");
                return false;
            }

            ushort port = defaultPort;
            if (portInput != null && !string.IsNullOrWhiteSpace(portInput.text) && !ushort.TryParse(portInput.text.Trim(), out port))
            {
                SetStatus("Puerto inválido.");
                return false;
            }

            // El host escucha en todas las interfaces para aceptar clientes de la red local.
            if (asHost) transport.SetConnectionData(GetAddress(), port, "0.0.0.0");
            else transport.SetConnectionData(GetAddress(), port);
            return true;
        }

        string GetAddress()
        {
            if (addressInput == null || string.IsNullOrWhiteSpace(addressInput.text)) return defaultAddress;
            return addressInput.text.Trim();
        }

        void ApproveConnection(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
        {
            int connected = network.ConnectedClientsIds.Count;
            response.Approved = connected < maxPlayers;
            response.CreatePlayerObject = response.Approved;
            response.Pending = false;

            var gm = MagneticPoolGameManager.Instance;
            response.Position = gm != null ? gm.GetSpawnPoint(connected) : new Vector3(0f, 0.25f, 0f);
            response.Rotation = Quaternion.identity;

            if (!response.Approved) response.Reason = "Sala llena (" + maxPlayers + "/" + maxPlayers + ")";
        }

        void HandleClientConnected(ulong clientId)
        {
            if (network != null && clientId == network.LocalClientId) SetStatus("Conectado.");
        }

        void HandleStopped(bool wasHost)
        {
            string reason = network != null && !string.IsNullOrEmpty(network.DisconnectReason)
                ? "Desconectado: " + network.DisconnectReason
                : "Desconectado.";
            ShowConnectionPanel(reason);
        }

        void Leave()
        {
            SetPaused(false);
            if (network != null && (network.IsClient || network.IsServer)) network.Shutdown();
            ShowConnectionPanel("Saliste de la partida.");
        }

        void ShowConnectionPanel(string status)
        {
            paused = false;
            SetActive(connectionPanel, true);
            SetActive(hudPanel, false);
            SetActive(lobbyPanel, false);
            SetActive(resultsPanel, false);
            SetActive(pausePanel, false);
            SetConnectionButtonsInteractable(true);
            SetStatus(status);
            announcements.Clear();
        }

        void SetConnectionButtonsInteractable(bool value)
        {
            if (hostButton != null) hostButton.interactable = value;
            if (clientButton != null) clientButton.interactable = value;
        }

        void SetStatus(string text)
        {
            if (connectionStatusText != null) connectionStatusText.text = text;
        }

        // ------------------------------------------------------------------
        // Acciones del host
        // ------------------------------------------------------------------

        void RequestStartMatch()
        {
            var gm = MagneticPoolGameManager.Instance;
            if (gm != null && gm.IsSpawned && gm.IsServer) gm.ServerStartMatch();
        }

        void RequestReturnToLobby()
        {
            var gm = MagneticPoolGameManager.Instance;
            if (gm != null && gm.IsSpawned && gm.IsServer) gm.ServerReturnToLobby();
        }

        // ------------------------------------------------------------------
        // Pausa
        // ------------------------------------------------------------------

        void SetPaused(bool value)
        {
            paused = value;
            SetActive(pausePanel, value);
        }

        // ------------------------------------------------------------------
        // Actualización por frame
        // ------------------------------------------------------------------

        void Update()
        {
            bool online = network != null && (network.IsClient || network.IsServer);
            IsLocalInputBlocked = !online || paused;
            if (!online) return;

            SetActive(connectionPanel, false);

            var keyboard = Keyboard.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) SetPaused(!paused);

            bool isHost = network.IsServer;
            if (pauseRestartButton != null) pauseRestartButton.interactable = isHost;
            if (pauseHintText != null) pauseHintText.text = isHost
                ? "La partida sigue corriendo para los demás jugadores."
                : "La partida sigue corriendo. Solo el host puede reiniciar.";

            var gm = MagneticPoolGameManager.Instance;
            if (gm == null || !gm.IsSpawned)
            {
                SetActive(hudPanel, false);
                return;
            }

            SetActive(hudPanel, true);
            MatchState state = gm.State.Value;

            UpdateTimer(gm, state);
            UpdateEnergy();
            UpdateRemaining(gm, state);
            UpdateAnnouncements();

            if (Time.unscaledTime >= nextScoreboardRefresh)
            {
                nextScoreboardRefresh = Time.unscaledTime + 0.2f;
                UpdateScoreboard(gm);
            }

            // Lobby
            bool showLobby = state == MatchState.Waiting && !paused;
            SetActive(lobbyPanel, showLobby);
            if (showLobby)
            {
                int players = gm.ConnectedPlayerCount();
                if (lobbyInfoText != null)
                {
                    lobbyInfoText.text = isHost
                        ? "Jugadores en la mesa: " + players + "/" + maxPlayers + "\nPulsa INICIAR cuando estén todos."
                        : "Jugadores en la mesa: " + players + "/" + maxPlayers + "\nEsperando a que el host inicie...";
                }
                if (startMatchButton != null) startMatchButton.gameObject.SetActive(isHost);
            }

            // Resultados
            bool showResults = state == MatchState.Finished && !paused;
            SetActive(resultsPanel, showResults);
            if (showResults) UpdateResults(gm, isHost);
        }

        void UpdateTimer(MagneticPoolGameManager gm, MatchState state)
        {
            if (timerText == null) return;

            float remaining = gm.GetTimeRemaining();
            int minutes = Mathf.FloorToInt(remaining / 60f);
            int seconds = Mathf.FloorToInt(remaining % 60f);
            string clock = minutes.ToString("00") + ":" + seconds.ToString("00");

            switch (state)
            {
                case MatchState.Waiting:
                    timerText.text = "LOBBY";
                    timerText.color = Color.white;
                    break;
                case MatchState.Finished:
                    timerText.text = "00:00";
                    timerText.color = energyLowColor;
                    break;
                default:
                    timerText.text = clock;
                    timerText.color = remaining <= 30f
                        ? Color.Lerp(Color.white, energyLowColor, Mathf.PingPong(Time.unscaledTime * 2f, 1f))
                        : Color.white;
                    break;
            }
        }

        void UpdateEnergy()
        {
            var local = MagneticPlayerBall.Local;
            if (local == null || !local.IsSpawned)
            {
                if (energySlider != null) energySlider.value = 0f;
                if (energyText != null) energyText.text = "";
                if (respawnText != null) respawnText.gameObject.SetActive(false);
                return;
            }

            float energy = local.Energy.Value;
            if (energySlider != null)
            {
                energySlider.minValue = 0f;
                energySlider.maxValue = local.MaxEnergy;
                energySlider.value = energy;
            }
            if (energyFill != null)
            {
                energyFill.color = energy >= local.RepulseEnergyCost ? energyReadyColor : energyLowColor;
            }
            if (energyText != null) energyText.text = "ENERGÍA " + Mathf.RoundToInt(energy);

            if (respawnText != null)
            {
                bool respawning = local.IsRespawning.Value;
                respawnText.gameObject.SetActive(respawning);
                if (respawning) respawnText.text = "¡Caíste! Reapareciendo en el centro...";
            }
        }

        void UpdateRemaining(MagneticPoolGameManager gm, MatchState state)
        {
            if (remainingBallsText == null) return;
            remainingBallsText.text = state == MatchState.Waiting
                ? "Bolas: --"
                : "Bolas restantes: " + gm.NeutralBallsRemaining.Value;
        }

        void UpdateScoreboard(MagneticPoolGameManager gm)
        {
            if (scoreRows == null) return;

            List<PlayerScoreEntry> ranking = gm.GetSortedScores();
            ulong localId = network.LocalClientId;

            for (int i = 0; i < scoreRows.Length; i++)
            {
                TMP_Text row = scoreRows[i];
                if (row == null) continue;

                if (i >= ranking.Count)
                {
                    row.gameObject.SetActive(false);
                    continue;
                }

                PlayerScoreEntry entry = ranking[i];
                row.gameObject.SetActive(true);

                builder.Clear();
                builder.Append(i + 1).Append(". ").Append(MagneticPalette.GetColoredPlayerName(entry.Slot));
                if (entry.ClientId == localId && entry.Connected) builder.Append(" <size=80%>(tú)</size>");
                if (!entry.Connected) builder.Append(" <size=80%><color=#888888>(desconectado)</color></size>");
                builder.Append("  <b>").Append(entry.Score).Append("</b>");
                row.text = builder.ToString();
            }
        }

        void UpdateResults(MagneticPoolGameManager gm, bool isHost)
        {
            if (winnerText != null) winnerText.text = gm.WinnerText.Value.ToString();

            if (finalScoresText != null)
            {
                List<PlayerScoreEntry> ranking = gm.GetSortedScores();
                builder.Clear();
                for (int i = 0; i < ranking.Count; i++)
                {
                    builder.Append(i + 1).Append(". ")
                        .Append(MagneticPalette.GetColoredPlayerName(ranking[i].Slot))
                        .Append(" — ").Append(ranking[i].Score).Append(" pts\n");
                }
                finalScoresText.text = builder.ToString();
            }

            if (resultsRestartButton != null) resultsRestartButton.gameObject.SetActive(isHost);
            if (resultsLobbyButton != null) resultsLobbyButton.gameObject.SetActive(isHost);
            if (resultsWaitingText != null)
            {
                resultsWaitingText.gameObject.SetActive(!isHost);
                resultsWaitingText.text = "Esperando a que el host reinicie...";
            }
        }

        // ------------------------------------------------------------------
        // Avisos
        // ------------------------------------------------------------------

        void PushAnnouncement(string message)
        {
            announcements.Add(new AnnouncementLine { Text = message, Time = Time.unscaledTime });
            while (announcements.Count > maxAnnouncementLines) announcements.RemoveAt(0);
        }

        void UpdateAnnouncements()
        {
            if (announcementText == null) return;

            float now = Time.unscaledTime;
            announcements.RemoveAll(a => now - a.Time > announcementLifetime);

            builder.Clear();
            for (int i = announcements.Count - 1; i >= 0; i--)
            {
                float age = now - announcements[i].Time;
                float alpha = Mathf.Clamp01((announcementLifetime - age) / 0.75f);
                int alphaByte = Mathf.RoundToInt(alpha * 255f);
                builder.Append("<alpha=#").Append(alphaByte.ToString("X2")).Append(">")
                    .Append(announcements[i].Text).Append('\n');
            }
            announcementText.text = builder.ToString();
        }

        static void SetActive(GameObject target, bool value)
        {
            if (target != null && target.activeSelf != value) target.SetActive(value);
        }
    }
}
