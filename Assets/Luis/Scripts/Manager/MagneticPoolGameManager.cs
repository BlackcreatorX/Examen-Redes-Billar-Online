using System;
using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace CaosMagnetico
{
    public enum MatchState : byte
    {
        Waiting = 0,   // Lobby: los jugadores entran y se mueven libremente, sin bolas neutras.
        Playing = 1,   // Partida en curso con temporizador.
        Finished = 2   // Resultados en pantalla; el host puede reiniciar o volver al lobby.
    }
    public struct PlayerScoreEntry : INetworkSerializable, IEquatable<PlayerScoreEntry>
    {
        public ulong ClientId;
        public int Slot;        // 0..7: define color y nombre ("Jugador N").
        public int Score;
        public bool Connected;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref ClientId);
            serializer.SerializeValue(ref Slot);
            serializer.SerializeValue(ref Score);
            serializer.SerializeValue(ref Connected);
        }

        public bool Equals(PlayerScoreEntry other)
        {
            return ClientId == other.ClientId && Slot == other.Slot && Score == other.Score && Connected == other.Connected;
        }

        public override bool Equals(object obj) => obj is PlayerScoreEntry other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(ClientId, Slot, Score, Connected);
    }
    public static class MagneticPalette
    {
        public const int MaxPlayers = 8;

        public static readonly Color[] PlayerColors =
        {
            new Color(0.95f, 0.20f, 0.20f), // Rojo
            new Color(0.20f, 0.55f, 1.00f), // Azul
            new Color(0.25f, 0.90f, 0.35f), // Verde
            new Color(1.00f, 0.85f, 0.15f), // Amarillo
            new Color(0.80f, 0.30f, 1.00f), // Morado
            new Color(0.10f, 0.95f, 0.95f), // Cian
            new Color(1.00f, 0.50f, 0.10f), // Naranja
            new Color(1.00f, 0.40f, 0.75f)  // Rosa
        };

        // Colores clásicos de bolas de billar (1-8) para las bolas neutras.
        public static readonly Color[] NeutralColors =
        {
            new Color(0.98f, 0.78f, 0.05f), // 1 Amarillo
            new Color(0.05f, 0.20f, 0.75f), // 2 Azul
            new Color(0.85f, 0.08f, 0.08f), // 3 Rojo
            new Color(0.35f, 0.10f, 0.55f), // 4 Morado
            new Color(0.98f, 0.42f, 0.05f), // 5 Naranja
            new Color(0.03f, 0.45f, 0.18f), // 6 Verde
            new Color(0.45f, 0.08f, 0.08f), // 7 Granate
            new Color(0.04f, 0.04f, 0.04f)  // 8 Negro
        };

        public static Color GetPlayerColor(int slot)
        {
            if (slot < 0) return Color.white;
            return PlayerColors[slot % PlayerColors.Length];
        }

        public static Color GetNeutralColor(int index)
        {
            if (index < 0) index = 0;
            return NeutralColors[index % NeutralColors.Length];
        }

        public static string GetPlayerName(int slot) => slot < 0 ? "Jugador ?" : "Jugador " + (slot + 1);

        public static string GetColoredPlayerName(int slot)
        {
            return "<color=#" + ColorUtility.ToHtmlStringRGB(GetPlayerColor(slot)) + ">" + GetPlayerName(slot) + "</color>";
        }
    }
    public class MagneticPoolGameManager : NetworkBehaviour
    {
        public static MagneticPoolGameManager Instance { get; private set; }

        public static event Action<string> Announcement;

        [Header("Reglas de la partida")]
        [SerializeField] float matchDuration = 180f;
        [SerializeField] int pointsPerNeutral = 1;
        [SerializeField] int playerPocketPenalty = 2;
        [SerializeField] float playerRespawnDelay = 3f;

        [Header("Bolas neutras")]
        [SerializeField] NeutralBilliardBall neutralBallPrefab;
        [SerializeField, Range(1, 30)] int neutralBallCount = 15;
        [SerializeField] Vector3 rackCenter = new Vector3(0f, 0.25f, 0f);
        [SerializeField] float ballDiameter = 0.5f;
        [SerializeField] float rackGap = 0.02f;

        [Header("Mesa (debe coincidir con el blockout)")]
        [SerializeField] float ballRestHeight = 0.25f;
        [SerializeField] Vector2 spawnEllipseRadii = new Vector2(5.5f, 2.6f);
        [SerializeField] Vector2 playableHalfExtents = new Vector2(7.5f, 3.5f);

        public NetworkVariable<MatchState> State = new NetworkVariable<MatchState>(MatchState.Waiting);
        public NetworkVariable<double> MatchEndServerTime = new NetworkVariable<double>(0d);
        public NetworkVariable<int> NeutralBallsRemaining = new NetworkVariable<int>(0);
        public NetworkVariable<FixedString128Bytes> WinnerText = new NetworkVariable<FixedString128Bytes>();

        public NetworkList<PlayerScoreEntry> Scores;

        public float MatchDuration => matchDuration;
        public float BallRestHeight => ballRestHeight;

        readonly List<PlayerScoreEntry> sortBuffer = new List<PlayerScoreEntry>(MagneticPalette.MaxPlayers);

        void Awake()
        {
            Instance = this;
            Scores = new NetworkList<PlayerScoreEntry>();
        }

        public override void OnDestroy()
        {
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        public override void OnNetworkSpawn()
        {
            if (!IsServer) return;

            State.Value = MatchState.Waiting;
            WinnerText.Value = default;
            NeutralBallsRemaining.Value = 0;
            Scores.Clear();

            // Registra jugadores que hubieran aparecido antes que este manager.
            foreach (var player in MagneticPlayerBall.All)
            {
                if (player.IsSpawned) RegisterPlayer(player);
            }
        }

        public override void OnNetworkDespawn()
        {
            if (IsServer) DespawnAllNeutralBalls();
        }

        void Update()
        {
            if (!IsSpawned || !IsServer) return;
            if (State.Value != MatchState.Playing) return;

            bool timeUp = NetworkManager.ServerTime.Time >= MatchEndServerTime.Value;
            bool noBallsLeft = NeutralBallsRemaining.Value <= 0;
            if (timeUp || noBallsLeft)
            {
                EndMatch(noBallsLeft ? "¡Todas las bolas embocadas!" : "¡Tiempo!");
            }
        }

        // ------------------------------------------------------------------
        // Consultas (cliente y servidor)
        // ------------------------------------------------------------------
        public float GetTimeRemaining()
        {
            if (!IsSpawned) return matchDuration;
            switch (State.Value)
            {
                case MatchState.Playing:
                    return Mathf.Max(0f, (float)(MatchEndServerTime.Value - NetworkManager.ServerTime.Time));
                case MatchState.Finished:
                    return 0f;
                default:
                    return matchDuration;
            }
        }

        public int GetSlotForClient(ulong clientId)
        {
            if (Scores == null) return -1;
            for (int i = 0; i < Scores.Count; i++)
            {
                if (Scores[i].ClientId == clientId && Scores[i].Connected) return Scores[i].Slot;
            }
            return -1;
        }

        public int ConnectedPlayerCount()
        {
            int count = 0;
            for (int i = 0; i < Scores.Count; i++)
            {
                if (Scores[i].Connected) count++;
            }
            return count;
        }
        public List<PlayerScoreEntry> GetSortedScores()
        {
            sortBuffer.Clear();
            for (int i = 0; i < Scores.Count; i++) sortBuffer.Add(Scores[i]);
            sortBuffer.Sort((a, b) => b.Score != a.Score ? b.Score.CompareTo(a.Score) : a.Slot.CompareTo(b.Slot));
            return sortBuffer;
        }
        public Vector3 GetSpawnPoint(int slot)
        {
            float angle = (slot % MagneticPalette.MaxPlayers) * Mathf.PI * 2f / MagneticPalette.MaxPlayers + Mathf.PI;
            return new Vector3(Mathf.Cos(angle) * spawnEllipseRadii.x, ballRestHeight, Mathf.Sin(angle) * spawnEllipseRadii.y);
        }
        public Vector3 FindFreeSpotNearCenter(MagneticPlayerBall ignore = null)
        {
            Vector3 center = new Vector3(0f, ballRestHeight, 0f);
            if (IsSpotFree(center, ignore)) return center;

            const int samplesPerRing = 12;
            for (float radius = 0.6f; radius <= 6f; radius += 0.55f)
            {
                for (int i = 0; i < samplesPerRing; i++)
                {
                    float angle = i * Mathf.PI * 2f / samplesPerRing;
                    Vector3 candidate = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius * 0.6f);
                    if (Mathf.Abs(candidate.x) > playableHalfExtents.x || Mathf.Abs(candidate.z) > playableHalfExtents.y) continue;
                    if (IsSpotFree(candidate, ignore)) return candidate;
                }
            }
            return center;
        }

        bool IsSpotFree(Vector3 point, MagneticPlayerBall ignore)
        {
            float minDistance = ballDiameter + 0.1f;
            float minSqr = minDistance * minDistance;

            foreach (var neutral in NeutralBilliardBall.All)
            {
                if (!neutral.IsSpawned || neutral.IsPocketed) continue;
                if ((Flat(neutral.transform.position) - Flat(point)).sqrMagnitude < minSqr) return false;
            }
            foreach (var player in MagneticPlayerBall.All)
            {
                if (player == ignore || !player.IsSpawned || player.IsRespawning.Value) continue;
                if ((Flat(player.transform.position) - Flat(point)).sqrMagnitude < minSqr) return false;
            }
            return true;
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        // ------------------------------------------------------------------
        // Registro de jugadores (solo servidor)
        // ------------------------------------------------------------------

        public void RegisterPlayer(MagneticPlayerBall player)
        {
            if (!IsServer || !IsSpawned || player == null) return;

            ulong clientId = player.OwnerClientId;

            // ¿Ya estaba registrado (por ejemplo, el manager lo registró al aparecer)?
            for (int i = 0; i < Scores.Count; i++)
            {
                if (Scores[i].ClientId == clientId && Scores[i].Connected)
                {
                    player.ServerAssignSlot(Scores[i].Slot);
                    return;
                }
            }

            int slot = FindFreeSlot();
            if (slot < 0)
            {
                Debug.LogWarning("[CaosMagnetico] Sin slots libres para el cliente " + clientId);
                return;
            }

            // Si un jugador desconectado ocupaba ese slot, su fila se reemplaza.
            for (int i = Scores.Count - 1; i >= 0; i--)
            {
                if (!Scores[i].Connected && Scores[i].Slot == slot) Scores.RemoveAt(i);
            }

            Scores.Add(new PlayerScoreEntry { ClientId = clientId, Slot = slot, Score = 0, Connected = true });
            player.ServerAssignSlot(slot);
            AnnounceRpc(new FixedString128Bytes(MagneticPalette.GetColoredPlayerName(slot) + " se unió a la mesa"));
        }

        public void UnregisterPlayer(ulong clientId)
        {
            if (!IsServer || !IsSpawned) return;

            for (int i = Scores.Count - 1; i >= 0; i--)
            {
                if (Scores[i].ClientId != clientId) continue;

                int slot = Scores[i].Slot;
                if (State.Value == MatchState.Waiting)
                {
                    Scores.RemoveAt(i);
                }
                else
                {
                    var entry = Scores[i];
                    entry.Connected = false;
                    Scores[i] = entry;
                }
                AnnounceRpc(new FixedString128Bytes(MagneticPalette.GetColoredPlayerName(slot) + " salió de la partida"));
            }
        }

        int FindFreeSlot()
        {
            for (int slot = 0; slot < MagneticPalette.MaxPlayers; slot++)
            {
                bool used = false;
                for (int i = 0; i < Scores.Count; i++)
                {
                    if (Scores[i].Connected && Scores[i].Slot == slot)
                    {
                        used = true;
                        break;
                    }
                }
                if (!used) return slot;
            }
            return -1;
        }

        void AddScore(ulong clientId, int delta)
        {
            for (int i = 0; i < Scores.Count; i++)
            {
                if (Scores[i].ClientId != clientId || !Scores[i].Connected) continue;
                var entry = Scores[i];
                entry.Score += delta;
                Scores[i] = entry;
                return;
            }
        }

        // ------------------------------------------------------------------
        // Flujo de la partida (solo servidor)
        // ------------------------------------------------------------------
        public void ServerStartMatch()
        {
            if (!IsServer || !IsSpawned) return;

            DespawnAllNeutralBalls();
            ResetScores();

            // Coloca a cada jugador en su punto de salida con la energía llena.
            foreach (var player in MagneticPlayerBall.All)
            {
                if (!player.IsSpawned) continue;
                int slot = Mathf.Max(0, player.Slot.Value);
                player.ServerResetForRound(GetSpawnPoint(slot));
            }

            SpawnNeutralRack();

            WinnerText.Value = default;
            MatchEndServerTime.Value = NetworkManager.ServerTime.Time + matchDuration;
            State.Value = MatchState.Playing;
            AnnounceRpc(new FixedString128Bytes("¡Comienza el Caos Magnético!"));
        }
        public void ServerReturnToLobby()
        {
            if (!IsServer || !IsSpawned) return;

            DespawnAllNeutralBalls();
            ResetScores();
            WinnerText.Value = default;
            State.Value = MatchState.Waiting;

            foreach (var player in MagneticPlayerBall.All)
            {
                if (!player.IsSpawned) continue;
                player.ServerResetForRound(GetSpawnPoint(Mathf.Max(0, player.Slot.Value)));
            }
            AnnounceRpc(new FixedString128Bytes("De vuelta al lobby"));
        }

        void EndMatch(string reason)
        {
            if (!IsServer) return;

            var ranking = GetSortedScores();
            string winner;
            if (ranking.Count == 0)
            {
                winner = "Sin jugadores";
            }
            else
            {
                int best = ranking[0].Score;
                var sb = new StringBuilder();
                int tied = 0;
                foreach (var entry in ranking)
                {
                    if (entry.Score != best) break;
                    if (tied > 0) sb.Append(" y ");
                    sb.Append(MagneticPalette.GetPlayerName(entry.Slot));
                    tied++;
                }
                winner = tied > 1
                    ? "¡Empate! " + sb + " (" + best + " pts)"
                    : "¡Gana " + sb + " con " + best + " pts!";
            }

            // FixedString128Bytes trunca si el texto es muy largo (8 empates), lo limitamos antes.
            if (winner.Length > 100) winner = winner.Substring(0, 100) + "...";

            WinnerText.Value = new FixedString128Bytes(winner);
            State.Value = MatchState.Finished;
            AnnounceRpc(new FixedString128Bytes(reason));
        }

        void ResetScores()
        {
            for (int i = Scores.Count - 1; i >= 0; i--)
            {
                if (!Scores[i].Connected)
                {
                    Scores.RemoveAt(i);
                    continue;
                }
                var entry = Scores[i];
                entry.Score = 0;
                Scores[i] = entry;
            }
        }

        void SpawnNeutralRack()
        {
            if (neutralBallPrefab == null)
            {
                Debug.LogError("[CaosMagnetico] Asigna el prefab NeutralBall en MagneticPoolGameManager.");
                NeutralBallsRemaining.Value = 0;
                return;
            }

            // Triángulo clásico: fila 0 = 1 bola (vértice hacia -X), fila 1 = 2 bolas, etc.
            int rows = 1;
            while (rows * (rows + 1) / 2 < neutralBallCount) rows++;

            float spacing = ballDiameter + rackGap;
            float rowStep = spacing * 0.8660254f; // cos(30°)
            int spawned = 0;

            for (int row = 0; row < rows && spawned < neutralBallCount; row++)
            {
                for (int k = 0; k <= row && spawned < neutralBallCount; k++)
                {
                    Vector3 pos = rackCenter + new Vector3((row - (rows - 1) * 0.5f) * rowStep, 0f, (k - row * 0.5f) * spacing);
                    pos.y = ballRestHeight;

                    NeutralBilliardBall ball = Instantiate(neutralBallPrefab, pos, Quaternion.identity);
                    ball.NetworkObject.Spawn(true);
                    ball.ServerInitialize(spawned);
                    spawned++;
                }
            }
            NeutralBallsRemaining.Value = spawned;
        }

        void DespawnAllNeutralBalls()
        {
            var copy = new List<NeutralBilliardBall>(NeutralBilliardBall.All);
            foreach (var ball in copy)
            {
                if (ball != null && ball.IsSpawned) ball.NetworkObject.Despawn(true);
            }
            NeutralBallsRemaining.Value = 0;
        }

        // ------------------------------------------------------------------
        // Eventos de troneras (llamados por PocketTrigger en el servidor)
        // ------------------------------------------------------------------

        public void OnNeutralPocketed(NeutralBilliardBall ball, int pocketId)
        {
            if (!IsServer || ball == null || ball.IsPocketed) return;

            ball.ServerMarkPocketed();

            if (State.Value == MatchState.Playing && ball.TryGetLastInfluencer(out ulong scorer) && GetSlotForClient(scorer) >= 0)
            {
                AddScore(scorer, pointsPerNeutral);
                AnnounceRpc(new FixedString128Bytes(MagneticPalette.GetColoredPlayerName(GetSlotForClient(scorer)) + " +" + pointsPerNeutral));
            }
            else if (State.Value == MatchState.Playing)
            {
                AnnounceRpc(new FixedString128Bytes("Bola embocada sin dueño"));
            }

            PocketFxRpc(pocketId, false);
            ball.NetworkObject.Despawn(true);

            int remaining = 0;
            foreach (var other in NeutralBilliardBall.All)
            {
                if (other.IsSpawned && !other.IsPocketed) remaining++;
            }
            NeutralBallsRemaining.Value = remaining;
        }

        public void OnPlayerPocketed(MagneticPlayerBall player, int pocketId)
        {
            if (!IsServer || player == null || player.IsRespawning.Value) return;

            if (State.Value == MatchState.Playing)
            {
                AddScore(player.OwnerClientId, -playerPocketPenalty);
                AnnounceRpc(new FixedString128Bytes(MagneticPalette.GetColoredPlayerName(player.Slot.Value) + " cayó en la tronera: -" + playerPocketPenalty));
            }

            if (pocketId >= 0) PocketFxRpc(pocketId, true);
            player.ServerBeginRespawn(playerRespawnDelay);
        }

        // ------------------------------------------------------------------
        // RPCs cosméticos (servidor -> todos)
        // ------------------------------------------------------------------

        [Rpc(SendTo.ClientsAndHost)]
        void PocketFxRpc(int pocketId, bool penalty)
        {
            PocketTrigger pocket = PocketTrigger.FindById(pocketId);
            if (pocket != null) pocket.PlayLocalFx(penalty);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void AnnounceRpc(FixedString128Bytes message)
        {
            Announcement?.Invoke(message.ToString());
        }
    }
}
