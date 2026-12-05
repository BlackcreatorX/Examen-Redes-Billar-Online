using UnityEngine;
using Unity.Netcode;
using TMPro;
using System;
using System.Collections.Generic;

// Puntos de un jugador. Se sincroniza mediante una NetworkList.
public struct PuntajeJugador_R : INetworkSerializable, IEquatable<PuntajeJugador_R>
{
    public ulong clientId;
    public int numero;
    public int puntos;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref clientId);
        serializer.SerializeValue(ref numero);
        serializer.SerializeValue(ref puntos);
    }

    public bool Equals(PuntajeJugador_R otro)
    {
        return clientId == otro.clientId &&
               numero == otro.numero &&
               puntos == otro.puntos;
    }
}

public class GameManager_R : NetworkBehaviour
{
    [Header("Referencias")]
    [SerializeField] private BallSpawner_R ballSpawner;

    [Tooltip("Se usa para devolver la blanca a SpawnBlanca. Si se deja vacío, se busca solo.")]
    [SerializeField] private ReaparicionBolas_R reaparicion;

    [Header("Interfaz")]
    [SerializeField] private TMP_Text textoJugadores;
    [SerializeField] private GameObject panelPartida;
    [SerializeField] private TMP_Text textoTurno;
    [SerializeField] private TMP_Text textoTiempo;
    [SerializeField] private TMP_Text textoMarcador;

    [Header("Resultados")]
    [Tooltip("Panel que se muestra al terminar la partida (debe empezar desactivado o se desactiva solo).")]
    [SerializeField] private GameObject panelResultados;
    [SerializeField] private TMP_Text textoResultados;

    [Header("Troneras")]
    [SerializeField] private int totalTroneras = 6;

    [Tooltip("Si está marcado, la primera tronera activa será siempre la indicada abajo (para pruebas).")]
    [SerializeField] private bool forzarTroneraFija = true;

    [Tooltip("Índice de la tronera fija (0 a 5). Solo se usa si 'Forzar Tronera Fija' está marcado.")]
    [SerializeField] private int indiceTroneraFija = 0;

    [Header("Turnos")]
    [Tooltip("Segundos que tiene cada jugador para hacer su tiro.")]
    [SerializeField] private float duracionTurno = 30f;

    [Tooltip("Cada cuántos turnos individuales cambia la tronera activa.")]
    [SerializeField] private int turnosPorTronera = 3;

    [Tooltip("Turnos que juega cada jugador. Al completarlos todos, termina la partida.")]
    [SerializeField] private int turnosPorJugador = 5;

    private const int MaximoJugadores = 8;
    private const int TotalBolasColor = 20;

    private bool partidaIniciada = false;

    private NetworkVariable<bool> partidaActiva =
        new NetworkVariable<bool>(false);

    // True cuando la partida ya terminó (todos lo ven).
    private NetworkVariable<bool> partidaTerminada =
        new NetworkVariable<bool>(false);

    // Cantidad de jugadores conectados.
    // Solo el servidor la modifica; todos pueden leerla.
    private NetworkVariable<int> jugadoresConectados =
        new NetworkVariable<int>(0);

    // Índice de la tronera activa (0 a 5). Vale -1 si aún no hay ninguna.
    // Solo el servidor la modifica; todos pueden leerla.
    private NetworkVariable<int> troneraActiva =
        new NetworkVariable<int>(-1);

    // ClientId del jugador al que le toca tirar.
    private NetworkVariable<ulong> clienteEnTurno =
        new NetworkVariable<ulong>(0);

    // Número visible del jugador en turno (Jugador 1, 2, 3...). 0 = nadie.
    private NetworkVariable<int> numeroJugadorEnTurno =
        new NetworkVariable<int>(0);

    // Hora del servidor (en segundos) a la que termina el turno actual.
    private NetworkVariable<double> tiempoFinTurno =
        new NetworkVariable<double>(0);

    // True desde que el jugador en turno dispara hasta que acaba su turno.
    // Mientras sea true, el temporizador no expira y no se puede volver a tirar.
    private NetworkVariable<bool> tiroRealizado =
        new NetworkVariable<bool>(false);

