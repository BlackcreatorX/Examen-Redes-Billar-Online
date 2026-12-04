using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

namespace CaosMagnetico
{
    [RequireComponent(typeof(Rigidbody), typeof(SphereCollider))]
    public class NeutralBilliardBall : NetworkBehaviour
    {
        public const ulong NoInfluencer = ulong.MaxValue;

        public static readonly List<NeutralBilliardBall> All = new List<NeutralBilliardBall>();

        [Header("Física")]
        [SerializeField] float linearDamping = 0.45f;
        [SerializeField] float angularDamping = 0.6f;
        [SerializeField] float maxSpeed = 14f;

        [Header("Crédito de puntos")]
        [Tooltip("Si esta bola es golpeada por otra bola neutra que un jugador tocó hace menos de X s, el crédito pasa en cadena.")]
        [SerializeField] float chainCreditWindow = 2.5f;

        [Header("Visuales")]
        [SerializeField] Renderer bodyRenderer;
        [SerializeField] Transform fxRoot;
        [Tooltip("Anillo bajo la bola que se tiñe con el color del último jugador que la influyó.")]
        [SerializeField] Renderer influenceRing;

        public NetworkVariable<int> ColorIndex = new NetworkVariable<int>(0);
        public NetworkVariable<ulong> LastInfluencerClientId = new NetworkVariable<ulong>(NoInfluencer);

        public Rigidbody Body { get; private set; }

        public bool IsPocketed { get; private set; }

        public bool IsAvailable => IsSpawned && !IsPocketed;

        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        SphereCollider sphereCollider;
        MaterialPropertyBlock block;
        float lastInfluenceTime = -999f;
        Vector3 serverHomePosition;

        void Awake()
        {
            Body = GetComponent<Rigidbody>();
            sphereCollider = GetComponent<SphereCollider>();
            block = new MaterialPropertyBlock();

            Body.linearDamping = linearDamping;
            Body.angularDamping = angularDamping;
            Body.maxAngularVelocity = 50f;
            Body.interpolation = RigidbodyInterpolation.Interpolate;
            Body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        }

        public override void OnNetworkSpawn()
        {
            All.Add(this);
            IsPocketed = false;

            ColorIndex.OnValueChanged += OnColorChanged;
            LastInfluencerClientId.OnValueChanged += OnInfluencerChanged;
            ApplyColor(ColorIndex.Value);
            ApplyInfluenceRing(LastInfluencerClientId.Value);

            if (IsServer)
            {
                serverHomePosition = transform.position;
            }
            else if (GetComponent<NetworkRigidbody>() == null)
            {
                Body.isKinematic = true;
            }
        }

        public override void OnNetworkDespawn()
        {
            All.Remove(this);
            ColorIndex.OnValueChanged -= OnColorChanged;
            LastInfluencerClientId.OnValueChanged -= OnInfluencerChanged;
        }

        // ------------------------------------------------------------------
        // Servidor
        // ------------------------------------------------------------------

        public void ServerInitialize(int colorIndex)
        {
            if (!IsServer) return;
            ColorIndex.Value = colorIndex;
            LastInfluencerClientId.Value = NoInfluencer;
            lastInfluenceTime = -999f;
            serverHomePosition = transform.position;
        }

        public void RegisterInfluence(ulong clientId)
        {
            RegisterInfluence(clientId, Time.time);
        }

        void RegisterInfluence(ulong clientId, float influenceTime)
        {
            if (!IsServer || IsPocketed) return;
            lastInfluenceTime = influenceTime;
            if (LastInfluencerClientId.Value != clientId) LastInfluencerClientId.Value = clientId;
        }

        public bool TryGetLastInfluencer(out ulong clientId)
        {
            clientId = LastInfluencerClientId.Value;
            return clientId != NoInfluencer;
        }

        public void ServerMarkPocketed()
        {
            if (!IsServer) return;
            IsPocketed = true;
            if (!Body.isKinematic)
            {
                Body.linearVelocity = Vector3.zero;
                Body.angularVelocity = Vector3.zero;
            }
            sphereCollider.enabled = false;
        }

        void OnCollisionEnter(Collision collision)
        {
            if (!IsServer || !IsSpawned || IsPocketed) return;

            Rigidbody other = collision.rigidbody;
            if (other == null) return;

            if (other.TryGetComponent(out MagneticPlayerBall player))
            {
                if (player.IsSpawned && !player.IsRespawning.Value) RegisterInfluence(player.OwnerClientId);
                return;
            }

            // Carambola: una bola neutra recién influida transmite el crédito a la que golpea.
            if (other.TryGetComponent(out NeutralBilliardBall neutral) && neutral.IsAvailable)
            {
                bool otherHasOwner = neutral.LastInfluencerClientId.Value != NoInfluencer;
                bool recent = Time.time - neutral.lastInfluenceTime <= chainCreditWindow;
                bool newer = neutral.lastInfluenceTime > lastInfluenceTime;
                if (otherHasOwner && recent && newer)
                {
                    RegisterInfluence(neutral.LastInfluencerClientId.Value, neutral.lastInfluenceTime);
                }
            }
        }

        void FixedUpdate()
        {
            if (!IsServer || !IsSpawned || IsPocketed) return;

            Vector3 velocity = Body.linearVelocity;
            Vector3 flat = new Vector3(velocity.x, 0f, velocity.z);
            if (flat.sqrMagnitude > maxSpeed * maxSpeed)
            {
                flat = flat.normalized * maxSpeed;
                Body.linearVelocity = new Vector3(flat.x, velocity.y, flat.z);
            }

            // Seguridad: si atraviesa la mesa, vuelve a su posición del rack sin dar puntos.
            if (transform.position.y < -3f)
            {
                Body.linearVelocity = Vector3.zero;
                Body.angularVelocity = Vector3.zero;
                var networkTransform = GetComponent<NetworkTransform>();
                if (networkTransform != null) networkTransform.Teleport(serverHomePosition, Quaternion.identity, transform.localScale);
                else transform.position = serverHomePosition;
                Body.position = serverHomePosition;
            }
        }

        // ------------------------------------------------------------------
        // Visuales (todos los clientes)
        // ------------------------------------------------------------------

        void OnColorChanged(int previous, int current) => ApplyColor(current);

        void OnInfluencerChanged(ulong previous, ulong current) => ApplyInfluenceRing(current);

        void ApplyColor(int index)
        {
            if (bodyRenderer == null) return;
            Color color = MagneticPalette.GetNeutralColor(index);
            bodyRenderer.GetPropertyBlock(block);
            block.SetColor(BaseColorId, color);
            bodyRenderer.SetPropertyBlock(block);
        }

        void ApplyInfluenceRing(ulong clientId)
        {
            if (influenceRing == null) return;

            int slot = -1;
            var gm = MagneticPoolGameManager.Instance;
            if (clientId != NoInfluencer && gm != null && gm.IsSpawned) slot = gm.GetSlotForClient(clientId);

            influenceRing.enabled = slot >= 0;
            if (slot < 0) return;

            Color color = MagneticPalette.GetPlayerColor(slot);
            influenceRing.GetPropertyBlock(block);
            block.SetColor(BaseColorId, color);
            block.SetColor(EmissionColorId, color * 1.5f);
            influenceRing.SetPropertyBlock(block);
        }

        void LateUpdate()
        {
            // El anillo no rueda con la bola.
            if (fxRoot != null) fxRoot.rotation = Quaternion.identity;
        }
    }
}
