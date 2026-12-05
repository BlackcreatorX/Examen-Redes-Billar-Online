using TMPro;
using Unity.Netcode;
using UnityEngine;

public class PoolUIManager : MonoBehaviour
{
    [Header("HUD Principal")]
    [SerializeField] private TMP_Text turnText;
    [SerializeField] private TMP_Text phaseText;
    [SerializeField] private TMP_Text eventNotificationText;

    [Header("Panel de Fin de Partida")]
    [SerializeField] private GameObject gameOverPanel;
    [SerializeField] private TMP_Text resultTitleText;
    [SerializeField] private TMP_Text resultReasonText;

    private void Start()
    {
        if (gameOverPanel != null) gameOverPanel.SetActive(false);
        if (eventNotificationText != null) eventNotificationText.text = "";

        if (ObstaclePoolManager.Instance != null)
        {
            ObstaclePoolManager.Instance.OnStateUpdated += UpdateTurnAndPhaseUI;
            ObstaclePoolManager.Instance.OnNotificationMessage += ShowNotification;
            ObstaclePoolManager.Instance.OnGameOverUI += ShowGameOver;

            UpdateTurnAndPhaseUI(
                ObstaclePoolManager.Instance.CurrentTurnClientId.Value,
                ObstaclePoolManager.Instance.CurrentPhase.Value
            );
        }
    }

    private void OnDestroy()
    {
        if (ObstaclePoolManager.Instance != null)
        {
            ObstaclePoolManager.Instance.OnStateUpdated -= UpdateTurnAndPhaseUI;
            ObstaclePoolManager.Instance.OnNotificationMessage -= ShowNotification;
            ObstaclePoolManager.Instance.OnGameOverUI -= ShowGameOver;
        }
    }

    private void UpdateTurnAndPhaseUI(ulong currentTurnClientId, GamePhase phase)
    {
        if (phase == GamePhase.WaitingForPlayers)
        {
            turnText.text = "Esperando jugadores...";
            phaseText.text = "El Host puede iniciar la partida";
            return;
        }

        if (phase == GamePhase.GameOver)
        {
            turnText.text = "Partida Finalizada";
            phaseText.text = "";
            return;
        }

        bool isMyTurn = NetworkManager.Singleton != null &&
                        currentTurnClientId == NetworkManager.Singleton.LocalClientId;

        turnText.text = isMyTurn
            ? $"¡TU TURNO! (Jugador {currentTurnClientId + 1})"
            : $"Turno de: Jugador {currentTurnClientId + 1}";

        phaseText.text = phase switch
        {
            GamePhase.Aiming => isMyTurn ? "Fase: Haz clic en la mesa para tirar" : "Fase: Apuntando...",
            GamePhase.BallsMoving => "Fase: Bolas en movimiento...",
            GamePhase.PlacingObstacle => isMyTurn ? "Fase: Haz clic en la mesa para colocar un obstáculo" : "Fase: Colocando obstáculo...",
            _ => ""
        };
    }

    private void ShowNotification(string message)
    {
        if (eventNotificationText != null)
        {
            eventNotificationText.text = message;
        }
    }

    private void ShowGameOver(bool localPlayerWon, string reason)
    {
        if (gameOverPanel != null) gameOverPanel.SetActive(true);

        if (resultTitleText != null)
        {
            resultTitleText.text = localPlayerWon ? "¡VICTORIA!" : "DERROTA";
            resultTitleText.color = localPlayerWon ? Color.green : Color.red;
        }

        if (resultReasonText != null)
        {
            resultReasonText.text = reason;
        }
    }
}