    // Marcador: un registro por jugador. Solo el servidor lo modifica.
    private NetworkList<PuntajeJugador_R> marcador =
        new NetworkList<PuntajeJugador_R>();

    // Bolas de color que quedan en la mesa.
    private NetworkVariable<int> bolasRestantes =
        new NetworkVariable<int>(TotalBolasColor);

    // Datos que solo necesita el servidor.
    private List<ulong> ordenTurnos = new List<ulong>();
    private Dictionary<ulong, int> numeroPorCliente = new Dictionary<ulong, int>();
    private Dictionary<ulong, int> turnosJugados = new Dictionary<ulong, int>();
    private int indiceTurno = 0;
    private int turnosEnTroneraActual = 0;

    // Resultado del tiro en curso (solo servidor).
    private int puntosTiroActual = 0;
    private bool blancaEmbocadaEnTiro = false;

    // Para no reescribir los textos si no han cambiado.
    // Empiezan en null para que la primera escritura siempre se aplique.
    private string ultimoTextoTurno = null;
    private string ultimoTextoTiempo = null;

    public int TroneraActiva
    {
        get { return troneraActiva.Value; }
    }

    // True mientras se puede jugar (partida iniciada y no terminada).
    public bool PartidaActiva
    {
        get { return IsSpawned && partidaActiva.Value && !partidaTerminada.Value; }
    }

    public bool PartidaTerminada
    {
        get { return IsSpawned && partidaTerminada.Value; }
    }

    // ClientId del jugador al que le toca tirar (o que está tirando).
    public ulong ClienteEnTurno
    {
        get { return clienteEnTurno.Value; }
    }

    public bool TiroRealizado
    {
        get { return tiroRealizado.Value; }
    }

    // True si el turno actual es de este jugador (local).
    public bool EsMiTurno
    {
        get
        {
            return IsSpawned &&
                   partidaActiva.Value &&
                   !partidaTerminada.Value &&
                   clienteEnTurno.Value == NetworkManager.LocalClientId;
        }
    }

    // Lo escuchan las troneras para actualizar su aspecto.
    public event Action<int> AlCambiarTroneraActiva;

    private void Start()
    {
        // Antes de conectarse, los textos de la partida no deben mostrar "New Text".
        if (textoTurno != null) textoTurno.text = "";
        if (textoTiempo != null) textoTiempo.text = "";
        if (textoMarcador != null) textoMarcador.text = "";

        if (panelResultados != null)
        {
            panelResultados.SetActive(false);
        }
    }

    public override void OnNetworkSpawn()
    {
        partidaActiva.OnValueChanged +=
            AlCambiarEstadoPartida;

        partidaTerminada.OnValueChanged +=
            AlCambiarPartidaTerminada;

        jugadoresConectados.OnValueChanged +=
            AlCambiarJugadoresConectados;

        troneraActiva.OnValueChanged +=
            AlCambiarValorTroneraActiva;

        bolasRestantes.OnValueChanged +=
            AlCambiarBolasRestantes;

        marcador.OnListChanged +=
            AlCambiarMarcador;

        if (IsServer)
        {
            NetworkManager.OnClientConnectedCallback +=
                AlConectarseCliente;

            NetworkManager.OnClientDisconnectCallback +=
                AlDesconectarseCliente;

            // Cuenta inicial (incluye al Host).
            jugadoresConectados.Value =
                NetworkManager.ConnectedClientsIds.Count;

            if (reaparicion == null)
            {
                reaparicion = FindFirstObjectByType<ReaparicionBolas_R>();
            }
        }

        // El valor inicial no dispara OnValueChanged,
        // así que se muestra manualmente.
        ActualizarTextoJugadores(jugadoresConectados.Value);

        // Igual para la tronera activa (por ejemplo, un cliente que entra tarde).
        AlCambiarTroneraActiva?.Invoke(troneraActiva.Value);

        // Los textos de turno empiezan vacíos hasta que arranque la partida.
        EscribirTextoTurno("");
        EscribirTextoTiempo("");

        ActualizarMarcador();

        if (partidaTerminada.Value)
        {
            MostrarResultados();
        }
    }

