using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

[RequireComponent(typeof(Rigidbody))]
public class BallController : NetworkBehaviour
{
    public static readonly Color[] Paleta =
    {
        new Color(0.15f, 0.40f, 1.00f),
        Color.white,
        new Color(1.00f, 0.55f, 0.00f),
        new Color(0.60f, 0.25f, 0.90f),
        Color.cyan,
        new Color(1.00f, 0.40f, 0.70f),
        new Color(0.10f, 0.10f, 0.10f),
        new Color(0.50f, 0.30f, 0.10f)
    };

    public static readonly string[] NombresColor =
        { "Azul", "Blanca", "Naranja", "Morada", "Cian", "Rosa", "Negra", "Café" };

    [Header("Tiro")]
    public float fuerzaMaxima = 12f;

    [Header("Reposo")]
    public float velocidadReposo = 0.08f;
    public float giroReposo = 0.6f;

    [Header("Caída de la mesa")]
    public float margenCaida = 0.3f;

    public NetworkVariable<int> ColorIndex = new NetworkVariable<int>(0);
    public NetworkVariable<int> Score = new NetworkVariable<int>(0);

    Rigidbody rb;
    Renderer rend;
    NetworkTransform netTransform;
    Vector3 ultimaPosicionSegura;
    float alturaCaida;

    public string NombreJugador
    {
        get
        {
            int i = Mathf.Clamp(ColorIndex.Value, 0, NombresColor.Length - 1);
            return $"Jugador {i + 1} ({NombresColor[i]})";
        }
    }

    Vector3 VelocidadLineal
    {
        get
        {
#if UNITY_6000_0_OR_NEWER
            return rb.linearVelocity;
#else
            return rb.velocity;
#endif
        }
        set
        {
#if UNITY_6000_0_OR_NEWER
            rb.linearVelocity = value;
#else
            rb.velocity = value;
#endif
        }
    }

    public bool EstaQuieta =>
        VelocidadLineal.magnitude < velocidadReposo && rb.angularVelocity.magnitude < giroReposo;

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        rend = GetComponentInChildren<Renderer>();
        netTransform = GetComponent<NetworkTransform>();
    }

    public override void OnNetworkSpawn()
    {
        ColorIndex.OnValueChanged += AlCambiarColor;
        AplicarColor(ColorIndex.Value);

        if (IsServer)
        {
            ultimaPosicionSegura = transform.position;
            alturaCaida = transform.position.y - margenCaida;
            if (GameManager.Instance != null) GameManager.Instance.RegistrarBola(this);
        }
    }

    public override void OnNetworkDespawn()
    {
        ColorIndex.OnValueChanged -= AlCambiarColor;
        if (IsServer && GameManager.Instance != null) GameManager.Instance.QuitarBola(this);
    }

    void AlCambiarColor(int anterior, int nuevo) => AplicarColor(nuevo);

    void AplicarColor(int idx)
    {
        if (rend == null) return;
        idx = Mathf.Clamp(idx, 0, Paleta.Length - 1);
        rend.material.color = Paleta[idx];
    }

    void FixedUpdate()
    {
        if (!IsServer || !IsSpawned) return;

        if (transform.position.y < alturaCaida) Teletransportar(ultimaPosicionSegura);
        else if (EstaQuieta) ultimaPosicionSegura = transform.position;
    }

    public void Teletransportar(Vector3 pos)
    {
        VelocidadLineal = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        transform.position = pos;
        rb.position = pos;
        ultimaPosicionSegura = pos;
        alturaCaida = pos.y - margenCaida;
        if (netTransform != null && netTransform.IsSpawned)
            netTransform.Teleport(pos, transform.rotation, transform.localScale);
    }

    [ServerRpc]
    public void DispararServerRpc(Vector3 direccion, float potencia01)
    {
        var gm = GameManager.Instance;
        if (gm == null || !gm.PuedeTirar(OwnerClientId)) return;

        direccion.y = 0f;
        if (direccion.sqrMagnitude < 0.0001f) return;
        direccion.Normalize();

        potencia01 = Mathf.Clamp01(potencia01);
        if (potencia01 < 0.05f) return;

        rb.AddForce(direccion * (potencia01 * fuerzaMaxima), ForceMode.Impulse);
        gm.NotificarTiro();
    }
}