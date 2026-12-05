using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

public class PoolNetworkConnector : MonoBehaviour
{
    [Header("Configuración de Red")]
    [SerializeField] private string ipAddress = "127.0.0.1";
    [SerializeField] private ushort port = 7777;
    [SerializeField] private int maxPlayers = 8;

    private void Start()
    {
        if (NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.ConnectionApprovalCallback += ApprovalCheck;
        }
    }

    private void OnDestroy()
    {
        if (NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.ConnectionApprovalCallback -= ApprovalCheck;
        }
    }

    private void ApprovalCheck(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
    {
        int currentPlayers = NetworkManager.Singleton.ConnectedClientsIds.Count;
        response.Approved = currentPlayers < maxPlayers;
        response.CreatePlayerObject = false;
        response.Pending = false;
    }

    public void StartHost()
    {
        ConfigureTransport();
        NetworkManager.Singleton.StartHost();
    }

    public void StartClient(string targetIp = "")
    {
        if (!string.IsNullOrEmpty(targetIp)) ipAddress = targetIp;
        ConfigureTransport();
        NetworkManager.Singleton.StartClient();
    }

    private void ConfigureTransport()
    {
        var transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
        if (transport != null)
        {
            transport.SetConnectionData(ipAddress, port);
        }
    }
}