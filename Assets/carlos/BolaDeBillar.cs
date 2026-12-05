using System;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

public class BolaDeBillar : MonoBehaviour
{
    public static event Action BolaObjetivoEmbocada;
    [Min(0f)] public float velocidadMaximaParaAhogarse = 2f;
    [Range(0f, 1f)] public float reboteDeLasBolas = 0.75f;
    private static PhysicsMaterial materialDeRebote;

    private Rigidbody cuerpoFisico;
    private Vector3 posicionInicial;
    private bool yaFueEmbocada;

    void Awake()
    {
        cuerpoFisico = GetComponent<Rigidbody>();
        posicionInicial = transform.position;
        ConfigurarRebotes();
    }

    private void ConfigurarRebotes()
    {
        if (materialDeRebote == null)
        {
            materialDeRebote = new PhysicsMaterial("Material de rebote del billar")
            {
                bounciness = reboteDeLasBolas,
                dynamicFriction = 0.12f,
                staticFriction = 0.12f,
                bounceCombine = PhysicsMaterialCombine.Maximum,
                frictionCombine = PhysicsMaterialCombine.Minimum
            };
        }

        foreach (Collider colisionador in GetComponents<Collider>())
        {
            colisionador.material = materialDeRebote;
        }

        foreach (Collider colisionador in FindObjectsByType<Collider>(FindObjectsSortMode.None))
        {
            string nombre = colisionador.gameObject.name;
            if (!colisionador.isTrigger && (nombre.StartsWith("Barrera") || nombre.StartsWith("Pieza de mesa")))
            {
                colisionador.material = materialDeRebote;
            }
        }
    }

    void OnTriggerEnter(Collider otroColisionador)
    {
        NetworkManager red = NetworkManager.Singleton;
        if (red != null && red.IsListening && !red.IsServer) return;

        if (!otroColisionador.CompareTag("Bolsillo"))
        {
            return;
        }

        if (gameObject.name == "Bola blanca")
        {
            float velocidadDeImpacto = cuerpoFisico != null ? cuerpoFisico.linearVelocity.magnitude : 0f;
            if (velocidadDeImpacto > velocidadMaximaParaAhogarse)
            {
                Vector3 direccionDeSalida = transform.position - otroColisionador.transform.position;
                direccionDeSalida.y = 0f;
                if (direccionDeSalida.sqrMagnitude < 0.001f) direccionDeSalida = -cuerpoFisico.linearVelocity;
                direccionDeSalida.Normalize();
                cuerpoFisico.position = otroColisionador.transform.position + direccionDeSalida * 1f;
                cuerpoFisico.linearVelocity = Vector3.Reflect(cuerpoFisico.linearVelocity, direccionDeSalida) * 0.75f;
                cuerpoFisico.WakeUp();
                return;
            }

            if (cuerpoFisico != null)
            {
                cuerpoFisico.linearVelocity = Vector3.zero;
                cuerpoFisico.angularVelocity = Vector3.zero;
                cuerpoFisico.position = posicionInicial;
                NetworkTransform sincronizador = GetComponent<NetworkTransform>();
                if (sincronizador != null && sincronizador.IsSpawned)
                    sincronizador.Teleport(posicionInicial, transform.rotation, transform.localScale);
                cuerpoFisico.WakeUp();
            }
            else
            {
                transform.position = posicionInicial;
            }

            return;
        }

        if (!yaFueEmbocada)
        {
            yaFueEmbocada = true;
            BolaObjetivoEmbocada?.Invoke();
            NetworkObject objetoDeRed = GetComponent<NetworkObject>();
            if (objetoDeRed != null && objetoDeRed.IsSpawned)
                objetoDeRed.Despawn(true);
            else
                Destroy(gameObject);
        }
    }
}
