using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace CaosMagnetico
{
    /// <summary>
    /// Tronera de la mesa. La detección corre SOLO en el servidor y delega la puntuación al
    /// MagneticPoolGameManager, que después ordena a todos los clientes reproducir los efectos
    /// (partículas, sonido y destello) mediante un RPC con el pocketId.
    /// No necesita NetworkObject: es un MonoBehaviour de escena con un collider IsTrigger.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class PocketTrigger : MonoBehaviour
    {
        public static readonly List<PocketTrigger> All = new List<PocketTrigger>();

        [Tooltip("Identificador único 0-5. Debe ser distinto en cada tronera.")]
        [SerializeField] int pocketId;

        [Header("Efectos (opcionales)")]
        [SerializeField] ParticleSystem particles;
        [SerializeField] AudioSource audioSource;
        [SerializeField] AudioClip scoreClip;
        [SerializeField] AudioClip penaltyClip;
        [SerializeField] Renderer flashRenderer;
        [SerializeField] Light flashLight;
        [SerializeField] Color scoreColor = new Color(1f, 0.78f, 0.25f);
        [SerializeField] Color penaltyColor = new Color(1f, 0.15f, 0.1f);
        [SerializeField] float flashDuration = 0.6f;
        [SerializeField] float flashEmissionIntensity = 4f;
        [SerializeField] float flashLightIntensity = 6f;

        public int PocketId => pocketId;

        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        static AudioClip generatedScoreClip;
        static AudioClip generatedPenaltyClip;

        MaterialPropertyBlock block;
        Coroutine flashRoutine;

        void Reset()
        {
            GetComponent<Collider>().isTrigger = true;
        }

        void Awake()
        {
            GetComponent<Collider>().isTrigger = true;
            block = new MaterialPropertyBlock();
            if (flashLight != null) flashLight.intensity = 0f;
        }

        void OnEnable() => All.Add(this);

        void OnDisable() => All.Remove(this);

        public static PocketTrigger FindById(int id)
        {
            foreach (var pocket in All)
            {
                if (pocket.pocketId == id) return pocket;
            }
            return null;
        }

        void OnTriggerEnter(Collider other)
        {
            // Autoridad de servidor: los clientes ignoran por completo la detección.
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer) return;

            MagneticPoolGameManager gm = MagneticPoolGameManager.Instance;
            if (gm == null || !gm.IsSpawned) return;

            Rigidbody body = other.attachedRigidbody;
            if (body == null) return;

            if (body.TryGetComponent(out NeutralBilliardBall neutral))
            {
                if (neutral.IsAvailable) gm.OnNeutralPocketed(neutral, pocketId);
                return;
            }

            if (body.TryGetComponent(out MagneticPlayerBall player))
            {
                if (player.IsSpawned && !player.IsRespawning.Value) gm.OnPlayerPocketed(player, pocketId);
            }
        }

        /// <summary>Efectos locales; los invoca el RPC del GameManager en cada cliente.</summary>
        public void PlayLocalFx(bool penalty)
        {
            Color color = penalty ? penaltyColor : scoreColor;

            if (particles != null)
            {
                var main = particles.main;
                main.startColor = color;
                particles.Play(true);
            }

            if (audioSource != null)
            {
                AudioClip clip = penalty
                    ? (penaltyClip != null ? penaltyClip : GetGeneratedPenaltyClip())
                    : (scoreClip != null ? scoreClip : GetGeneratedScoreClip());
                audioSource.PlayOneShot(clip);
            }

            if (flashRoutine != null) StopCoroutine(flashRoutine);
            flashRoutine = StartCoroutine(Flash(color));
        }

        IEnumerator Flash(Color color)
        {
            if (flashLight != null) flashLight.color = color;

            float elapsed = 0f;
            while (elapsed < flashDuration)
            {
                float k = 1f - elapsed / flashDuration;
                SetFlash(color, k);
                elapsed += Time.deltaTime;
                yield return null;
            }
            SetFlash(color, 0f);
            flashRoutine = null;
        }

        void SetFlash(Color color, float amount)
        {
            if (flashRenderer != null)
            {
                flashRenderer.GetPropertyBlock(block);
                block.SetColor(EmissionColorId, color * (flashEmissionIntensity * amount));
                flashRenderer.SetPropertyBlock(block);
            }
            if (flashLight != null) flashLight.intensity = flashLightIntensity * amount;
        }

        // ------------------------------------------------------------------
        // Sonidos procedurales (sin assets externos)
        // ------------------------------------------------------------------

        static AudioClip GetGeneratedScoreClip()
        {
            if (generatedScoreClip == null)
            {
                // "Clack" de bola + campanita ascendente (880 Hz -> 1320 Hz).
                generatedScoreClip = BuildClip("PocketScore", 0.35f, t =>
                {
                    float clack = t < 0.02f ? (Random.value * 2f - 1f) * (1f - t / 0.02f) : 0f;
                    float freq = t < 0.12f ? 880f : 1320f;
                    float bell = Mathf.Sin(2f * Mathf.PI * freq * t) * Mathf.Exp(-t * 9f);
                    return clack * 0.6f + bell * 0.45f;
                });
            }
            return generatedScoreClip;
        }

        static AudioClip GetGeneratedPenaltyClip()
        {
            if (generatedPenaltyClip == null)
            {
                // Zumbido grave descendente (220 Hz -> 110 Hz) en onda cuadrada suave.
                generatedPenaltyClip = BuildClip("PocketPenalty", 0.45f, t =>
                {
                    float freq = Mathf.Lerp(220f, 110f, t / 0.45f);
                    float square = Mathf.Sign(Mathf.Sin(2f * Mathf.PI * freq * t));
                    return square * 0.25f * Mathf.Exp(-t * 4f);
                });
            }
            return generatedPenaltyClip;
        }

        static AudioClip BuildClip(string clipName, float duration, System.Func<float, float> wave)
        {
            const int sampleRate = 44100;
            int samples = Mathf.CeilToInt(duration * sampleRate);
            float[] data = new float[samples];
            for (int i = 0; i < samples; i++)
            {
                data[i] = Mathf.Clamp(wave(i / (float)sampleRate), -1f, 1f);
            }
            AudioClip clip = AudioClip.Create(clipName, samples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
