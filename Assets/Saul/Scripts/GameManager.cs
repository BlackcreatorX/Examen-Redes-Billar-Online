using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

public enum EstadoPartida : byte { Lobby, EsperandoTiro, BolasEnMovimiento, FinPartida }

public class GameManager : NetworkBehaviour
{
    public static GameManager Instance { get; private set; }

    [Header("Reglas")]
    public int minJugadores = 2;
    public int maxJugadores = 8;
    public int puntosParaGanar = 20;
    public int rondasMaximas = 5;

    [Header("Fin de turno")]
    public float tiempoMinimoDeTurno = 0.7f;
    public float tiempoQuietoParaTerminar = 0.5f;

    [Header("Mesa")]
    public Transform[] puntosSpawn;

    public NetworkVariable<EstadoPartida> estado = new NetworkVariable<EstadoPartida>(EstadoPartida.Lobby);
    public NetworkVariable<ulong> turnoClientId = new NetworkVariable<ulong>(ulong.MaxValue);
    public NetworkVariable<ulong> ganadorClientId = new NetworkVariable<ulong>(ulong.MaxValue);
    public NetworkVariable<int> ronda = new NetworkVariable<int>(0);
    public NetworkVariable<FixedString128Bytes> mensaje =
        new NetworkVariable<FixedString128Bytes>(new FixedString128Bytes("Esperando jugadores..."));

    readonly Dictionary<ulong, int> slotPorCliente = new Dictionary<ulong, int>();
    readonly Dictionary<ulong, BallController> bolas = new Dictionary<ulong, BallController>();
    readonly List<ulong> ordenTurnos = new List<ulong>();
    int indiceTurno;
    float tiempoEnTurno;
    float tiempoQuieto;
    string ultimaAnotacion = "";

    public int JugadoresConectados => bolas.Count;

    void Awake()
    {
        Instance = this;
    }

    public override void OnNetworkSpawn()
    {
        if (!IsServer) return;
        NetworkManager.OnClientDisconnectCallback += AlDesconectarCliente;
    }

    public override void OnNetworkDespawn()
    {
        if (!IsServer) return;
        if (NetworkManager != null) NetworkManager.OnClientDisconnectCallback -= AlDesconectarCliente;
        slotPorCliente.Clear();
        bolas.Clear();
        ordenTurnos.Clear();
    }

    public void AprobarConexion(NetworkManager.ConnectionApprovalRequest request,
                                NetworkManager.ConnectionApprovalResponse response)
    {
        ulong id = request.ClientNetworkId;
        int slot = SlotLibre();
        bool lobby = estado.Value == EstadoPartida.Lobby;
        bool ok = lobby && slot >= 0;

        response.Approved = ok;
        response.CreatePlayerObject = ok;
        response.Pending = false;

        if (ok)
        {
            slotPorCliente[id] = slot;
            response.Position = puntosSpawn[slot].position;
            response.Rotation = Quaternion.identity;
        }
        else
        {
            response.Reason = lobby ? "Partida llena (máx. 8)" : "La partida ya comenzó";
        }
    }

    int SlotLibre()
    {
        int max = Mathf.Min(maxJugadores, puntosSpawn.Length);
        for (int i = 0; i < max; i++)
            if (!slotPorCliente.ContainsValue(i)) return i;
        return -1;
    }

    void AlDesconectarCliente(ulong id)
    {
        slotPorCliente.Remove(id);
    }

    public void RegistrarBola(BallController b)
    {
        ulong id = b.OwnerClientId;

        if (!slotPorCliente.TryGetValue(id, out int slot))
        {
            slot = SlotLibre();
            if (slot < 0) { NetworkManager.DisconnectClient(id); return; }
            slotPorCliente[id] = slot;
            b.Teletransportar(puntosSpawn[slot].position);
        }

        b.ColorIndex.Value = slot;
        b.Score.Value = 0;
        bolas[id] = b;
        if (!ordenTurnos.Contains(id)) ordenTurnos.Add(id);
    }

    public void QuitarBola(BallController b)
    {
        if (!IsServer || !IsSpawned || NetworkManager.ShutdownInProgress) return;

        ulong id = b.OwnerClientId;
        bolas.Remove(id);
        slotPorCliente.Remove(id);

        int idx = ordenTurnos.IndexOf(id);
        if (idx < 0) return;
        ordenTurnos.RemoveAt(idx);

        var e = estado.Value;
        if (e == EstadoPartida.Lobby || e == EstadoPartida.FinPartida) return;

        if (ordenTurnos.Count < minJugadores)
        {
            if (ordenTurnos.Count == 1) TerminarPartida(ordenTurnos[0], "Los demás se desconectaron");
            else VolverALobby();
            return;
        }

        if (idx < indiceTurno)
        {
            indiceTurno--;
        }
        else if (idx == indiceTurno)
        {
            if (e == EstadoPartida.BolasEnMovimiento)
            {
                indiceTurno--;
            }
            else
            {
                if (indiceTurno >= ordenTurnos.Count)
                {
                    indiceTurno = 0;
                    if (ronda.Value >= rondasMaximas) { TerminarPorRondas(); return; }
                    ronda.Value++;
                }
                turnoClientId.Value = ordenTurnos[indiceTurno];
                mensaje.Value = $"Turno de {Nombre(turnoClientId.Value)}";
            }
        }
    }