    public override void OnNetworkDespawn()
    {
        partidaActiva.OnValueChanged -=
            AlCambiarEstadoPartida;

        partidaTerminada.OnValueChanged -=
            AlCambiarPartidaTerminada;

        jugadoresConectados.OnValueChanged -=
            AlCambiarJugadoresConectados;

        troneraActiva.OnValueChanged -=
            AlCambiarValorTroneraActiva;

        bolasRestantes.OnValueChanged -=
            AlCambiarBolasRestantes;

        marcador.OnListChanged -=
            AlCambiarMarcador;

        if (IsServer && NetworkManager != null)
        {
            NetworkManager.OnClientConnectedCallback -=
                AlConectarseCliente;

            NetworkManager.OnClientDisconnectCallback -=
                AlDesconectarseCliente;
        }
    }

    private void Update()
    {
        if (!IsSpawned || !partidaActiva.Value)
        {
            return;
        }

        // Solo el servidor decide cuándo se acaba el turno.
        if (IsServer)
        {
            ComprobarTiempoAgotado();
        }

        // Todos actualizan su pantalla.
        ActualizarHUDTurno();
    }

    private void AlCambiarEstadoPartida(bool anterior, bool actual)
    {
        if (actual)
        {
            Debug.Log("La partida ha comenzado para todos los jugadores.");

            // Ya no hace falta el panel de espera.
            if (panelPartida != null)
            {
                panelPartida.SetActive(false);
            }

            ActualizarMarcador();
        }
    }

    private void AlCambiarPartidaTerminada(bool anterior, bool actual)
    {
        if (actual)
        {
            Debug.Log("La partida ha terminado.");
            MostrarResultados();
        }
    }

    private void AlCambiarValorTroneraActiva(int anterior, int actual)
    {
        AlCambiarTroneraActiva?.Invoke(actual);
    }

    private void AlCambiarBolasRestantes(int anterior, int actual)
    {
        ActualizarMarcador();
    }

    private void AlCambiarMarcador(NetworkListEvent<PuntajeJugador_R> cambio)
    {
        ActualizarMarcador();

        // Por si el marcador final llega después del aviso de fin de partida.
        if (partidaTerminada.Value)
        {
            MostrarResultados();
        }
    }

    // Solo se ejecuta en el servidor.
    private void AlConectarseCliente(ulong clientId)
    {
        jugadoresConectados.Value =
            NetworkManager.ConnectedClientsIds.Count;
    }

    // Solo se ejecuta en el servidor.
    private void AlDesconectarseCliente(ulong clientId)
    {
        jugadoresConectados.Value =
            NetworkManager.ConnectedClientsIds.Count;

        // Si la partida ya empezó, el jugador sale del orden de turnos.
        // Sus puntos se conservan en el marcador.
        if (partidaIniciada && !partidaTerminada.Value)
        {
            QuitarJugadorDeTurnos(clientId);
        }
    }

    private void AlCambiarJugadoresConectados(int anterior, int actual)
    {
        ActualizarTextoJugadores(actual);
    }

    private void ActualizarTextoJugadores(int cantidad)
    {
        if (textoJugadores == null)
        {
            return;
        }

        textoJugadores.text =
            "Jugadores conectados: " + cantidad + " / " + MaximoJugadores;
    }

    // ---------------------------------------------------------------
    // TRONERAS
    // ---------------------------------------------------------------

    // Elige la primera tronera activa. Solo el servidor.
    private void ElegirPrimeraTroneraActiva()
    {
        int indice;

        if (forzarTroneraFija)
        {
            indice = Mathf.Clamp(indiceTroneraFija, 0, totalTroneras - 1);
        }
        else
        {
            indice = UnityEngine.Random.Range(0, totalTroneras);
        }

        troneraActiva.Value = indice;

        Debug.Log("Tronera activa: " + indice +
                  (forzarTroneraFija ? " (fija)" : " (aleatoria)"));
    }

