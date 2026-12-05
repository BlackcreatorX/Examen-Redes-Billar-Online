using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

public enum FaseBillarCarlos
{
    EsperandoJugadores,
    Apuntando,
    BolasEnMovimiento,
    Sabotaje
}

public class ControladorDeTaco : NetworkBehaviour
{
    public Rigidbody bolaBlanca;
    public float velocidadDeGiro = 50f;
    public float velocidadDeAjusteDeDistancia = 3f;
    [Min(1)] public int cantidadDeJugadores = 2;
    public float fuerzaMaximaDelTiro = 100f;
    public float velocidadDeCarga = 50f;
    public float distanciaMinimaDelTaco = 1.1f;
    public float distanciaMaximaDelTaco = 8f;
    public float retrocesoMaximoDelTaco = 1.5f;
    public float velocidadMinimaDeLasBolas = 0.08f;
    public float tiempoDeQuietudDeLasBolas = 0.5f;
    [Min(1)] public int turnosDeDuracionDelObstaculo = 3;
    public float duracionDeLaFaseDeSabotaje = 60f;

    private readonly NetworkVariable<FaseBillarCarlos> fase = new(
        FaseBillarCarlos.EsperandoJugadores);
    private readonly NetworkVariable<ulong> jugadorActual = new(0);
    private readonly NetworkVariable<float> tiempoSabotaje = new(0f);
    private NetworkList<int> puntuaciones;

    private Vector3 direccionDelTiro;
    private float distanciaDelTaco;
    private float alturaDelTaco;
    private float fuerzaDelTiro;
    private float retrocesoActualDelTaco;
    private float tiempoEnReposo;
    private Bounds limitesDeLaMesa;
    private bool hayLimitesDeLaMesa;
    private GameObject vistaPreviaDelObstaculo;
    private Renderer[] renderizadoresDelTaco;
    private string direccionServidor = "127.0.0.1";
    private UnityTransport transporte;
    private readonly Dictionary<int, GameObject> obstaculosLocales = new();
    private readonly List<int> idsObstaculosActivos = new();
    private readonly List<int> turnosRestantesDeObstaculos = new();
    private int siguienteIdDeObstaculo = 1;

    private void Awake()
    {
        puntuaciones = new NetworkList<int>();
        if (bolaBlanca == null)
        {
            GameObject blanca = GameObject.Find("Bola blanca");
            if (blanca != null) bolaBlanca = blanca.GetComponent<Rigidbody>();
        }

        renderizadoresDelTaco = GetComponentsInChildren<Renderer>();
        CalcularLimitesDeLaMesa();
        PrepararObjetosDeRed();

        if (bolaBlanca != null)
        {
            Vector3 relativa = transform.position - bolaBlanca.position;
            alturaDelTaco = relativa.y;
            relativa.y = 0f;
            if (relativa.sqrMagnitude < 0.001f) relativa = Vector3.back;
            distanciaDelTaco = Mathf.Clamp(relativa.magnitude, distanciaMinimaDelTaco, distanciaMaximaDelTaco);
            direccionDelTiro = -relativa.normalized;
            RecolocarElTaco();
        }
    }

    private void Start()
    {
        EnsureNetworkManager();
        foreach (string argumento in System.Environment.GetCommandLineArgs())
        {
            if (argumento == "-billar-server")
            {
                IniciarServidorDedicado();
                break;
            }
        }
    }

    public override void OnNetworkSpawn()
    {
        BolaDeBillar.BolaObjetivoEmbocada += SumarPuntoAlJugadorActual;
        if (IsServer)
        {
            int jugadores = Mathf.Max(1, cantidadDeJugadores);
            for (int i = 0; i < jugadores; i++) puntuaciones.Add(0);
            NetworkManager.OnClientConnectedCallback += ClienteConectado;
            NetworkManager.OnClientDisconnectCallback += ClienteDesconectado;
            ActualizarJugadorSiNoExiste();
        }
    }

    public override void OnNetworkDespawn()
    {
        BolaDeBillar.BolaObjetivoEmbocada -= SumarPuntoAlJugadorActual;
        if (IsServer && NetworkManager != null)
        {
            NetworkManager.OnClientConnectedCallback -= ClienteConectado;
            NetworkManager.OnClientDisconnectCallback -= ClienteDesconectado;
        }
    }

