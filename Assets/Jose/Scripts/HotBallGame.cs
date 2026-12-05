using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace BolaCaliente
{
    public enum GameState { Waiting, Playing, Exploded, GameOver }

    /// <summary>
    /// Reglas de Bola Caliente. Va en un GameObject de la escena con NetworkObject.
    /// Solo el servidor/host cambia el estado; los clientes lo leen para la UI.
    /// </summary>
    public class HotBallGame : NetworkBehaviour
    {
        public static HotBallGame Instance;
        public const ulong NoPlayer = ulong.MaxValue;

        [Header("Reglas")]
        public int startingLives = 3;
        public float roundTime = 10f;            // segundos antes de que explote
        public bool resetTimerOnPass = false;    // true = el tiempo se reinicia en cada pase
        public float passCooldown = 0.5f;        // evita que la bola regrese al instante
        public float pauseAfterExplosion = 2.5f;
        public float spawnRadius = 6f;

        // Estado replicado (escribe el servidor, leen todos)
        public NetworkVariable<GameState> State = new NetworkVariable<GameState>(GameState.Waiting);
        public NetworkVariable<float> TimeLeft = new NetworkVariable<float>();
        public NetworkVariable<ulong> HotPlayerId = new NetworkVariable<ulong>(NoPlayer);
        public NetworkVariable<ulong> WinnerId = new NetworkVariable<ulong>(NoPlayer);

        float pauseTimer;
        float lastPassTime;

        void Awake() => Instance = this;

        public override void OnDestroy()
        {
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        void Update()
        {
            if (!IsServer) return;

            switch (State.Value)
            {
                case GameState.Playing:
                    if (AlivePlayers().Count <= 1) { EndGame(); return; }

                    // Si quien tenía la bola se desconectó, se le da a otro
                    var hot = BallPlayer.Find(HotPlayerId.Value);
                    if (hot == null || !hot.IsAlive.Value) GiveHotToRandom();

                    TimeLeft.Value = Mathf.Max(0f, TimeLeft.Value - Time.deltaTime);
                    if (TimeLeft.Value <= 0f) Explode();
                    break;

                case GameState.Exploded:
                    pauseTimer -= Time.deltaTime;
                    if (pauseTimer <= 0f)
                    {
                        if (AlivePlayers().Count <= 1) EndGame();
                        else StartRound();
                    }
                    break;
            }
        }

        // ---------- Llamado por el host desde la UI ----------

        public bool CanStart =>
            IsServer && (State.Value == GameState.Waiting || State.Value == GameState.GameOver)
            && BallPlayer.All.Count >= 2;

        public void StartMatch()
        {
            if (!CanStart) return;

            // Coloca a todos en círculo con sus vidas completas
            int n = BallPlayer.All.Count;
            for (int i = 0; i < n; i++)
            {
                float ang = i * Mathf.PI * 2f / n;
                var pos = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * spawnRadius;
                BallPlayer.All[i].ResetForMatch(pos, startingLives);
            }

            WinnerId.Value = NoPlayer;
            StartRound();
        }

        // ---------- Logica del servidor ----------

        void StartRound()
        {
            State.Value = GameState.Playing;
            TimeLeft.Value = roundTime;
            GiveHotToRandom();
        }

        void GiveHotToRandom()
        {
            var alive = AlivePlayers();
            if (alive.Count == 0) { HotPlayerId.Value = NoPlayer; return; }
            HotPlayerId.Value = alive[Random.Range(0, alive.Count)].OwnerClientId;
            lastPassTime = Time.time;
        }

        /// Lo llama BallPlayer cuando dos bolas chocan (solo en el servidor).
        public void TryPass(BallPlayer from, BallPlayer to)
        {
            if (!IsServer || State.Value != GameState.Playing) return;
            if (HotPlayerId.Value != from.OwnerClientId) return;   // solo pasa quien la tiene
            if (!to.IsAlive.Value) return;
            if (Time.time - lastPassTime < passCooldown) return;

            HotPlayerId.Value = to.OwnerClientId;
            lastPassTime = Time.time;
            if (resetTimerOnPass) TimeLeft.Value = roundTime;
        }

        void Explode()
        {
            var loser = BallPlayer.Find(HotPlayerId.Value);
            if (loser != null)
            {
                loser.LoseLife();
                ExplosionClientRpc(loser.OwnerClientId, loser.Lives.Value);
            }

            HotPlayerId.Value = NoPlayer;
            State.Value = GameState.Exploded;
            pauseTimer = pauseAfterExplosion;
        }

        void EndGame()
        {
            var alive = AlivePlayers();
            WinnerId.Value = alive.Count == 1 ? alive[0].OwnerClientId : NoPlayer;
            HotPlayerId.Value = NoPlayer;
            State.Value = GameState.GameOver;
        }

        List<BallPlayer> AlivePlayers()
        {
            var list = new List<BallPlayer>();
            foreach (var p in BallPlayer.All)
                if (p.IsAlive.Value) list.Add(p);
            return list;
        }

        // ---------- Aviso a todos ----------

        [ClientRpc]
        void ExplosionClientRpc(ulong loserId, int livesLeft)
        {
            string nombre = BallPlayer.NameOf(loserId);
            GameManager.AddMessage(livesLeft > 0
                ? $"¡BOOM! {nombre} pierde una vida (le quedan {livesLeft})"
                : $"¡BOOM! {nombre} queda eliminado");
        }
    }
}