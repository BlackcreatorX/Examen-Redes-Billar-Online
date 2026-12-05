using UnityEngine;
using Unity.Netcode;
using Unity.Netcode.Components;

// Devuelve a la mesa las bolas que se salen por accidente.
// Va en un objeto normal de la escena (no necesita NetworkObject).
// Solo actúa en el servidor, llamado desde BallController_R.
public class ReaparicionBolas_R : MonoBehaviour
{
    [Header("Referencias")]
    [Tooltip("Objeto SuperficieMesa (su Box Collider define la altura y el área del paño).")]
    [SerializeField] private Collider superficieMesa;

    [Tooltip("Punto donde reaparece la bola blanca (el mismo SpawnBlanca de BallSpawner_R).")]
    [SerializeField] private Transform spawnBlanca;

    [Header("Altura")]
    [Tooltip("Debe coincidir con 'Altura Bolas' de BallSpawner_R.")]
    [SerializeField] private float alturaBlanca = 0.05f;

    [Tooltip("Cuánto por debajo del paño se considera que una bola se cayó.")]
    [SerializeField] private float margenCaida = 0.5f;

    [Header("Bolas de color")]
    [Tooltip("Distancia mínima al borde del paño para reaparecer (evita bandas y troneras).")]
    [SerializeField] private float margenBorde = 1f;

    [SerializeField] private int intentosMaximos = 30;

    // Altura por debajo de la cual una bola se considera caída.
    public float UmbralCaida
    {
        get
        {
            if (superficieMesa == null)
            {
                return float.NegativeInfinity;
            }

            return superficieMesa.bounds.max.y - margenCaida;
        }
    }

    // Solo el servidor.
    public void Reaparecer(BallController_R bola)
    {
        if (NetworkManager.Singleton == null ||
            !NetworkManager.Singleton.IsServer ||
            bola == null ||
            superficieMesa == null)
        {
            return;
        }

        float radio = ObtenerRadio(bola);
        Vector3 posicion;

        if (bola.EsBlanca)
        {
            posicion = ObtenerPosicionBlanca();

            // Si hay otra bola encima del spawn, se busca un punto libre.
            if (spawnBlanca == null || !EstaLibre(posicion, radio))
            {
                posicion = BuscarPuntoLibre(radio);
            }

            Debug.Log("La bola blanca se cayó y reaparece.");
        }
        else
        {
            posicion = BuscarPuntoLibre(radio);

            Debug.Log("Una bola de color se cayó y reaparece: " + bola.name);
        }

        Recolocar(bola, posicion);
    }

    private Vector3 ObtenerPosicionBlanca()
    {
        if (spawnBlanca == null)
        {
            return CentroDelPano(0.2f);
        }

        return spawnBlanca.position + spawnBlanca.up * alturaBlanca;
    }

    private Vector3 CentroDelPano(float radio)
    {
        Bounds limites = superficieMesa.bounds;

        return new Vector3(
            limites.center.x,
            limites.max.y + radio + 0.02f,
            limites.center.z
        );
    }

    private Vector3 BuscarPuntoLibre(float radio)
    {
        Bounds limites = superficieMesa.bounds;

        // Si el margen es demasiado grande para la mesa, se reduce.
        float margenX = Mathf.Min(margenBorde, limites.extents.x * 0.9f);
        float margenZ = Mathf.Min(margenBorde, limites.extents.z * 0.9f);

        float altura = limites.max.y + radio + 0.02f;

        for (int i = 0; i < intentosMaximos; i++)
        {
            float x = Random.Range(limites.min.x + margenX, limites.max.x - margenX);
            float z = Random.Range(limites.min.z + margenZ, limites.max.z - margenZ);

            Vector3 candidato = new Vector3(x, altura, z);

            if (EstaLibre(candidato, radio))
            {
                return candidato;
            }
        }

        Debug.LogWarning("No se encontró un punto libre para reaparecer. " +
                         "Se usa el centro de la mesa.");

        return CentroDelPano(radio);
    }

    // True si no hay ninguna bola (ni otro collider sólido) en ese punto.
    private bool EstaLibre(Vector3 posicion, float radio)
    {
        return !Physics.CheckSphere(
            posicion,
            radio * 0.95f,
            ~0,
            QueryTriggerInteraction.Ignore
        );
    }

    private float ObtenerRadio(BallController_R bola)
    {
        SphereCollider esfera = bola.GetComponent<SphereCollider>();

        if (esfera == null)
        {
            return 0.2376f;
        }

        Vector3 escala = bola.transform.lossyScale;

        float mayor = Mathf.Max(
            Mathf.Abs(escala.x),
            Mathf.Abs(escala.y),
            Mathf.Abs(escala.z));

        return esfera.radius * mayor;
    }

    private void Recolocar(BallController_R bola, Vector3 posicion)
    {
        Rigidbody rb = bola.GetComponent<Rigidbody>();

        if (rb != null)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }

        NetworkTransform redTransform = bola.GetComponent<NetworkTransform>();

        if (redTransform != null)
        {
            // Teleport evita que los clientes interpolen la bola por toda la mesa.
            redTransform.Teleport(
                posicion,
                bola.transform.rotation,
                bola.transform.localScale
            );
        }
        else
        {
            bola.transform.position = posicion;
        }

        if (rb != null)
        {
            rb.position = posicion;
        }
    }
}