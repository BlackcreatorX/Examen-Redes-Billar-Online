using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

public enum GamePhase
{
    WaitingForPlayers,
    Aiming,
    BallsMoving,
    PlacingObstacle,
    GameOver
}

public enum BallType
{
    None,
    Solid,   // Lisas (1-7)
    Striped, // Rayadas (9-15)
    Eight,   // Bola 8
    Cue      // Bola blanca
}

public class ObstaclePoolManager : NetworkBehaviour
{
    public static ObstaclePoolManager Instance { get; private set; }

    [Header("Configuración de Partida")]
    [SerializeField] private int minPlayersToStart = 2;
    [SerializeField] private int maxPlayers = 8;
    [SerializeField] private bool autoStartWhenMinReached = false;

    [Header("Referencias 3D")]
    [SerializeField] private Rigidbody cueBallRb;
    [SerializeField] private Vector3 cueBallSpawnPos = new Vector3(0f, 0.5f, 0f);
    [SerializeField] private GameObject obstaclePrefab; // Requiere NetworkObject y PoolObstacle
    [SerializeField] private LayerMask tableLayerMask;
    [SerializeField] private float stopVelocityThreshold = 0.05f;
    [SerializeField] private float maxShotForce = 20f;

    // Variables de red sincronizadas
    public NetworkVariable<GamePhase> CurrentPhase = new(GamePhase.WaitingForPlayers);
    public NetworkVariable<ulong> CurrentTurnClientId = new(0);
    public NetworkVariable<int> WinningTeam = new(-1);

    // Eventos locales para la UI
    public event Action<ulong, GamePhase> OnStateUpdated;
    public event Action<string> OnNotificationMessage;
    public event Action<bool, string> OnGameOverUI; // (ganoElJugadorLocal, motivo)

    // Estado interno del servidor
    private readonly List<ulong> connectedPlayers = new();
    private readonly Dictionary<ulong, int> playerTeams = new();
    private readonly BallType[] teamCategories = { BallType.None, BallType.None };
    private readonly List<PoolObstacle> activeObstacles = new();
    private readonly List<Rigidbody> allBalls = new();

    // Equipo local guardado en cada cliente para saber si gano o perdio
    public int LocalPlayerTeam { get; private set; } = -1;

    private int currentTurnIndex = 0;
    private bool scoredOwnBallThisTurn = false;
    private bool pocketedAnyBallThisTurn = false;
    private bool foulThisTurn = false;

    private void Awake()
    {
        Instance = this;
    }

    public override void OnNetworkSpawn()
    {
        CurrentPhase.OnValueChanged += (_, newPhase) => OnStateUpdated?.Invoke(CurrentTurnClientId.Value, newPhase);
        CurrentTurnClientId.OnValueChanged += (_, newTurnId) => OnStateUpdated?.Invoke(newTurnId, CurrentPhase.Value);

        if (IsServer)
        {
            NetworkManager.Singleton.OnClientConnectedCallback += OnClientConnected;
            NetworkManager.Singleton.OnClientDisconnectCallback += OnClientDisconnected;

            allBalls.Clear();
            foreach (var ball in FindObjectsByType<PoolBall>(FindObjectsSortMode.None))
            {
                allBalls.Add(ball.GetComponent<Rigidbody>());
            }

            foreach (ulong clientId in NetworkManager.Singleton.ConnectedClientsIds)
            {
                RegisterPlayer(clientId);
            }
        }
    }

    public override void OnNetworkDespawn()
    {
        if (IsServer && NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientConnectedCallback -= OnClientConnected;
            NetworkManager.Singleton.OnClientDisconnectCallback -= OnClientDisconnected;
        }
    }

    private void OnClientConnected(ulong clientId)
    {
        if (!IsServer) return;
        RegisterPlayer(clientId);
    }

    private void RegisterPlayer(ulong clientId)
    {
        if (connectedPlayers.Count >= maxPlayers || connectedPlayers.Contains(clientId)) return;

        connectedPlayers.Add(clientId);
        int assignedTeam = (connectedPlayers.Count - 1) % 2;
        playerTeams[clientId] = assignedTeam;

        // Avisar al cliente qué equipo le tocó
        AssignTeamClientRpc(clientId, assignedTeam);

        if (autoStartWhenMinReached && CurrentPhase.Value == GamePhase.WaitingForPlayers && connectedPlayers.Count >= minPlayersToStart)
        {
            StartMatch();
        }
    }

