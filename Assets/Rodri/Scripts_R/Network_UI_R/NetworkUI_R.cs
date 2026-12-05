using UnityEngine;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using TMPro;

public class NetworkUI_R : MonoBehaviour
{
    [Header("Configuración de conexión")]
    [SerializeField] private TMP_InputField inputIP;
    [SerializeField] private ushort puerto = 7777;

    [Header("Paneles de interfaz")]
    [SerializeField] private GameObject panelConexion;
    [SerializeField] private GameObject panelPartida;

    // Botón que solo debe ver el Host.
    [SerializeField] private GameObject botonIniciarPartida;

    private UnityTransport transport;

    private bool ObtenerReferencias()
    {
        if (NetworkManager.Singleton == null)
        {
            Debug.LogError("No se encontró un NetworkManager activo.");
            return false;
        }

        transport = NetworkManager.Singleton.GetComponent<UnityTransport>();

        if (transport == null)
        {
            Debug.LogError("No se encontró UnityTransport en NetworkManager.");
            return false;
        }

        return true;
    }

    public void CrearPartida()
    {
        if (!ObtenerReferencias())
        {
            return;
        }

        if (NetworkManager.Singleton.IsListening)
        {
            Debug.LogWarning("Ya existe una conexión activa.");
            return;
        }

        transport.SetConnectionData(
            "127.0.0.1",
            puerto,
            "0.0.0.0"
        );

        bool iniciado = NetworkManager.Singleton.StartHost();

        if (iniciado)
        {
            Debug.Log("Partida creada. Eres el Host.");

            if (panelConexion != null)
            {
                panelConexion.SetActive(false);
            }

            if (panelPartida != null)
            {
                panelPartida.SetActive(true);
            }

            // El Host sí puede iniciar la partida.
            if (botonIniciarPartida != null)
            {
                botonIniciarPartida.SetActive(true);
            }
        }
        else
        {
            Debug.LogError("No se pudo iniciar el Host.");
        }
    }

    public void UnirsePartida()
    {
        if (!ObtenerReferencias())
        {
            return;
        }

        if (NetworkManager.Singleton.IsListening)
        {
            Debug.LogWarning("Ya existe una conexión activa.");
            return;
        }

        if (inputIP == null)
        {
            Debug.LogError("No se asignó el campo InputIP.");
            return;
        }

        string direccionIP = inputIP.text.Trim();

        if (string.IsNullOrWhiteSpace(direccionIP))
        {
            Debug.LogWarning("Ingresa la IP del Host.");
            return;
        }

        transport.SetConnectionData(
            direccionIP,
            puerto
        );

        bool iniciado = NetworkManager.Singleton.StartClient();

        if (iniciado)
        {
            Debug.Log("Intentando conectar con el Host...");

            if (panelConexion != null)
            {
                panelConexion.SetActive(false);
            }

            // El cliente ve el panel (con la lista de jugadores)
            // pero sin el botón de iniciar.
            if (panelPartida != null)
            {
                panelPartida.SetActive(true);
            }

            if (botonIniciarPartida != null)
            {
                botonIniciarPartida.SetActive(false);
            }
        }
        else
        {
            Debug.LogError("No se pudo iniciar el Cliente.");
        }
    }
}