using UnityEngine;
using Unity.Netcode;

// Detecta cuándo una bola entra en el trigger de una tronera.
// Va en el objeto "Detector" de cada una de las seis troneras.
// Si es la tronera activa, avisa al GameManager_R según el tipo de bola.
public class TroneraDetector_R : MonoBehaviour
{
    [Header("Identificación")]
    [Tooltip("Número de esta tronera (0 a 5). Debe ser distinto en cada una.")]
    [SerializeField] private int indiceTronera;

    [Header("Referencias")]
    [SerializeField] private GameManager_R gameManager;

    [Header("Indicador visual")]
    [Tooltip("Renderer del círculo de la tronera.")]
    [SerializeField] private Renderer renderTronera;
    [SerializeField] private Material materialActiva;
    [SerializeField] private Material materialInactiva;

    public int IndiceTronera
    {
        get { return indiceTronera; }
    }

    private void Start()
    {
        if (gameManager == null)
        {
            gameManager = FindFirstObjectByType<GameManager_R>();
        }

        if (gameManager == null)
        {
            Debug.LogError("Tronera " + indiceTronera + ": no se encontró GameManager_R.");
            return;
        }

        gameManager.AlCambiarTroneraActiva += ActualizarAspecto;

        // Estado inicial (normalmente ninguna activa).
        ActualizarAspecto(gameManager.TroneraActiva);
    }

    private void OnDestroy()
    {
        if (gameManager != null)
        {
            gameManager.AlCambiarTroneraActiva -= ActualizarAspecto;
        }
    }

    // Se ejecuta en todos los jugadores.
    private void ActualizarAspecto(int troneraActiva)
    {
        if (renderTronera == null)
        {
            return;
        }

        bool soyLaActiva = (troneraActiva == indiceTronera);

        Material material = soyLaActiva ? materialActiva : materialInactiva;

        if (material != null)
        {
            renderTronera.material = material;
        }
    }

    private void OnTriggerEnter(Collider other)
    {
        // Solo el servidor tiene autoridad para procesar esto.
        if (NetworkManager.Singleton == null ||
            !NetworkManager.Singleton.IsServer)
        {
            return;
        }

        if (gameManager == null)
        {
            return;
        }

        BallController_R bola =
            other.GetComponentInParent<BallController_R>();

        // Si lo que entró no es una bola, se ignora.
        if (bola == null)
        {
            return;
        }

        // Si la bola ya no está en la red (por ejemplo, ya fue retirada), se ignora.
        if (!bola.IsSpawned)
        {
            return;
        }

        // Si esta no es la tronera activa, la bola simplemente pasa por encima.
        if (gameManager.TroneraActiva != indiceTronera)
        {
            return;
        }

        if (bola.EsBlanca)
        {
            // Anula los puntos del tiro y devuelve la blanca a SpawnBlanca.
            gameManager.RegistrarBlancaEmbocada(bola);
            return;
        }

        // Bola de color: el GameManager cuenta el punto y la retira.
        gameManager.RegistrarBolaDeColorEmbocada(bola);
    }
}