    // Cambia a una tronera distinta de la actual. Solo el servidor.
    private void CambiarTroneraActiva()
    {
        int actual = troneraActiva.Value;

        // Se elige entre las otras (totalTroneras - 1) para no repetir.
        int nueva = UnityEngine.Random.Range(0, totalTroneras - 1);

        if (nueva >= actual)
        {
            nueva++;
        }

        troneraActiva.Value = nueva;

        Debug.Log("La tronera activa cambió: " + actual + " -> " + nueva);
    }

    // ---------------------------------------------------------------
    // PUNTOS
    // ---------------------------------------------------------------

    // Lo llama TroneraDetector_R (servidor) cuando una bola de color
    // entra en la tronera activa. Siempre se retira; el punto solo se
    // cuenta si hay un tiro en curso y se confirma al terminar el turno.
    public void RegistrarBolaDeColorEmbocada(BallController_R bola)
    {
        if (!IsServer || !partidaIniciada || partidaTerminada.Value || bola == null)
        {
            return;
        }

        if (tiroRealizado.Value)
        {
            puntosTiroActual++;
        }
        else
        {
            Debug.LogWarning("Entró una bola de color sin tiro en curso. No suma puntos.");
        }

        bolasRestantes.Value = Mathf.Max(0, bolasRestantes.Value - 1);

        Debug.Log("Bola de color embocada: " + bola.name +
                  ". Puntos pendientes del tiro: " + puntosTiroActual);

        bola.RetirarBola();

        if (bolasRestantes.Value == 0)
        {
            // La partida se cierra cuando termine el turno en curso.
            Debug.Log("Ya no quedan bolas de color. La partida termina al acabar este turno.");
        }
    }

    // Lo llama TroneraDetector_R (servidor) cuando la blanca
    // entra en la tronera activa. Anula los puntos del tiro
    // y devuelve la blanca a SpawnBlanca.
    public void RegistrarBlancaEmbocada(BallController_R blanca)
    {
        if (!IsServer || !partidaIniciada || partidaTerminada.Value || blanca == null)
        {
            return;
        }

        if (tiroRealizado.Value)
        {
            if (puntosTiroActual > 0)
            {
                Debug.Log("Entró la blanca: se anulan " + puntosTiroActual +
                          " punto(s) de este tiro.");
            }
            else
            {
                Debug.Log("Entró la blanca: el jugador no suma puntos.");
            }

            blancaEmbocadaEnTiro = true;
            puntosTiroActual = 0;
        }

        if (reaparicion != null)
        {
            reaparicion.Reaparecer(blanca);
        }
        else
        {
            Debug.LogError("No hay ReaparicionBolas_R en la escena para devolver la blanca.");
        }
    }

    // Suma al jugador en turno los puntos del tiro, salvo que haya entrado la blanca.
    private void AplicarPuntosDelTiro()
    {
        if (!blancaEmbocadaEnTiro && puntosTiroActual > 0)
        {
            ulong clientId = clienteEnTurno.Value;

            for (int i = 0; i < marcador.Count; i++)
            {
                if (marcador[i].clientId == clientId)
                {
                    PuntajeJugador_R actualizado = marcador[i];
                    actualizado.puntos += puntosTiroActual;
                    marcador[i] = actualizado;

                    Debug.Log("Jugador " + actualizado.numero + " suma " +
                              puntosTiroActual + " punto(s). Total: " +
                              actualizado.puntos);
                    break;
                }
            }
        }

        puntosTiroActual = 0;
        blancaEmbocadaEnTiro = false;
    }

    private void ActualizarMarcador()
    {
        if (textoMarcador == null)
        {
            return;
        }

        if (marcador.Count == 0)
        {
            textoMarcador.text = "";
            return;
        }

        string texto = "Marcador\n";

        for (int i = 0; i < marcador.Count; i++)
        {
            PuntajeJugador_R registro = marcador[i];

            texto += "Jugador " + registro.numero + ": " + registro.puntos;

            if (IsSpawned && registro.clientId == NetworkManager.LocalClientId)
            {
                texto += " (tú)";
            }

            texto += "\n";
        }

        texto += "Bolas restantes: " + bolasRestantes.Value;

        textoMarcador.text = texto;
    }

    // ---------------------------------------------------------------
    // FIN DE PARTIDA
    // ---------------------------------------------------------------

