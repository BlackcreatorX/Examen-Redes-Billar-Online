using UnityEngine;
using Unity.Netcode;
using System.Collections.Generic;

public class BallSpawner_R : MonoBehaviour
{
    [Header("Prefabs de las bolas")]
    [SerializeField] private GameObject[] prefabsBolasColor;
    [SerializeField] private GameObject prefabBolaBlanca;

    [Header("Puntos de aparición")]
    [SerializeField] private Transform spawnBolas;
    [SerializeField] private Transform spawnBlanca;

    [Header("Distribución")]
    [SerializeField] private float separacionBolas = 0.52f;
    [SerializeField] private float alturaBolas = 0.05f;

    private bool partidaGenerada = false;

    // Genera todas las bolas al iniciar la partida.
    // Este método debe ser llamado por el servidor.
    public bool GenerarBolas()
    {
        if (NetworkManager.Singleton == null)
        {
            Debug.LogWarning("No existe un NetworkManager activo.");
            return false;
        }

        if (!NetworkManager.Singleton.IsServer)
        {
            Debug.LogWarning("Solo el servidor puede generar las bolas.");
            return false;
        }

        if (partidaGenerada)
        {
            Debug.LogWarning("Las bolas ya fueron generadas.");
            return false;
        }

        if (!ConfiguracionValida())
        {
            return false;
        }

        GenerarBolasColor();
        GenerarBolaBlanca();

        partidaGenerada = true;

        Debug.Log("Las 21 bolas fueron generadas correctamente.");

        return true;
    }

    private bool ConfiguracionValida()
    {
        if (prefabsBolasColor == null || prefabsBolasColor.Length != 10)
        {
            Debug.LogError("Debes asignar exactamente 10 prefabs de bolas de colores.");
            return false;
        }

        if (prefabBolaBlanca == null)
        {
            Debug.LogError("Falta asignar el prefab de la bola blanca.");
            return false;
        }

        if (spawnBolas == null || spawnBlanca == null)
        {
            Debug.LogError("Faltan asignar los puntos de aparición.");
            return false;
        }

        for (int i = 0; i < prefabsBolasColor.Length; i++)
        {
            if (prefabsBolasColor[i] == null ||
                prefabsBolasColor[i].GetComponent<NetworkObject>() == null)
            {
                Debug.LogError("Un prefab de color no tiene NetworkObject asignado.");
                return false;
            }
        }

        if (prefabBolaBlanca.GetComponent<NetworkObject>() == null)
        {
            Debug.LogError("El prefab blanco no tiene NetworkObject asignado.");
            return false;
        }

        return true;
    }

    // Crea una lista con los 20 colores (cada uno 2 veces) y la mezcla.
    // Así cada color sigue apareciendo exactamente dos veces,
    // pero en posiciones aleatorias de la cuadrícula.
    private List<int> BarajarColores()
    {
        List<int> colores = new List<int>();

        for (int i = 0; i < 20; i++)
        {
            colores.Add(i / 2);
        }

        // Algoritmo Fisher-Yates
        for (int i = colores.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);

            int temporal = colores[i];
            colores[i] = colores[j];
            colores[j] = temporal;
        }

        return colores;
    }

    private void GenerarBolasColor()
    {
        List<int> coloresBarajados = BarajarColores();

        for (int i = 0; i < 20; i++)
        {
            int indiceColor = coloresBarajados[i];

            int columna = i % 5;
            int fila = i / 5;

            float desplazamientoX = (columna - 2) * separacionBolas;
            float desplazamientoZ = (fila - 1.5f) * separacionBolas;

            Vector3 posicion =
                spawnBolas.position +
                spawnBolas.right * desplazamientoX +
                spawnBolas.forward * desplazamientoZ +
                spawnBolas.up * alturaBolas;

            CrearBola(prefabsBolasColor[indiceColor], posicion);
        }
    }

    private void GenerarBolaBlanca()
    {
        Vector3 posicion = spawnBlanca.position +
                           spawnBlanca.up * alturaBolas;

        CrearBola(prefabBolaBlanca, posicion);
    }

    private void CrearBola(GameObject prefab, Vector3 posicion)
    {
        GameObject nuevaBola = Instantiate(
            prefab,
            posicion,
            prefab.transform.rotation
        );

        NetworkObject networkObject =
            nuevaBola.GetComponent<NetworkObject>();

        networkObject.Spawn(true);
    }
}