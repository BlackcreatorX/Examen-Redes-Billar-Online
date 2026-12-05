using UnityEngine;

// Mueve la cámara entre tres puntos según la fase de la partida:
// menú (antes de empezar), juego (vista cenital) y final (resultados).
// Va en la Main Camera.
public class CamaraController_R : MonoBehaviour
{
    [Header("Referencias")]
    [SerializeField] private GameManager_R gameManager;

    [Header("Puntos de cámara")]
    [Tooltip("Ángulo de lado mientras se conectan los jugadores.")]
    [SerializeField] private Transform puntoMenu;

    [Tooltip("Vista cenital durante la partida.")]
    [SerializeField] private Transform puntoJuego;

    [Tooltip("Ángulo de la pantalla de resultados.")]
    [SerializeField] private Transform puntoFinal;

    [Header("Transición")]
    [Tooltip("Más alto = la cámara llega más rápido.")]
    [SerializeField] private float suavizado = 2.5f;

    private void Start()
    {
        if (gameManager == null)
        {
            gameManager = FindFirstObjectByType<GameManager_R>();
        }

        // La cámara arranca directamente en el ángulo del menú.
        if (puntoMenu != null)
        {
            transform.SetPositionAndRotation(
                puntoMenu.position,
                puntoMenu.rotation
            );
        }
    }

    private void LateUpdate()
    {
        Transform destino = ElegirDestino();

        if (destino == null)
        {
            return;
        }

        // Suavizado exponencial: independiente de los FPS.
        float t = 1f - Mathf.Exp(-suavizado * Time.deltaTime);

        transform.position = Vector3.Lerp(transform.position, destino.position, t);
        transform.rotation = Quaternion.Slerp(transform.rotation, destino.rotation, t);
    }

    private Transform ElegirDestino()
    {
        if (gameManager == null)
        {
            return puntoMenu;
        }

        if (gameManager.PartidaTerminada)
        {
            return puntoFinal != null ? puntoFinal : puntoJuego;
        }

        if (gameManager.PartidaActiva)
        {
            return puntoJuego != null ? puntoJuego : puntoMenu;
        }

        return puntoMenu;
    }
}