    // True si hay que cerrar la partida. Solo el servidor.
    private bool DebeTerminarPartida()
    {
        if (bolasRestantes.Value <= 0)
        {
            return true;
        }

        // Todos los jugadores que siguen conectados completaron sus turnos.
        for (int i = 0; i < ordenTurnos.Count; i++)
        {
            int jugados;
            turnosJugados.TryGetValue(ordenTurnos[i], out jugados);

            if (jugados < turnosPorJugador)
            {
                return false;
            }
        }

        return true;
    }

    // Cierra la partida para todos. Solo el servidor.
    private void TerminarPartida()
    {
        if (!IsServer || partidaTerminada.Value)
        {
            return;
        }

        puntosTiroActual = 0;
        blancaEmbocadaEnTiro = false;

        partidaTerminada.Value = true;

        Debug.Log("Fin de la partida.");
    }

    // Construye el ranking y lo muestra. Se ejecuta en todos los jugadores.
    private void MostrarResultados()
    {
        if (panelResultados != null)
        {
            panelResultados.SetActive(true);
        }

        if (textoResultados == null)
        {
            return;
        }

        List<PuntajeJugador_R> ranking = new List<PuntajeJugador_R>();

        for (int i = 0; i < marcador.Count; i++)
        {
            ranking.Add(marcador[i]);
        }

        if (ranking.Count == 0)
        {
            textoResultados.text = "FIN DE LA PARTIDA";
            return;
        }

        // Más puntos primero; a igualdad, por número de jugador.
        ranking.Sort((a, b) =>
        {
            int comparacion = b.puntos.CompareTo(a.puntos);
            return comparacion != 0 ? comparacion : a.numero.CompareTo(b.numero);
        });

        int maximo = ranking[0].puntos;
        int ganadores = 0;
        string nombresGanadores = "";

        for (int i = 0; i < ranking.Count; i++)
        {
            if (ranking[i].puntos != maximo)
            {
                continue;
            }

            if (ganadores > 0)
            {
                nombresGanadores += ", ";
            }

            nombresGanadores += NombreJugador(ranking[i]);
            ganadores++;
        }

        string texto = "FIN DE LA PARTIDA\n\n";

        if (ganadores == 1)
        {
            texto += "Ganador: " + nombresGanadores + "\n\n";
        }
        else
        {
            texto += "Empate entre: " + nombresGanadores + "\n\n";
        }

        texto += "Ranking\n";

        int posicion = 1;

        for (int i = 0; i < ranking.Count; i++)
        {
            // Los empatados comparten posición.
            if (i > 0 && ranking[i].puntos < ranking[i - 1].puntos)
            {
                posicion = i + 1;
            }

            string linea = posicion + ". " + NombreJugador(ranking[i]) +
                           ": " + ranking[i].puntos;

            if (ranking[i].puntos == maximo)
            {
                linea = "<color=#FFD700>" + linea + "</color>";
            }

            texto += linea + "\n";
        }

        textoResultados.text = texto;
    }

    private string NombreJugador(PuntajeJugador_R registro)
    {
        string nombre = "Jugador " + registro.numero;

        if (IsSpawned && registro.clientId == NetworkManager.LocalClientId)
        {
            nombre += " (tú)";
        }

        return nombre;
    }

    // ---------------------------------------------------------------
    // TURNOS
    // ---------------------------------------------------------------