    private void Update()
    {
        if (IsServer && fase.Value == FaseBillarCarlos.BolasEnMovimiento)
        {
            if (TodasLasBolasEstanQuietas()) tiempoEnReposo += Time.deltaTime;
            else tiempoEnReposo = 0f;

            if (tiempoEnReposo >= tiempoDeQuietudDeLasBolas)
            {
                tiempoEnReposo = 0f;
                ReducirDuracionDeLosObstaculos();
                AvanzarJugador();
                tiempoSabotaje.Value = Mathf.Max(0f, duracionDeLaFaseDeSabotaje);
                fase.Value = FaseBillarCarlos.Sabotaje;
            }
        }

        if (IsServer && fase.Value == FaseBillarCarlos.Sabotaje)
        {
            tiempoSabotaje.Value -= Time.deltaTime;
            if (tiempoSabotaje.Value <= 0f) TerminarSabotaje();
        }

        if (fase.Value != FaseBillarCarlos.Sabotaje && vistaPreviaDelObstaculo != null)
        {
            Destroy(vistaPreviaDelObstaculo);
            vistaPreviaDelObstaculo = null;
        }

        if (IsSpawned && IsClient && NetworkManager.LocalClientId == jugadorActual.Value)
            LeerControlesDelJugadorActual();

        if (IsServer && fase.Value == FaseBillarCarlos.BolasEnMovimiento)
        {
            MostrarElTaco(false);
        }
    }

    private void FixedUpdate()
    {
        // La autoridad física está en el servidor; los tiros se aplican
        // directamente desde el RPC validado.
    }