    private void OnClientDisconnected(ulong clientId)
    {
        if (!IsServer || !connectedPlayers.Contains(clientId)) return;

        int removedIndex = connectedPlayers.IndexOf(clientId);
        bool wasTheirTurn = (CurrentTurnClientId.Value == clientId);

        connectedPlayers.RemoveAt(removedIndex);
        playerTeams.Remove(clientId);

        if (CurrentPhase.Value == GamePhase.WaitingForPlayers || CurrentPhase.Value == GamePhase.GameOver)
            return;

        if (connectedPlayers.Count < minPlayersToStart)
        {
            int winner = connectedPlayers.Count == 1 ? playerTeams[connectedPlayers[0]] : -1;
            FinishGame(winner, "Un jugador se desconectó y no quedan suficientes participantes.");
            return;
        }

        if (removedIndex < currentTurnIndex) currentTurnIndex--;
        else if (currentTurnIndex >= connectedPlayers.Count) currentTurnIndex = 0;

        if (wasTheirTurn)
        {
            CurrentTurnClientId.Value = connectedPlayers[currentTurnIndex];
            if (CurrentPhase.Value == GamePhase.PlacingObstacle)
            {
                CurrentPhase.Value = GamePhase.Aiming;
            }
        }
    }

    public void StartMatch()
    {
        if (!IsServer || connectedPlayers.Count < minPlayersToStart) return;

        currentTurnIndex = 0;
        CurrentTurnClientId.Value = connectedPlayers[currentTurnIndex];
        CurrentPhase.Value = GamePhase.Aiming;
        BroadcastNotificationClientRpc($"¡Partida iniciada con {connectedPlayers.Count} jugadores!");
    }

    private void Update()
    {
        if (IsServer && CurrentPhase.Value == GamePhase.BallsMoving)
        {
            if (AreAllBallsStopped())
            {
                if (!pocketedAnyBallThisTurn)
                {
                    BroadcastNotificationClientRpc($"Jugador {CurrentTurnClientId.Value + 1} no anotó ninguna bola.");
                }
                CurrentPhase.Value = GamePhase.PlacingObstacle;
            }
        }

        if (IsClient && CurrentTurnClientId.Value == NetworkManager.Singleton.LocalClientId)
        {
            HandleLocalInput();
        }
    }