    // Registra a los jugadores, mezcla el orden y empieza el primer turno.
    // Solo el servidor.
    private void IniciarTurnos()
    {
        ordenTurnos.Clear();
        numeroPorCliente.Clear();
        turnosJugados.Clear();
        marcador.Clear();

        bolasRestantes.Value = TotalBolasColor;

        int numero = 1;

        foreach (ulong clientId in NetworkManager.ConnectedClientsIds)
        {
            numeroPorCliente[clientId] = numero;
            turnosJugados[clientId] = 0;
            ordenTurnos.Add(clientId);

            PuntajeJugador_R registro = new PuntajeJugador_R();
            registro.clientId = clientId;
            registro.numero = numero;
            registro.puntos = 0;
            marcador.Add(registro);

            numero++;
        }

        if (ordenTurnos.Count < 2)
        {
            Debug.LogWarning("Hay menos de 2 jugadores conectados. " +
                             "La partida se permite solo para pruebas.");
        }

        // Orden inicial aleatorio (Fisher-Yates).
        for (int i = ordenTurnos.Count - 1; i > 0; i--)
        {
            int j = UnityEngine.Random.Range(0, i + 1);

            ulong temporal = ordenTurnos[i];
            ordenTurnos[i] = ordenTurnos[j];
            ordenTurnos[j] = temporal;
        }

        indiceTurno = 0;
        turnosEnTroneraActual = 0;

        string orden = "";
        for (int i = 0; i < ordenTurnos.Count; i++)
        {
            orden += "J" + numeroPorCliente[ordenTurnos[i]] + " ";
        }
        Debug.Log("Orden de turnos: " + orden);

        EmpezarTurno();
    }

    // Da el turno al jugador que toca y reinicia el temporizador.
    // Solo el servidor.
    private void EmpezarTurno()
    {
        ulong clientId = ordenTurnos[indiceTurno];

        // Cada turno empieza sin resultados del tiro anterior.
        puntosTiroActual = 0;
        blancaEmbocadaEnTiro = false;

        tiroRealizado.Value = false;
        clienteEnTurno.Value = clientId;
        numeroJugadorEnTurno.Value = numeroPorCliente[clientId];
        tiempoFinTurno.Value = NetworkManager.ServerTime.Time + duracionTurno;

        Debug.Log("Turno del Jugador " + numeroJugadorEnTurno.Value);
    }

    // Termina el turno actual y empieza el siguiente. Solo el servidor.
    private void PasarTurno()
    {
        if (!IsServer || !partidaIniciada || partidaTerminada.Value || ordenTurnos.Count == 0)
        {
            return;
        }

        // El turno que acaba cuenta como jugado (por tiro o por tiempo).
        ulong quienJugo = clienteEnTurno.Value;
        int jugados;
        turnosJugados.TryGetValue(quienJugo, out jugados);
        turnosJugados[quienJugo] = jugados + 1;

        if (DebeTerminarPartida())
        {
            TerminarPartida();
            return;
        }

        turnosEnTroneraActual++;

        if (turnosEnTroneraActual >= turnosPorTronera)
        {
            CambiarTroneraActiva();
            turnosEnTroneraActual = 0;
        }

        indiceTurno = (indiceTurno + 1) % ordenTurnos.Count;

        EmpezarTurno();
    }

    // Lo llama TiroController_R (servidor) cuando el jugador dispara.
    // Detiene el temporizador y bloquea un segundo tiro.
    public void RegistrarTiroServidor()
    {
        if (!IsServer || !partidaIniciada || partidaTerminada.Value)
        {
            return;
        }

        puntosTiroActual = 0;
        blancaEmbocadaEnTiro = false;

        tiroRealizado.Value = true;
    }

    // Lo llama TiroController_R (servidor) cuando todas las bolas se detuvieron.
    public void TerminarTurnoPorTiro()
    {
        // Primero se reparten los puntos del tiro, después se pasa el turno.
        AplicarPuntosDelTiro();
        PasarTurno();
    }

    private void ComprobarTiempoAgotado()
    {
        if (!partidaIniciada || partidaTerminada.Value || ordenTurnos.Count == 0)
        {
            return;
        }

        // Con un tiro en curso, el turno acaba cuando las bolas se detienen,
        // no por tiempo.
        if (tiroRealizado.Value)
        {
            return;
        }

        if (NetworkManager.ServerTime.Time >= tiempoFinTurno.Value)
        {
            Debug.Log("Se acabó el tiempo del Jugador " +
                      numeroJugadorEnTurno.Value);

            PasarTurno();
        }
    }