    public void IniciarPartida()
    {
        if (!IsServer || estado.Value != EstadoPartida.Lobby || bolas.Count < minJugadores) return;

        ReiniciarBolas();
        ganadorClientId.Value = ulong.MaxValue;
        ronda.Value = 1;
        indiceTurno = 0;
        turnoClientId.Value = ordenTurnos[0];
        estado.Value = EstadoPartida.EsperandoTiro;
        mensaje.Value = $"Turno de {Nombre(turnoClientId.Value)}";
    }

    public void VolverALobby()
    {
        if (!IsServer) return;
        ReiniciarBolas();
        ronda.Value = 0;
        turnoClientId.Value = ulong.MaxValue;
        ganadorClientId.Value = ulong.MaxValue;
        estado.Value = EstadoPartida.Lobby;
        mensaje.Value = "Esperando jugadores...";
    }

    void ReiniciarBolas()
    {
        ScoreZone.LimpiarTodas();
        foreach (var kv in bolas)
        {
            kv.Value.Score.Value = 0;
            if (slotPorCliente.TryGetValue(kv.Key, out int slot))
                kv.Value.Teletransportar(puntosSpawn[slot].position);
        }
    }

    public bool PuedeTirar(ulong clientId)
    {
        return IsServer && estado.Value == EstadoPartida.EsperandoTiro && turnoClientId.Value == clientId;
    }

    public void NotificarTiro()
    {
        estado.Value = EstadoPartida.BolasEnMovimiento;
        tiempoEnTurno = 0f;
        tiempoQuieto = 0f;
        ultimaAnotacion = "";
        mensaje.Value = $"{Nombre(turnoClientId.Value)} tiró...";
    }

    public void SumarPuntos(BallController bola, int puntos, string zona)
    {
        if (!IsServer || estado.Value != EstadoPartida.BolasEnMovimiento) return;

        bola.Score.Value += puntos;
        ultimaAnotacion = $"{bola.NombreJugador}: +{puntos} (zona {zona})";
    }

    void Update()
    {
        if (!IsServer || !IsSpawned || estado.Value != EstadoPartida.BolasEnMovimiento) return;

        tiempoEnTurno += Time.deltaTime;
        if (tiempoEnTurno < tiempoMinimoDeTurno) return;

        bool todasQuietas = true;
        foreach (var kv in bolas)
            if (!kv.Value.EstaQuieta) { todasQuietas = false; break; }

        tiempoQuieto = todasQuietas ? tiempoQuieto + Time.deltaTime : 0f;
        if (tiempoQuieto >= tiempoQuietoParaTerminar) TerminarTurno();
    }

    void TerminarTurno()
    {
        foreach (var zona in ScoreZone.Todas) zona.EvaluarReposo();

        if (RevisarVictoria()) return;

        if (ordenTurnos.Count == 0) { VolverALobby(); return; }

        indiceTurno++;
        if (indiceTurno >= ordenTurnos.Count)
        {
            indiceTurno = 0;
            if (ronda.Value >= rondasMaximas) { TerminarPorRondas(); return; }
            ronda.Value++;
        }

        turnoClientId.Value = ordenTurnos[indiceTurno];
        estado.Value = EstadoPartida.EsperandoTiro;

        string prefijo = string.IsNullOrEmpty(ultimaAnotacion) ? "Nadie anotó" : ultimaAnotacion;
        mensaje.Value = $"{prefijo} | Turno: {Nombre(turnoClientId.Value)}";
    }

    bool RevisarVictoria()
    {
        ulong ganador = ulong.MaxValue;
        int mejor = -1;

        foreach (var kv in bolas)
        {
            int s = kv.Value.Score.Value;
            if (s >= puntosParaGanar && s > mejor) { mejor = s; ganador = kv.Key; }
        }

        if (ganador == ulong.MaxValue) return false;

        TerminarPartida(ganador, $"Llegó a {mejor} puntos");
        return true;
    }

    void TerminarPorRondas()
    {
        int mejor = -1;
        ulong ganador = ulong.MaxValue;
        bool empate = false;

        foreach (var kv in bolas)
        {
            int s = kv.Value.Score.Value;
            if (s > mejor) { mejor = s; ganador = kv.Key; empate = false; }
            else if (s == mejor) empate = true;
        }

        if (empate)
        {
            ganadorClientId.Value = ulong.MaxValue;
            estado.Value = EstadoPartida.FinPartida;
            mensaje.Value = $"Empate a {mejor} puntos tras {rondasMaximas} rondas";
        }
        else
        {
            TerminarPartida(ganador, $"Más puntos tras {rondasMaximas} rondas");
        }
    }

    void TerminarPartida(ulong ganador, string motivo)
    {
        ganadorClientId.Value = ganador;
        estado.Value = EstadoPartida.FinPartida;
        mensaje.Value = $"¡Gana {Nombre(ganador)}! {motivo}";
    }

    string Nombre(ulong id)
    {
        return bolas.TryGetValue(id, out var b) ? b.NombreJugador : "Jugador";
    }
}