    private void HandleLocalInput()
    {
        if (Mouse.current == null) return;

        if (Mouse.current.leftButton.wasPressedThisFrame)
        {
            Ray ray = Camera.main.ScreenPointToRay(Mouse.current.position.ReadValue());
            if (Physics.Raycast(ray, out RaycastHit hit, 100f, tableLayerMask))
            {
                if (CurrentPhase.Value == GamePhase.Aiming)
                {
                    Vector3 dir = hit.point - cueBallRb.position;
                    dir.y = 0f;
                    float force = Mathf.Clamp(dir.magnitude * 5f, 2f, maxShotForce);
                    RequestShootServerRpc(dir.normalized, force);
                }
                else if (CurrentPhase.Value == GamePhase.PlacingObstacle)
                {
                    Vector3 spawnPos = hit.point + Vector3.up * 0.25f;
                    RequestPlaceObstacleServerRpc(spawnPos);
                }
            }
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
private void RequestShootServerRpc(Vector3 direction, float force, RpcParams rpcParams = default)
{
    if (CurrentPhase.Value != GamePhase.Aiming) return;
    if (rpcParams.Receive.SenderClientId != CurrentTurnClientId.Value) return;

    scoredOwnBallThisTurn = false;
    pocketedAnyBallThisTurn = false;
    foulThisTurn = false;

    cueBallRb.AddForce(direction * Mathf.Clamp(force, 0f, maxShotForce), ForceMode.Impulse);
    CurrentPhase.Value = GamePhase.BallsMoving;
}

[Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
private void RequestPlaceObstacleServerRpc(Vector3 position, RpcParams rpcParams = default)
{
    if (CurrentPhase.Value != GamePhase.PlacingObstacle) return;
    if (rpcParams.Receive.SenderClientId != CurrentTurnClientId.Value) return;

    GameObject obsObj = Instantiate(obstaclePrefab, position, Quaternion.identity);
    obsObj.GetComponent<NetworkObject>().Spawn();

    PoolObstacle obstacle = obsObj.GetComponent<PoolObstacle>();
    obstacle.Initialize(3);
    activeObstacles.Add(obstacle);

    EndTurn();
}

    private void EndTurn()
    {
        for (int i = activeObstacles.Count - 1; i >= 0; i--)
        {
            if (activeObstacles[i] == null)
            {
                activeObstacles.RemoveAt(i);
                continue;
            }

            if (activeObstacles[i].TickTurn())
            {
                activeObstacles[i].GetComponent<NetworkObject>().Despawn(true);
                activeObstacles.RemoveAt(i);
            }
        }

        if (foulThisTurn || !scoredOwnBallThisTurn)
        {
            currentTurnIndex = (currentTurnIndex + 1) % connectedPlayers.Count;
            CurrentTurnClientId.Value = connectedPlayers[currentTurnIndex];
        }

        CurrentPhase.Value = GamePhase.Aiming;
    }

    public void OnBallPocketed(PoolBall ball)
    {
        if (!IsServer || CurrentPhase.Value == GamePhase.GameOver) return;

        pocketedAnyBallThisTurn = true;
        ulong currentPlayer = CurrentTurnClientId.Value;
        int currentTeam = playerTeams[currentPlayer];
        int opponentTeam = (currentTeam == 0) ? 1 : 0;

        if (ball.Type == BallType.Cue)
        {
            foulThisTurn = true;
            Rigidbody rb = ball.GetComponent<Rigidbody>();
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            ball.transform.position = cueBallSpawnPos;

            BroadcastNotificationClientRpc($"¡Falta! Jugador {currentPlayer + 1} anotó la Bola Blanca.");
            return;
        }

        if (ball.Type == BallType.Eight)
        {
            bool legalWin = HasClearedTeamBalls(currentTeam);
            int winnerTeam = legalWin ? currentTeam : opponentTeam;
            string reason = legalWin
                ? $"Jugador {currentPlayer + 1} anotó la Bola 8 legalmente."
                : $"Jugador {currentPlayer + 1} anotó la Bola 8 antes de tiempo.";

            allBalls.Remove(ball.GetComponent<Rigidbody>());
            ball.GetComponent<NetworkObject>().Despawn(true);

            FinishGame(winnerTeam, reason);
            return;
        }

        // Asignación de Lisas o Rayadas
        if (teamCategories[currentTeam] == BallType.None)
        {
            teamCategories[currentTeam] = ball.Type;
            teamCategories[opponentTeam] = (ball.Type == BallType.Solid) ? BallType.Striped : BallType.Solid;
        }

        if (teamCategories[currentTeam] == ball.Type)
        {
            scoredOwnBallThisTurn = true;
        }

        string tipoTexto = (ball.Type == BallType.Solid) ? "Bola Lisa" : "Bola Rayada";
        BroadcastNotificationClientRpc($"¡Jugador {currentPlayer + 1} anotó una {tipoTexto}!");

        allBalls.Remove(ball.GetComponent<Rigidbody>());
        ball.GetComponent<NetworkObject>().Despawn(true);
    }

    private void FinishGame(int winnerTeam, string reason)
    {
        WinningTeam.Value = winnerTeam;
        CurrentPhase.Value = GamePhase.GameOver;
        NotifyGameOverClientRpc(winnerTeam, reason);
    }

    private bool HasClearedTeamBalls(int team)
    {
        BallType targetType = teamCategories[team];
        if (targetType == BallType.None) return false;

        foreach (var rb in allBalls)
        {
            if (rb != null && rb.TryGetComponent(out PoolBall ball) && ball.Type == targetType)
                return false;
        }
        return true;
    }

    private bool AreAllBallsStopped()
    {
        foreach (var rb in allBalls)
        {
            if (rb != null && rb.linearVelocity.magnitude > stopVelocityThreshold)
                return false;
        }
        return true;
    }

    // --- RPCs hacia los Clientes para la UI ---

    [ClientRpc]
    private void AssignTeamClientRpc(ulong targetClientId, int team)
    {
        if (NetworkManager.Singleton.LocalClientId == targetClientId)
        {
            LocalPlayerTeam = team;
        }
    }

    [ClientRpc]
    private void BroadcastNotificationClientRpc(string message)
    {
        OnNotificationMessage?.Invoke(message);
    }

    [ClientRpc]
    private void NotifyGameOverClientRpc(int winningTeam, string reason)
    {
        bool localWon = (LocalPlayerTeam == winningTeam);
        OnGameOverUI?.Invoke(localWon, reason);
    }
}