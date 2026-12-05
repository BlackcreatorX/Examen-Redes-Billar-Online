using UnityEngine;
using Unity.Netcode;

// Controla el tiro de la bola blanca (estilo tirachinas).
// El jugador en turno mantiene clic sobre la blanca, arrastra hacia atrás y suelta.
// El tiro lo ejecuta el servidor, que también detecta cuándo se detienen las bolas.
public class TiroController_R : NetworkBehaviour
{
    [Header("Referencias")]
    [SerializeField] private GameManager_R gameManager;
    [SerializeField] private Camera camara;
    [SerializeField] private LineRenderer lineaApuntado;

    [Header("Tiro")]
    [Tooltip("Velocidad que recibe la blanca con la potencia al máximo.")]
    [SerializeField] private float potenciaMaxima = 15f;

    [Tooltip("Distancia de arrastre (en unidades del mundo) que equivale a la potencia máxima.")]
    [SerializeField] private float distanciaArrastreMaxima = 2f;

    [Tooltip("Arrastres más cortos que esto se consideran un clic accidental.")]
    [SerializeField] private float distanciaArrastreMinima = 0.15f;

    [Tooltip("Qué tan cerca de la blanca hay que hacer clic para empezar a apuntar.")]
    [SerializeField] private float radioSeleccion = 0.6f;

    [Header("Línea de apuntado")]
    [Tooltip("Longitud máxima de la línea si no choca con nada.")]
    [SerializeField] private float longitudMaximaLinea = 8f;

    [Header("Fin de turno (servidor)")]
    [Tooltip("Velocidad lineal por debajo de la cual una bola se considera quieta.")]
    [SerializeField] private float umbralVelocidad = 0.05f;

    [Tooltip("Velocidad angular por debajo de la cual una bola se considera quieta.")]
    [SerializeField] private float umbralVelocidadAngular = 0.5f;

    [Tooltip("Segundos mínimos antes de empezar a comprobar si todo está quieto.")]
    [SerializeField] private float esperaMinima = 0.5f;

    [Tooltip("Segundos máximos de espera; después el turno acaba aunque algo siga moviéndose.")]
    [SerializeField] private float tiempoMaximoEspera = 20f;

    // --- Estado local (cada jugador) ---
    private bool apuntando = false;
    private float enviadoHasta = 0f;
    private Transform bolaBlanca;
    private float radioBola = 0.2376f;

    // --- Estado del servidor ---
    private bool esperandoBolas = false;
    private float horaTiro = 0f;
    private float proximaRevision = 0f;

    private void Start()
    {
        if (gameManager == null)
        {
            gameManager = GetComponent<GameManager_R>();
        }

        if (camara == null)
        {
            camara = Camera.main;
        }

        if (lineaApuntado != null)
        {
            // Siempre se usa un material que respete el color de la línea.
            // Los materiales Lit (como el de las bolas) lo ignoran.
            Shader shader = Shader.Find("Sprites/Default");

            if (shader != null)
            {
                lineaApuntado.material = new Material(shader);
            }

            lineaApuntado.positionCount = 2;
            lineaApuntado.useWorldSpace = true;
            lineaApuntado.enabled = false;
        }
    }

    private void Update()
    {
        if (gameManager == null)
        {
            return;
        }

        if (IsServer)
        {
            ComprobarFinDeMovimiento();
        }

        ActualizarApuntado();
    }

    // ---------------------------------------------------------------
    // APUNTADO (cada jugador, solo con su propio input)
    // ---------------------------------------------------------------

    private bool PuedoTirar()
    {
        return gameManager.PartidaActiva &&
               gameManager.EsMiTurno &&
               !gameManager.TiroRealizado &&
               Time.time >= enviadoHasta;
    }

