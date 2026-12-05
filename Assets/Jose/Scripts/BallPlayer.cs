using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

namespace BolaCaliente
{
    /// <summary>
    /// Bola de billar de cada jugador. El dueño manda su input (WASD) por ServerRpc;
    /// el servidor aplica la fisica, y NetworkTransform + NetworkRigidbody la replican.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public class BallPlayer : NetworkBehaviour
    {
        public static readonly List<BallPlayer> All = new List<BallPlayer>();

        static readonly Color[] Colors =
        {
            new Color(0.2f, 0.4f, 1f), Color.green, Color.cyan, Color.magenta,
            Color.white, new Color(0.6f, 0.2f, 0.9f), new Color(1f, 0.6f, 0.8f), Color.gray
        };
        static readonly string[] ColorNames =
            { "Azul", "Verde", "Cian", "Magenta", "Blanco", "Morado", "Rosa", "Gris" };

        [Header("Movimiento")]
        public float acceleration = 25f;
        public float maxSpeed = 9f;

        // Estado replicado (solo el servidor escribe)
        public NetworkVariable<int> Lives = new NetworkVariable<int>();
        public NetworkVariable<bool> IsAlive = new NetworkVariable<bool>();
        public NetworkVariable<int> ColorIndex = new NetworkVariable<int>();

        Rigidbody rb;
        Renderer rend;
        Collider col;
        NetworkTransform netTransform;

        Vector2 lastSentInput;   // en el dueño
        Vector2 serverInput;     // en el servidor

        public bool IsHot =>
            HotBallGame.Instance != null && HotBallGame.Instance.HotPlayerId.Value == OwnerClientId;

        public string DisplayName => $"Jugador {OwnerClientId} ({ColorNames[ColorIndex.Value % ColorNames.Length]})";

        public static BallPlayer Find(ulong clientId)
        {
            foreach (var p in All) if (p.OwnerClientId == clientId) return p;
            return null;
        }

        public static string NameOf(ulong clientId)
        {
            var p = Find(clientId);
            return p != null ? p.DisplayName : $"Jugador {clientId}";
        }

        void Awake()
        {
            rb = GetComponent<Rigidbody>();
            rend = GetComponent<Renderer>();
            col = GetComponent<Collider>();
            netTransform = GetComponent<NetworkTransform>();
        }

        public override void OnNetworkSpawn()
        {
            All.Add(this);
            IsAlive.OnValueChanged += OnAliveChanged;
            ApplyAlive(IsAlive.Value);

            if (!IsServer) return;

            rb.constraints = RigidbodyConstraints.FreezePositionY;   // siempre sobre la mesa
            ColorIndex.Value = FreeColor();

            var game = HotBallGame.Instance;
            bool enEspera = game == null || game.State.Value == GameState.Waiting
                                         || game.State.Value == GameState.GameOver;
            if (enEspera)
            {
                // Entra a la siguiente partida
                Lives.Value = game != null ? game.startingLives : 3;
                IsAlive.Value = true;
                var pos = new Vector3(Random.Range(-6f, 6f), 0.5f, Random.Range(-6f, 6f));
                transform.position = pos;
                rb.position = pos;
            }
            else
            {
                // Se unio con la partida empezada: espera como espectador
                Lives.Value = 0;
                SetDeadPhysics();
            }
        }

        public override void OnNetworkDespawn()
        {
            All.Remove(this);
            IsAlive.OnValueChanged -= OnAliveChanged;
        }

        void Update()
        {
            // Input: solo el dueño, y solo si sigue vivo
            if (IsOwner)
            {
                var input = IsAlive.Value
                    ? new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"))
                    : Vector2.zero;
                if (input != lastSentInput)
                {
                    lastSentInput = input;
                    SubmitInputServerRpc(input);
                }
            }

            // Presentacion local: la bola caliente parpadea entre rojo y amarillo
            rend.material.color = IsHot
                ? Color.Lerp(Color.red, Color.yellow, Mathf.PingPong(Time.time * 4f, 1f))
                : Colors[ColorIndex.Value % Colors.Length];
        }

        void FixedUpdate()
        {
            if (!IsServer || !IsAlive.Value) return;

            var dir = new Vector3(serverInput.x, 0f, serverInput.y);
            rb.AddForce(dir * acceleration, ForceMode.Acceleration);

            var v = rb.linearVelocity;
            var flat = new Vector3(v.x, 0f, v.z);
            if (flat.magnitude > maxSpeed)
                rb.linearVelocity = flat.normalized * maxSpeed;
        }

        void OnCollisionEnter(Collision collision)
        {
            if (!IsServer) return;
            if (collision.gameObject.TryGetComponent(out BallPlayer other))
                HotBallGame.Instance?.TryPass(this, other);
        }

        // ---------- RPC ----------

        [ServerRpc]
        void SubmitInputServerRpc(Vector2 input)
        {
            serverInput = Vector2.ClampMagnitude(input, 1f);   // el servidor valida
        }

        // ---------- Solo servidor ----------

        public void ResetForMatch(Vector3 position, int lives)
        {
            Lives.Value = lives;
            IsAlive.Value = true;
            rb.isKinematic = false;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            position.y = 0.5f;
            rb.position = position;
            netTransform.Teleport(position, Quaternion.identity, transform.localScale);
        }

        public void LoseLife()
        {
            Lives.Value = Mathf.Max(0, Lives.Value - 1);
            if (Lives.Value == 0) SetDeadPhysics();
        }

        void SetDeadPhysics()
        {
            IsAlive.Value = false;
            serverInput = Vector2.zero;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = true;
        }

        int FreeColor()
        {
            for (int i = 0; i < Colors.Length; i++)
            {
                bool usado = false;
                foreach (var p in All)
                    if (p != this && p.ColorIndex.Value == i) usado = true;
                if (!usado) return i;
            }
            return 0;
        }

        // ---------- Modo espectador (local) ----------

        void OnAliveChanged(bool anterior, bool vivo) => ApplyAlive(vivo);

        void ApplyAlive(bool vivo)
        {
            rend.enabled = vivo;    // eliminado = invisible
            col.enabled = vivo;     // y ya no choca con nadie
        }
    }
}