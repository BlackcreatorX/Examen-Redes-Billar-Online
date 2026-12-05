using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace CaosMagnetico
{
    [RequireComponent(typeof(Rigidbody), typeof(SphereCollider))]
    public class MagneticPlayerBall : NetworkBehaviour
    {
        public static readonly List<MagneticPlayerBall> All = new List<MagneticPlayerBall>();
        public static MagneticPlayerBall Local { get; private set; }

        [Header("Movimiento")]
        [SerializeField] float moveAcceleration = 20f;
        [SerializeField] float maxSpeed = 9f;
        [SerializeField] float linearDamping = 0.6f;
        [SerializeField] float angularDamping = 0.8f;

        [Header("Energía magnética (compartida)")]
        [SerializeField] float maxEnergy = 100f;
        [SerializeField] float energyRegenPerSecond = 18f;
        [SerializeField] float energyRegenDelay = 0.6f;

        [Header("Pulso de Atracción (clic izquierdo mantenido)")]
        [SerializeField] float attractRadius = 4f;
        [SerializeField, Range(10f, 180f)] float attractConeHalfAngle = 70f;
        [SerializeField] float attractAcceleration = 22f;
        [SerializeField] float attractDrainPerSecond = 28f;
        [SerializeField] float holdDistance = 0.75f;
        [SerializeField] float holdStiffness = 6f;

        [Header("Pulso de Repulsión (clic derecho)")]
        [SerializeField] float repulseRadius = 4.5f;
        [Tooltip("Cambio de velocidad (u/s) aplicado a una bola en el centro de la onda.")]
        [SerializeField] float repulseVelocityChange = 9f;
        [SerializeField] float repulsePlayerMultiplier = 1.2f;
        [SerializeField] float repulseEnergyCost = 35f;
        [SerializeField] float repulseCooldown = 0.6f;

        [Header("Red")]
        [SerializeField] float aimSendInterval = 0.05f;
        [SerializeField] float aimSendAngleThreshold = 3f;

        [Header("Visuales (hijos del prefab)")]
        [SerializeField] Renderer bodyRenderer;
        [SerializeField] Renderer colorMarker;
        [SerializeField] Transform fxRoot;
        [SerializeField] Renderer colorRing;
        [SerializeField] Transform attractField;
        [SerializeField] Transform repulseWave;
        [SerializeField] Transform aimPivot;
        [SerializeField] float repulseWaveDuration = 0.35f;

        // ---- Estado replicado (escribe solo el servidor) ----
        public NetworkVariable<float> Energy = new NetworkVariable<float>(100f);
        public NetworkVariable<int> Slot = new NetworkVariable<int>(-1);
        public NetworkVariable<bool> IsAttracting = new NetworkVariable<bool>(false);
        public NetworkVariable<bool> IsRespawning = new NetworkVariable<bool>(false);
        public NetworkVariable<Vector2> AimDirection = new NetworkVariable<Vector2>(Vector2.up);

        public float MaxEnergy => maxEnergy;
        public float RepulseEnergyCost => repulseEnergyCost;
        public Rigidbody Body => rb;

        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        Rigidbody rb;
        SphereCollider sphereCollider;
        NetworkTransform networkTransform;
        MaterialPropertyBlock block;
        Camera cachedCamera;

        // ---- Estado del dueño (entrada local) ----
        Vector2 lastSentMove;
        Vector2 lastSentAim = Vector2.up;
        bool lastSentAttract;
        float nextAimSendTime;
        Vector2 localAim = Vector2.up;

        // ---- Estado del servidor ----
        Vector2 serverMove;
        Vector2 serverAim = Vector2.up;
        bool serverAttractHeld;
        float serverEnergy;
        float lastEnergySpendTime = -999f;
        float nextRepulseTime;
        Coroutine respawnRoutine;

        // ---- Visual ----
        Coroutine waveRoutine;
        Color waveBaseColor = new Color(1f, 0.35f, 0.12f, 0.35f);
        Color waveEmissionColor = new Color(1f, 0.27f, 0f) * 3f;

        void Awake()
        {
            rb = GetComponent<Rigidbody>();
            sphereCollider = GetComponent<SphereCollider>();
            networkTransform = GetComponent<NetworkTransform>();
            block = new MaterialPropertyBlock();

            // API de Unity 6: linearDamping / angularDamping (antes drag / angularDrag).
            rb.linearDamping = linearDamping;
            rb.angularDamping = angularDamping;
            rb.maxAngularVelocity = 50f;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

            if (repulseWave != null)
            {
                var waveRenderer = repulseWave.GetComponent<Renderer>();
                if (waveRenderer != null && waveRenderer.sharedMaterial != null)
                {
                    if (waveRenderer.sharedMaterial.HasProperty(BaseColorId)) waveBaseColor = waveRenderer.sharedMaterial.GetColor(BaseColorId);
                    if (waveRenderer.sharedMaterial.HasProperty(EmissionColorId)) waveEmissionColor = waveRenderer.sharedMaterial.GetColor(EmissionColorId);
                }
                repulseWave.gameObject.SetActive(false);
            }
            if (attractField != null) attractField.gameObject.SetActive(false);
        }

        public override void OnNetworkSpawn()
        {
            All.Add(this);
            if (IsOwner) Local = this;

            Slot.OnValueChanged += OnSlotChanged;
            IsRespawning.OnValueChanged += OnRespawningChanged;
            ApplySlotColor(Slot.Value);
            ApplyRespawnVisual(IsRespawning.Value);

            if (IsServer)
            {
                serverEnergy = maxEnergy;
                Energy.Value = maxEnergy;

                var gm = MagneticPoolGameManager.Instance;
                if (gm != null && gm.IsSpawned) gm.RegisterPlayer(this);
            }
            else if (GetComponent<NetworkRigidbody>() == null)
            {
                // Respaldo por si olvidaste el NetworkRigidbody: en clientes la física no se simula.
                rb.isKinematic = true;
            }
        }

        public override void OnNetworkDespawn()
        {
            All.Remove(this);
            if (Local == this) Local = null;

            Slot.OnValueChanged -= OnSlotChanged;
            IsRespawning.OnValueChanged -= OnRespawningChanged;
            StopAllCoroutines();
            respawnRoutine = null;
            waveRoutine = null;

            if (IsServer)
            {
                var gm = MagneticPoolGameManager.Instance;
                if (gm != null && gm.IsSpawned) gm.UnregisterPlayer(OwnerClientId);
            }
        }

        // ==================================================================
        // DUEÑO: lectura de entrada y envío al servidor
        // ==================================================================

        void Update()
        {
            if (!IsSpawned || !IsOwner) return;

            var keyboard = Keyboard.current;
            var mouse = Mouse.current;
            if (keyboard == null || mouse == null) return;

            bool blocked = MagneticPoolUI.IsLocalInputBlocked;

            // --- WASD relativo a la cámara (proyectado en el plano de la mesa) ---
            Vector2 raw = Vector2.zero;
            if (!blocked)
            {
                if (keyboard.wKey.isPressed) raw.y += 1f;
                if (keyboard.sKey.isPressed) raw.y -= 1f;
                if (keyboard.dKey.isPressed) raw.x += 1f;
                if (keyboard.aKey.isPressed) raw.x -= 1f;
            }
            Vector2 move = CameraRelative(raw.normalized);

            // --- Apuntado con el ratón sobre el plano de la mesa ---
            if (!blocked) UpdateLocalAim(mouse.position.ReadValue());

            bool pointerOverUI = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            bool attract = !blocked && !pointerOverUI && mouse.leftButton.isPressed;
            bool repulse = !blocked && !pointerOverUI && mouse.rightButton.wasPressedThisFrame;

            bool importantChange = (move - lastSentMove).sqrMagnitude > 0.0001f || attract != lastSentAttract;
            bool aimChanged = Vector2.Angle(localAim, lastSentAim) > aimSendAngleThreshold;

            if (importantChange || (aimChanged && Time.unscaledTime >= nextAimSendTime))
            {
                lastSentMove = move;
                lastSentAttract = attract;
                lastSentAim = localAim;
                nextAimSendTime = Time.unscaledTime + aimSendInterval;
                SubmitInputRpc(move, localAim, attract);
            }

            if (repulse) RepulseRpc(localAim);
        }

        Camera GetCamera()
        {
            if (cachedCamera == null || !cachedCamera.isActiveAndEnabled) cachedCamera = Camera.main;
            return cachedCamera;
        }

        Vector2 CameraRelative(Vector2 input)
        {
            if (input.sqrMagnitude < 0.0001f) return Vector2.zero;
            Camera cam = GetCamera();
            if (cam == null) return input;

            Vector3 forward = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.0001f) forward = Vector3.ProjectOnPlane(cam.transform.up, Vector3.up);
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward);

            Vector3 world = forward * input.y + right * input.x;
            return Vector2.ClampMagnitude(new Vector2(world.x, world.z), 1f);
        }

        void UpdateLocalAim(Vector2 screenPosition)
        {
            Camera cam = GetCamera();
            if (cam == null) return;

            Ray ray = cam.ScreenPointToRay(screenPosition);
            Plane tablePlane = new Plane(Vector3.up, new Vector3(0f, transform.position.y, 0f));
            if (!tablePlane.Raycast(ray, out float enter)) return;

            Vector3 delta = ray.GetPoint(enter) - transform.position;
            Vector2 aim = new Vector2(delta.x, delta.z);
            if (aim.sqrMagnitude > 0.01f) localAim = aim.normalized;
        }

        // ==================================================================
        // RPCs cliente -> servidor (solo el dueño puede invocarlos)
        // ==================================================================

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void SubmitInputRpc(Vector2 move, Vector2 aim, bool attract)
        {
            serverMove = Vector2.ClampMagnitude(move, 1f);
            if (aim.sqrMagnitude > 0.0001f) serverAim = aim.normalized;
            serverAttractHeld = attract;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void RepulseRpc(Vector2 aim)
        {
            if (aim.sqrMagnitude > 0.0001f) serverAim = aim.normalized;
            if (!CanAct()) return;
            if (Time.time < nextRepulseTime || serverEnergy < repulseEnergyCost) return;

            serverEnergy -= repulseEnergyCost;
            lastEnergySpendTime = Time.time;
            nextRepulseTime = Time.time + repulseCooldown;
            PushEnergyToNetwork(true);

            Vector3 origin = rb.position;

            foreach (var neutral in NeutralBilliardBall.All)
            {
                if (!neutral.IsAvailable) continue;
                if (ApplyRadialPush(neutral.Body, origin, repulseVelocityChange))
                {
                    neutral.RegisterInfluence(OwnerClientId);
                }
            }

            foreach (var other in All)
            {
                if (other == this || !other.IsSpawned || other.IsRespawning.Value) continue;
                ApplyRadialPush(other.Body, origin, repulseVelocityChange * repulsePlayerMultiplier);
            }

            PlayRepulseFxRpc();
        }

        bool ApplyRadialPush(Rigidbody target, Vector3 origin, float strength)
        {
            if (target == null || target.isKinematic) return false;

            Vector3 offset = target.position - origin;
            offset.y = 0f;
            float distance = offset.magnitude;
            if (distance > repulseRadius) return false;

            Vector3 dir = distance > 0.001f ? offset / distance : Random.insideUnitSphere;
            dir.y = 0f;
            dir.Normalize();

            float falloff = Mathf.Lerp(1f, 0.35f, distance / repulseRadius);
            target.AddForce(dir * strength * falloff, ForceMode.VelocityChange);
            return true;
        }

        // ==================================================================
        // SERVIDOR: simulación
        // ==================================================================

        bool CanAct()
        {
            if (IsRespawning.Value) return false;
            var gm = MagneticPoolGameManager.Instance;
            return gm == null || !gm.IsSpawned || gm.State.Value != MatchState.Finished;
        }

        void FixedUpdate()
        {
            if (!IsSpawned || !IsServer) return;
            if (IsRespawning.Value) return;

            float dt = Time.fixedDeltaTime;
            bool canAct = CanAct();

            // --- Movimiento ---
            Vector2 move = canAct ? serverMove : Vector2.zero;
            rb.AddForce(new Vector3(move.x, 0f, move.y) * moveAcceleration, ForceMode.Acceleration);

            Vector3 velocity = rb.linearVelocity;
            Vector3 flat = new Vector3(velocity.x, 0f, velocity.z);
            if (flat.sqrMagnitude > maxSpeed * maxSpeed)
            {
                flat = flat.normalized * maxSpeed;
                rb.linearVelocity = new Vector3(flat.x, velocity.y, flat.z);
            }

            // --- Energía + Atracción ---
            bool attracting = canAct && serverAttractHeld && serverEnergy > 0.5f;
            if (attracting)
            {
                serverEnergy = Mathf.Max(0f, serverEnergy - attractDrainPerSecond * dt);
                lastEnergySpendTime = Time.time;
                ApplyAttraction();
            }
            else if (Time.time - lastEnergySpendTime >= energyRegenDelay)
            {
                serverEnergy = Mathf.Min(maxEnergy, serverEnergy + energyRegenPerSecond * dt);
            }
            PushEnergyToNetwork(false);

            if (IsAttracting.Value != attracting) IsAttracting.Value = attracting;
            if (Vector2.Angle(AimDirection.Value, serverAim) > 2f) AimDirection.Value = serverAim;

            // --- Seguridad: si se sale de la mesa por cualquier motivo, cuenta como caída ---
            if (transform.position.y < -3f)
            {
                var gm = MagneticPoolGameManager.Instance;
                if (gm != null && gm.IsSpawned) gm.OnPlayerPocketed(this, -1);
                else ServerBeginRespawn(3f);
            }
        }

        void ApplyAttraction()
        {
            Vector3 origin = rb.position;
            Vector3 aim = new Vector3(serverAim.x, 0f, serverAim.y);
            float cosLimit = Mathf.Cos(attractConeHalfAngle * Mathf.Deg2Rad);

            foreach (var neutral in NeutralBilliardBall.All)
            {
                if (!neutral.IsAvailable) continue;
                Rigidbody target = neutral.Body;
                if (target == null || target.isKinematic) continue;

                Vector3 offset = target.position - origin;
                offset.y = 0f;
                float distance = offset.magnitude;
                if (distance > attractRadius || distance < 0.001f) continue;

                Vector3 dir = offset / distance;
                bool insideCone = Vector3.Dot(dir, aim) >= cosLimit;
                bool veryClose = distance <= holdDistance * 1.5f;
                if (!insideCone && !veryClose) continue;

                if (distance > holdDistance)
                {
                    // Tirón gravitacional: más fuerte cuanto más cerca.
                    float falloff = Mathf.Lerp(1f, 0.4f, distance / attractRadius);
                    target.AddForce(-dir * attractAcceleration * falloff, ForceMode.Acceleration);
                }
                else
                {
                    // "Arrastre": la bola queda pegada a holdDistance y copia la velocidad del jugador.
                    Vector3 desired = origin + dir * holdDistance;
                    Vector3 relativeVelocity = target.linearVelocity - rb.linearVelocity;
                    relativeVelocity.y = 0f;
                    Vector3 spring = (desired - target.position) * holdStiffness * 2f;
                    spring.y = 0f;
                    target.AddForce(spring - relativeVelocity * holdStiffness, ForceMode.Acceleration);
                }

                neutral.RegisterInfluence(OwnerClientId);
            }
        }

        void PushEnergyToNetwork(bool force)
        {
            // Solo replicamos cambios de >= 0.5 o al llegar a los límites para no saturar la red.
            float current = Energy.Value;
            bool atLimit = (serverEnergy <= 0f && current > 0f) || (serverEnergy >= maxEnergy && current < maxEnergy);
            if (force || atLimit || Mathf.Abs(current - serverEnergy) >= 0.5f)
            {
                Energy.Value = serverEnergy;
            }
        }

        // ==================================================================
        // SERVIDOR: slots, caídas y respawn
        // ==================================================================

        public void ServerAssignSlot(int slot)
        {
            if (!IsServer) return;
            Slot.Value = slot;
        }
        public void ServerBeginRespawn(float delay)
        {
            if (!IsServer || IsRespawning.Value) return;

            IsRespawning.Value = true;
            IsAttracting.Value = false;
            serverMove = Vector2.zero;
            serverAttractHeld = false;

            StopPhysics();
            rb.isKinematic = true;
            sphereCollider.enabled = false;

            if (respawnRoutine != null) StopCoroutine(respawnRoutine);
            respawnRoutine = StartCoroutine(RespawnAfter(delay));
        }

        IEnumerator RespawnAfter(float delay)
        {
            yield return new WaitForSeconds(delay);

            var gm = MagneticPoolGameManager.Instance;
            Vector3 spot = gm != null ? gm.FindFreeSpotNearCenter(this) : new Vector3(0f, 0.25f, 0f);
            FinishRespawnAt(spot);
            respawnRoutine = null;
        }
        public void ServerResetForRound(Vector3 position)
        {
            if (!IsServer) return;

            if (respawnRoutine != null)
            {
                StopCoroutine(respawnRoutine);
                respawnRoutine = null;
            }
            serverMove = Vector2.zero;
            serverAttractHeld = false;
            serverEnergy = maxEnergy;
            nextRepulseTime = 0f;
            PushEnergyToNetwork(true);
            IsAttracting.Value = false;

            FinishRespawnAt(position);
        }

        void FinishRespawnAt(Vector3 position)
        {
            rb.isKinematic = true;
            if (networkTransform != null && networkTransform.IsSpawned)
            {
                // Teleport evita que los clientes interpolen el "salto" desde la tronera.
                networkTransform.Teleport(position, Quaternion.identity, transform.localScale);
            }
            else
            {
                transform.SetPositionAndRotation(position, Quaternion.identity);
            }
            rb.position = position;
            rb.rotation = Quaternion.identity;

            rb.isKinematic = false;
            StopPhysics();
            sphereCollider.enabled = true;
            IsRespawning.Value = false;
        }

        void StopPhysics()
        {
            if (rb.isKinematic) return;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }

        // ==================================================================
        // VISUALES (todos los clientes)
        // ==================================================================

        void OnSlotChanged(int previous, int current) => ApplySlotColor(current);

        void OnRespawningChanged(bool previous, bool current) => ApplyRespawnVisual(current);

        void ApplySlotColor(int slot)
        {
            Color color = MagneticPalette.GetPlayerColor(slot);
            SetRendererColor(colorMarker, color, color * 0.6f);
            SetRendererColor(colorRing, color, color * 2f);
        }

        void SetRendererColor(Renderer target, Color baseColor, Color emission)
        {
            if (target == null) return;
            target.GetPropertyBlock(block);
            block.SetColor(BaseColorId, baseColor);
            block.SetColor(EmissionColorId, emission);
            target.SetPropertyBlock(block);
        }

        void ApplyRespawnVisual(bool respawning)
        {
            if (bodyRenderer != null) bodyRenderer.enabled = !respawning;
            if (colorMarker != null) colorMarker.enabled = !respawning;
            if (fxRoot != null) fxRoot.gameObject.SetActive(!respawning);
            if (!IsServer && sphereCollider != null) sphereCollider.enabled = !respawning;
        }

        void LateUpdate()
        {
            if (!IsSpawned || fxRoot == null) return;

            // Los efectos no deben girar con la bola al rodar.
            fxRoot.rotation = Quaternion.identity;

            // Flecha de apuntado: el dueño usa su entrada local (sin latencia), el resto la replicada.
            Vector2 aim = IsOwner ? localAim : AimDirection.Value;
            if (aimPivot != null && aim.sqrMagnitude > 0.0001f)
            {
                aimPivot.rotation = Quaternion.LookRotation(new Vector3(aim.x, 0f, aim.y), Vector3.up);
            }

            if (attractField != null)
            {
                bool show = IsAttracting.Value && !IsRespawning.Value;
                if (attractField.gameObject.activeSelf != show) attractField.gameObject.SetActive(show);
                if (show)
                {
                    float pulse = 1f + Mathf.Sin(Time.time * 12f) * 0.04f;
                    float diameter = attractRadius * 2f * pulse;
                    attractField.localScale = new Vector3(diameter, attractField.localScale.y, diameter);
                    attractField.Rotate(Vector3.up, 90f * Time.deltaTime, Space.World);
                }
            }
        }

        [Rpc(SendTo.ClientsAndHost)]
        void PlayRepulseFxRpc()
        {
            if (repulseWave == null) return;
            if (waveRoutine != null) StopCoroutine(waveRoutine);
            waveRoutine = StartCoroutine(RepulseWaveAnimation());
        }

        IEnumerator RepulseWaveAnimation()
        {
            Renderer waveRenderer = repulseWave.GetComponent<Renderer>();
            repulseWave.gameObject.SetActive(true);
            float thickness = repulseWave.localScale.y;
            float elapsed = 0f;

            while (elapsed < repulseWaveDuration)
            {
                float t = elapsed / repulseWaveDuration;
                float diameter = Mathf.Lerp(0.5f, repulseRadius * 2f, 1f - (1f - t) * (1f - t));
                repulseWave.localScale = new Vector3(diameter, thickness, diameter);

                if (waveRenderer != null)
                {
                    float fade = 1f - t;
                    Color baseColor = waveBaseColor;
                    baseColor.a = waveBaseColor.a * fade;
                    waveRenderer.GetPropertyBlock(block);
                    block.SetColor(BaseColorId, baseColor);
                    block.SetColor(EmissionColorId, waveEmissionColor * fade);
                    waveRenderer.SetPropertyBlock(block);
                }

                elapsed += Time.deltaTime;
                yield return null;
            }

            repulseWave.gameObject.SetActive(false);
            waveRoutine = null;
        }
    }
}