    private void ActualizarApuntado()
    {
        if (!PuedoTirar() || camara == null)
        {
            CancelarApuntado();
            return;
        }

        Transform bola = ObtenerBolaBlanca();

        if (bola == null)
        {
            CancelarApuntado();
            return;
        }

        if (!apuntando)
        {
            if (Input.GetMouseButtonDown(0))
            {
                Vector3 puntoClic;

                if (ObtenerPuntoEnMesa(bola.position.y, out puntoClic) &&
                    DistanciaPlana(puntoClic, bola.position) <= radioSeleccion)
                {
                    apuntando = true;
                }
            }

            return;
        }

        // Clic derecho: cancelar el tiro.
        if (Input.GetMouseButtonDown(1))
        {
            CancelarApuntado();
            return;
        }

        Vector3 puntoMouse;

        if (!ObtenerPuntoEnMesa(bola.position.y, out puntoMouse))
        {
            return;
        }

        Vector3 direccion;
        float fuerza01;
        CalcularTiro(bola.position, puntoMouse, out direccion, out fuerza01);

        if (Input.GetMouseButtonUp(0))
        {
            if (fuerza01 > 0f)
            {
                DispararServerRpc(direccion, fuerza01);
                enviadoHasta = Time.time + 1f;
            }

            CancelarApuntado();
            return;
        }

        DibujarLinea(bola, direccion, fuerza01);
    }

    // Convierte la posición del mouse en un punto de un plano horizontal
    // a la altura de la bola. Funciona con cámara ortográfica o en perspectiva.
    private bool ObtenerPuntoEnMesa(float altura, out Vector3 punto)
    {
        Plane plano = new Plane(Vector3.up, new Vector3(0f, altura, 0f));
        Ray rayo = camara.ScreenPointToRay(Input.mousePosition);

        float distancia;

        if (plano.Raycast(rayo, out distancia))
        {
            punto = rayo.GetPoint(distancia);
            return true;
        }

        punto = Vector3.zero;
        return false;
    }

    private float DistanciaPlana(Vector3 a, Vector3 b)
    {
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }

    // Tirachinas: la dirección es contraria al arrastre y la potencia, su longitud.
    private void CalcularTiro(Vector3 posicionBola, Vector3 puntoMouse,
                              out Vector3 direccion, out float fuerza01)
    {
        Vector3 arrastre = puntoMouse - posicionBola;
        arrastre.y = 0f;

        float longitud = arrastre.magnitude;

        if (longitud < distanciaArrastreMinima)
        {
            direccion = Vector3.zero;
            fuerza01 = 0f;
            return;
        }

        direccion = -arrastre.normalized;
        fuerza01 = Mathf.Clamp01(longitud / distanciaArrastreMaxima);
    }

    private void DibujarLinea(Transform bola, Vector3 direccion, float fuerza01)
    {
        if (lineaApuntado == null)
        {
            return;
        }

        if (fuerza01 <= 0f)
        {
            lineaApuntado.enabled = false;
            return;
        }

        Vector3 origen = bola.position;
        Vector3 final = origen + direccion * longitudMaximaLinea;

        // Se lanza una esfera del tamaño de la bola para ver dónde chocaría.
        // Los triggers (los detectores de troneras) se ignoran.
        RaycastHit impacto;

        if (Physics.SphereCast(
                origen,
                radioBola * 0.95f,
                direccion,
                out impacto,
                longitudMaximaLinea,
                ~0,
                QueryTriggerInteraction.Ignore))
        {
            final = origen + direccion * impacto.distance;
        }

        lineaApuntado.enabled = true;
        lineaApuntado.SetPosition(0, origen);
        lineaApuntado.SetPosition(1, final);

        // Verde con poca potencia, rojo con mucha.
        Color color = Color.Lerp(Color.green, Color.red, fuerza01);
        lineaApuntado.startColor = color;
        lineaApuntado.endColor = color;
    }

    private void CancelarApuntado()
    {
        apuntando = false;

        if (lineaApuntado != null && lineaApuntado.enabled)
        {
            lineaApuntado.enabled = false;
        }
    }