    private void LeerControlesDelJugadorActual()
    {
        if (fase.Value == FaseBillarCarlos.Apuntando)
        {
            MostrarElTaco(true);
            float giro = Input.GetAxis("Horizontal");
            if (Mathf.Abs(giro) > 0.001f)
                direccionDelTiro = Quaternion.AngleAxis(giro * velocidadDeGiro * Time.deltaTime,
                    Vector3.up) * direccionDelTiro;

            float ajuste = Input.GetAxis("Vertical");
            distanciaDelTaco = Mathf.Clamp(distanciaDelTaco - ajuste * velocidadDeAjusteDeDistancia * Time.deltaTime,
                distanciaMinimaDelTaco, distanciaMaximaDelTaco);

            if (Input.GetKey(KeyCode.Space))
            {
                fuerzaDelTiro = Mathf.Min(fuerzaDelTiro + velocidadDeCarga * Time.deltaTime, fuerzaMaximaDelTiro);
                retrocesoActualDelTaco = fuerzaMaximaDelTiro > 0f
                    ? retrocesoMaximoDelTaco * fuerzaDelTiro / fuerzaMaximaDelTiro : 0f;
            }
            RecolocarElTaco();
            if (Input.GetKeyUp(KeyCode.Space) && fuerzaDelTiro > 0f)
            {
                SolicitarTiroServerRpc(direccionDelTiro.normalized, fuerzaDelTiro);
                fuerzaDelTiro = 0f;
                retrocesoActualDelTaco = 0f;
            }
        }
        else if (fase.Value == FaseBillarCarlos.Sabotaje)
        {
            ActualizarColocacionLocal();
        }
        else
        {
            MostrarElTaco(false);
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SolicitarTiroServerRpc(Vector3 direccion, float fuerza, RpcParams parametros = default)
    {
        if (fase.Value != FaseBillarCarlos.Apuntando || parametros.Receive.SenderClientId != jugadorActual.Value
            || bolaBlanca == null || direccion.sqrMagnitude < 0.001f) return;

        direccionDelTiro = direccion.normalized;
        fuerzaDelTiro = Mathf.Clamp(fuerza, 0f, fuerzaMaximaDelTiro);
        bolaBlanca.AddForce(direccionDelTiro * fuerzaDelTiro, ForceMode.Impulse);
        bolaBlanca.WakeUp();
        fuerzaDelTiro = 0f;
        retrocesoActualDelTaco = 0f;
        tiempoEnReposo = 0f;
        fase.Value = FaseBillarCarlos.BolasEnMovimiento;
        MostrarElTaco(false);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SolicitarObstaculoServerRpc(Vector3 posicion, RpcParams parametros = default)
    {
        if (fase.Value != FaseBillarCarlos.Sabotaje || parametros.Receive.SenderClientId != jugadorActual.Value
            || !hayLimitesDeLaMesa) return;

        posicion.x = Mathf.Clamp(posicion.x, limitesDeLaMesa.min.x + 0.4f, limitesDeLaMesa.max.x - 0.4f);
        posicion.z = Mathf.Clamp(posicion.z, limitesDeLaMesa.min.z + 0.4f, limitesDeLaMesa.max.z - 0.4f);
        posicion.y = bolaBlanca.position.y;
        int idObstaculo = siguienteIdDeObstaculo++;
        CrearObstaculoClientRpc(idObstaculo, posicion);
        idsObstaculosActivos.Add(idObstaculo);
        turnosRestantesDeObstaculos.Add(Mathf.Max(1, turnosDeDuracionDelObstaculo));
        TerminarSabotaje();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void PasarSabotajeServerRpc(RpcParams parametros = default)
    {
        if (fase.Value == FaseBillarCarlos.Sabotaje && parametros.Receive.SenderClientId == jugadorActual.Value)
            TerminarSabotaje();
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void CrearObstaculoClientRpc(int id, Vector3 posicion)
    {
        GameObject bloque = GameObject.CreatePrimitive(PrimitiveType.Cube);
        bloque.name = "Obstaculo sabotaje " + id;
        bloque.transform.position = posicion;
        bloque.transform.localScale = new Vector3(0.8f, 0.7f, 0.8f);
        obstaculosLocales[id] = bloque;
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void EliminarObstaculoClientRpc(int id)
    {
        if (!obstaculosLocales.TryGetValue(id, out GameObject obstaculo)) return;
        if (obstaculo != null) Destroy(obstaculo);
        obstaculosLocales.Remove(id);
    }

    private void ActualizarColocacionLocal()
    {
        Camera camara = Camera.main;
        if (camara == null || !hayLimitesDeLaMesa || bolaBlanca == null) return;
        Ray rayo = camara.ScreenPointToRay(Input.mousePosition);
        Plane superficie = new(Vector3.up, bolaBlanca.position.y - 0.35f);
        if (!superficie.Raycast(rayo, out float distancia)) return;

        Vector3 posicion = rayo.GetPoint(distancia);
        posicion.x = Mathf.Clamp(posicion.x, limitesDeLaMesa.min.x + 0.4f, limitesDeLaMesa.max.x - 0.4f);
        posicion.z = Mathf.Clamp(posicion.z, limitesDeLaMesa.min.z + 0.4f, limitesDeLaMesa.max.z - 0.4f);
        posicion.y = bolaBlanca.position.y;
        if (vistaPreviaDelObstaculo == null)
        {
            vistaPreviaDelObstaculo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            vistaPreviaDelObstaculo.name = "Vista previa de obstaculo";
            vistaPreviaDelObstaculo.transform.localScale = new Vector3(0.8f, 0.7f, 0.8f);
            Destroy(vistaPreviaDelObstaculo.GetComponent<Collider>());
            vistaPreviaDelObstaculo.GetComponent<Renderer>().material.color = new Color(1f, 0.45f, 0.1f, 0.55f);
        }
        vistaPreviaDelObstaculo.transform.position = posicion;
        if (Input.GetMouseButtonDown(0)) SolicitarObstaculoServerRpc(posicion);
        if (Input.GetKeyDown(KeyCode.Return)) PasarSabotajeServerRpc();
    }

    private void TerminarSabotaje()
    {
        fase.Value = FaseBillarCarlos.Apuntando;
        tiempoSabotaje.Value = 0f;
        if (vistaPreviaDelObstaculo != null) Destroy(vistaPreviaDelObstaculo);
        RecolocarElTaco();
    }

    private void ReducirDuracionDeLosObstaculos()
    {
        for (int i = turnosRestantesDeObstaculos.Count - 1; i >= 0; i--)
        {
            turnosRestantesDeObstaculos[i]--;
            if (turnosRestantesDeObstaculos[i] <= 0)
            {
                EliminarObstaculoClientRpc(idsObstaculosActivos[i]);
                idsObstaculosActivos.RemoveAt(i);
                turnosRestantesDeObstaculos.RemoveAt(i);
            }
        }
    }

    private bool TodasLasBolasEstanQuietas()
    {
        Rigidbody[] cuerpos = FindObjectsByType<Rigidbody>(FindObjectsSortMode.None);
        float umbral = velocidadMinimaDeLasBolas * velocidadMinimaDeLasBolas;
        foreach (Rigidbody cuerpo in cuerpos)
        {
            if (cuerpo == null || cuerpo.isKinematic || !cuerpo.gameObject.activeInHierarchy
                || cuerpo.GetComponent<BolaDeBillar>() == null) continue;
            if (cuerpo.linearVelocity.sqrMagnitude <= umbral && cuerpo.angularVelocity.sqrMagnitude <= 0.01f)
            {
                cuerpo.linearVelocity = Vector3.zero;
                cuerpo.angularVelocity = Vector3.zero;
                cuerpo.Sleep();
                continue;
            }
            return false;
        }
        return true;
    }

    private void SumarPuntoAlJugadorActual()
    {
        if (!IsServer || fase.Value == FaseBillarCarlos.EsperandoJugadores) return;
        int indice = ObtenerIndiceJugador(jugadorActual.Value);
        if (indice >= 0 && indice < puntuaciones.Count) puntuaciones[indice]++;
    }

    private void ClienteConectado(ulong id)
    {
        if (!IsServer) return;
        ActualizarJugadorSiNoExiste();
        while (puntuaciones.Count < NetworkManager.ConnectedClientsIds.Count)
            puntuaciones.Add(0);
        if (fase.Value == FaseBillarCarlos.EsperandoJugadores
            && NetworkManager.ConnectedClientsIds.Count >= Mathf.Max(1, cantidadDeJugadores))
            fase.Value = FaseBillarCarlos.Apuntando;
    }

    private void ClienteDesconectado(ulong id)
    {
        if (!IsServer) return;
        if (NetworkManager.ConnectedClientsIds.Count == 0)
        {
            fase.Value = FaseBillarCarlos.EsperandoJugadores;
            return;
        }
        if (jugadorActual.Value == id) AvanzarJugador();
    }

    private void ActualizarJugadorSiNoExiste()
    {
        if (!IsServer || NetworkManager.ConnectedClientsIds.Count == 0) return;
        if (ObtenerIndiceJugador(jugadorActual.Value) < 0)
            jugadorActual.Value = NetworkManager.ConnectedClientsIds[0];
        if (fase.Value == FaseBillarCarlos.EsperandoJugadores
            && NetworkManager.ConnectedClientsIds.Count >= Mathf.Max(1, cantidadDeJugadores))
            fase.Value = FaseBillarCarlos.Apuntando;
    }

    private int ObtenerIndiceJugador(ulong clientId)
    {
        IReadOnlyList<ulong> ids = NetworkManager.ConnectedClientsIds;
        for (int i = 0; i < ids.Count; i++) if (ids[i] == clientId) return i;
        return -1;
    }

    private void AvanzarJugador()
    {
        IReadOnlyList<ulong> ids = NetworkManager.ConnectedClientsIds;
        if (ids.Count == 0) return;
        int indice = ObtenerIndiceJugador(jugadorActual.Value);
        jugadorActual.Value = ids[(indice + 1 + ids.Count) % ids.Count];
    }

    private void CalcularLimitesDeLaMesa()
    {
        GameObject mesa = GameObject.Find("Mesa");
        if (mesa == null) return;
        foreach (Collider col in mesa.GetComponentsInChildren<Collider>())
        {
            if (!hayLimitesDeLaMesa) { limitesDeLaMesa = col.bounds; hayLimitesDeLaMesa = true; }
            else limitesDeLaMesa.Encapsulate(col.bounds);
        }
    }

    private void PrepararObjetosDeRed()
    {
        foreach (Rigidbody cuerpo in FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
        {
            if (cuerpo.GetComponent<BolaDeBillar>() == null) continue;
            if (cuerpo.GetComponent<NetworkObject>() == null) cuerpo.gameObject.AddComponent<NetworkObject>();
            if (cuerpo.GetComponent<NetworkTransform>() == null) cuerpo.gameObject.AddComponent<NetworkTransform>();
            if (cuerpo.GetComponent<NetworkRigidbody>() == null) cuerpo.gameObject.AddComponent<NetworkRigidbody>();
        }
    }

    private void RecolocarElTaco()
    {
        if (bolaBlanca == null) return;
        Vector3 horizontal = direccionDelTiro;
        horizontal.y = 0f;
        horizontal.Normalize();
        transform.position = bolaBlanca.position - horizontal * (distanciaDelTaco + retrocesoActualDelTaco)
                             + Vector3.up * alturaDelTaco;
        transform.rotation = Quaternion.LookRotation(horizontal, Vector3.up) * Quaternion.Euler(90f, 0f, 0f);
    }

    private void MostrarElTaco(bool visible)
    {
        foreach (Renderer r in renderizadoresDelTaco) if (r != null) r.enabled = visible;
    }

    private void EnsureNetworkManager()
    {
        if (NetworkManager.Singleton != null) return;
        GameObject go = new("NetworkManager Billar Carlos");
        transporte = go.AddComponent<UnityTransport>();
        NetworkManager manager = go.AddComponent<NetworkManager>();
        manager.NetworkConfig = new NetworkConfig
        {
            NetworkTransport = transporte,
            EnableSceneManagement = true,
            ConnectionApproval = true
        };
        manager.ConnectionApprovalCallback = AprobarConexion;
        manager.RunInBackground = true;
    }

    private void AprobarConexion(NetworkManager.ConnectionApprovalRequest request,
        NetworkManager.ConnectionApprovalResponse response)
    {
        bool hayLugar = fase.Value == FaseBillarCarlos.EsperandoJugadores
            && NetworkManager.Singleton.ConnectedClientsIds.Count < Mathf.Max(1, cantidadDeJugadores);
        response.Approved = hayLugar;
        response.CreatePlayerObject = false;
        response.Pending = false;
    }

    private void OnGUI()
    {
        NetworkManager manager = NetworkManager.Singleton;
        if (manager == null || !manager.IsListening)
        {
            EnsureNetworkManager();
            manager = NetworkManager.Singleton;
            GUI.Box(new Rect(12, 12, 330, 158), "Billar en red");
            GUI.Label(new Rect(24, 38, 70, 24), "IP host:");
            direccionServidor = GUI.TextField(new Rect(90, 38, 155, 24), direccionServidor);
            if (GUI.Button(new Rect(24, 72, 130, 30), "Crear servidor"))
            {
                PrepararObjetosDeRed();
                transporte = manager.GetComponent<UnityTransport>();
                transporte.SetConnectionData("0.0.0.0", 7777, "0.0.0.0");
                manager.StartHost();
            }
            if (GUI.Button(new Rect(165, 72, 130, 30), "Unirse"))
            {
                PrepararObjetosDeRed();
                transporte = manager.GetComponent<UnityTransport>();
                transporte.SetConnectionData(direccionServidor, 7777);
                manager.StartClient();
            }
            if (GUI.Button(new Rect(24, 110, 271, 30), "Iniciar servidor dedicado"))
                IniciarServidorDedicado();
            return;
        }

        if (!IsSpawned) { GUI.Box(new Rect(12, 12, 360, 52), "Conectado. Sincronizando la mesa..."); return; }
        if (!IsClient)
        {
            GUI.Box(new Rect(12, 12, 360, 52), "Servidor dedicado activo; esperando jugadores.");
            return;
        }
        string turno = manager.LocalClientId == jugadorActual.Value ? "Tu turno" : "Turno del jugador " + (ObtenerIndiceJugador(jugadorActual.Value) + 1);
        string estado = fase.Value switch
        {
            FaseBillarCarlos.EsperandoJugadores => "Esperando jugadores",
            FaseBillarCarlos.Apuntando => "Flechas: apuntar | W/S: distancia | ESPACIO: cargar y soltar para tirar",
            FaseBillarCarlos.BolasEnMovimiento => "Esperando a que se detengan las bolas...",
            FaseBillarCarlos.Sabotaje => "Fase de sabotaje: clic para colocar | ENTER para pasar (" + Mathf.CeilToInt(tiempoSabotaje.Value) + " s)",
            _ => ""
        };
        string marcador = "";
        for (int i = 0; i < puntuaciones.Count; i++) marcador += "Jugador " + (i + 1) + ": " + puntuaciones[i] + "   ";
        GUI.Box(new Rect(12, 12, 570, 96), turno + "\n" + estado + "\n" + marcador);
    }

    private void IniciarServidorDedicado()
    {
        EnsureNetworkManager();
        PrepararObjetosDeRed();
        transporte = NetworkManager.Singleton.GetComponent<UnityTransport>();
        transporte.SetConnectionData("0.0.0.0", 7777, "0.0.0.0");
        NetworkManager.Singleton.StartServer();
    }
}