    private void QuitarJugadorDeTurnos(ulong clientId)
    {
        int posicion = ordenTurnos.IndexOf(clientId);

        if (posicion < 0)
        {
            return;
        }

        bool eraSuTurno = (posicion == indiceTurno);

        ordenTurnos.RemoveAt(posicion);
        numeroPorCliente.Remove(clientId);
        turnosJugados.Remove(clientId);

        if (ordenTurnos.Count == 0)
        {
            numeroJugadorEnTurno.Value = 0;
            TerminarPartida();
            return;
        }

        if (posicion < indiceTurno)
        {
            indiceTurno--;
        }

        // Si los que quedan ya cumplieron sus turnos, la partida termina aquí.
        if (DebeTerminarPartida())
        {
            TerminarPartida();
            return;
        }

        if (eraSuTurno)
        {
            // En esa misma posición ahora está el siguiente jugador.
            indiceTurno = indiceTurno % ordenTurnos.Count;
            EmpezarTurno();
        }
    }

    // TEMPORAL: botón para probar la rotación de turnos.
    // Se puede borrar ahora que existe el tiro real.
    public void BotonPasarTurno()
    {
        if (!PartidaActiva)
        {
            return;
        }

        PasarTurnoServerRpc();
    }

    [ServerRpc(RequireOwnership = false)]
    private void PasarTurnoServerRpc(ServerRpcParams rpcParams = default)
    {
        if (partidaTerminada.Value)
        {
            return;
        }

        // Solo el jugador en turno puede pasarlo.
        if (rpcParams.Receive.SenderClientId != clienteEnTurno.Value)
        {
            Debug.LogWarning("Un jugador intentó pasar un turno que no era suyo.");
            return;
        }

        // No se puede pasar el turno mientras las bolas se están moviendo.
        if (tiroRealizado.Value)
        {
            return;
        }

        PasarTurno();
    }

    // Se ejecuta en todos los jugadores, cada frame.
    private void ActualizarHUDTurno()
    {
        if (partidaTerminada.Value)
        {
            EscribirTextoTurno("Fin de la partida");
            EscribirTextoTiempo("");
            return;
        }

        if (numeroJugadorEnTurno.Value <= 0)
        {
            EscribirTextoTurno("");
            EscribirTextoTiempo("");
            return;
        }

        bool esMiTurno =
            (clienteEnTurno.Value == NetworkManager.LocalClientId);

        if (esMiTurno)
        {
            EscribirTextoTurno("¡Es tu turno!");
        }
        else
        {
            EscribirTextoTurno("Turno del Jugador " + numeroJugadorEnTurno.Value);
        }

        if (tiroRealizado.Value)
        {
            EscribirTextoTiempo("Bolas en movimiento...");
            return;
        }

        double restante = tiempoFinTurno.Value - NetworkManager.ServerTime.Time;
        int segundos = Mathf.CeilToInt(Mathf.Max(0f, (float)restante));

        EscribirTextoTiempo("Tiempo: " + segundos);
    }

    private void EscribirTextoTurno(string texto)
    {
        if (textoTurno == null || texto == ultimoTextoTurno)
        {
            return;
        }

        ultimoTextoTurno = texto;
        textoTurno.text = texto;
    }

    private void EscribirTextoTiempo(string texto)
    {
        if (textoTiempo == null || texto == ultimoTextoTiempo)
        {
            return;
        }

        ultimoTextoTiempo = texto;
        textoTiempo.text = texto;
    }

    // ---------------------------------------------------------------
    // INICIO DE PARTIDA
    // ---------------------------------------------------------------

    public void IniciarPartida()
    {
        if (!IsServer)
        {
            Debug.LogWarning("Solo el Host puede iniciar la partida.");
            return;
        }

        if (partidaIniciada)
        {
            Debug.LogWarning("La partida ya fue iniciada.");
            return;
        }

        if (ballSpawner == null)
        {
            Debug.LogError("No se asignó BallSpawner_R.");
            return;
        }

        bool generacionExitosa = ballSpawner.GenerarBolas();

        if (!generacionExitosa)
        {
            Debug.LogError("No se pudo generar la distribución de bolas.");
            return;
        }

        ElegirPrimeraTroneraActiva();
        IniciarTurnos();

        partidaActiva.Value = true;
        partidaIniciada = true;

        Debug.Log("¡La última tronera ha comenzado!");
    }
}