    // Busca la bola blanca (la guarda para no buscarla cada frame).
    private Transform ObtenerBolaBlanca()
    {
        if (bolaBlanca != null)
        {
            return bolaBlanca;
        }

        BallController_R[] bolas =
            FindObjectsByType<BallController_R>(FindObjectsSortMode.None);

        for (int i = 0; i < bolas.Length; i++)
        {
            if (bolas[i].EsBlanca)
            {
                bolaBlanca = bolas[i].transform;

                SphereCollider esfera = bolaBlanca.GetComponent<SphereCollider>();

                if (esfera != null)
                {
                    float escala = Mathf.Max(
                        Mathf.Abs(bolaBlanca.lossyScale.x),
                        Mathf.Abs(bolaBlanca.lossyScale.y),
                        Mathf.Abs(bolaBlanca.lossyScale.z));

                    radioBola = esfera.radius * escala;
                }

                return bolaBlanca;
            }
        }

        return null;
    }

    // ---------------------------------------------------------------
    // TIRO (servidor)
    // ---------------------------------------------------------------

    [ServerRpc(RequireOwnership = false)]
    private void DispararServerRpc(Vector3 direccion, float fuerza01,
                                   ServerRpcParams rpcParams = default)
    {
        // Solo el jugador en turno puede tirar.
        if (rpcParams.Receive.SenderClientId != gameManager.ClienteEnTurno)
        {
            Debug.LogWarning("Un jugador intentó tirar fuera de su turno.");
            return;
        }

        if (!gameManager.PartidaActiva || gameManager.TiroRealizado)
        {
            return;
        }

        // Se descartan valores inválidos (incluidos NaN).
        if (!(direccion.sqrMagnitude > 0.01f) || !(fuerza01 > 0f))
        {
            return;
        }

        direccion.y = 0f;
        direccion.Normalize();
        fuerza01 = Mathf.Clamp01(fuerza01);

        Transform bola = ObtenerBolaBlanca();

        if (bola == null)
        {
            Debug.LogWarning("No se encontró la bola blanca.");
            return;
        }

        Rigidbody rb = bola.GetComponent<Rigidbody>();

        if (rb == null)
        {
            return;
        }

        // VelocityChange: la velocidad no depende de la masa de la bola.
        rb.AddForce(direccion * (fuerza01 * potenciaMaxima), ForceMode.VelocityChange);

        gameManager.RegistrarTiroServidor();

        esperandoBolas = true;
        horaTiro = Time.time;
        proximaRevision = Time.time + esperaMinima;

        Debug.Log("Tiro del cliente " + rpcParams.Receive.SenderClientId +
                  " con potencia " + fuerza01.ToString("0.00"));
    }

    // Espera a que todas las bolas se detengan y entonces termina el turno.
    private void ComprobarFinDeMovimiento()
    {
        if (!esperandoBolas)
        {
            return;
        }

        // Si el turno cambió por otra razón (por ejemplo, el jugador se desconectó),
        // se deja de esperar para no saltarse un turno.
        if (!gameManager.TiroRealizado)
        {
            esperandoBolas = false;
            return;
        }

        if (Time.time < proximaRevision)
        {
            return;
        }

        proximaRevision = Time.time + 0.2f;

        float transcurrido = Time.time - horaTiro;

        if (TodasLasBolasQuietas() || transcurrido >= tiempoMaximoEspera)
        {
            esperandoBolas = false;
            gameManager.TerminarTurnoPorTiro();
        }
    }

    private bool TodasLasBolasQuietas()
    {
        BallController_R[] bolas =
            FindObjectsByType<BallController_R>(FindObjectsSortMode.None);

        for (int i = 0; i < bolas.Length; i++)
        {
            Rigidbody rb = bolas[i].GetComponent<Rigidbody>();

            if (rb == null)
            {
                continue;
            }

            if (rb.linearVelocity.sqrMagnitude > umbralVelocidad * umbralVelocidad ||
                rb.angularVelocity.sqrMagnitude > umbralVelocidadAngular * umbralVelocidadAngular)
            {
                return false;
            }
        }

        return true;
    }
}