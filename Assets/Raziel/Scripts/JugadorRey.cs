using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ReyDeLaMesa
{
    public class JugadorRey : NetworkBehaviour
    {
        public static readonly List<JugadorRey> Todos = new List<JugadorRey>();

        public float fuerza = 10f;
        public float fuerzaEmbestida = 8f;
        public float cooldownEmbestida = 2f;
        public int vidasIniciales = 3;

        public NetworkVariable<int> vidas = new NetworkVariable<int>(3);
        public NetworkVariable<bool> eliminado = new NetworkVariable<bool>(false);

        static readonly Color[] colores =
        {
            Color.red, Color.blue, Color.green, Color.yellow,
            Color.magenta, Color.cyan, new Color(1f, 0.5f, 0f), Color.white
        };

        Rigidbody rb;
        Renderer render;
        NetworkTransform netTransform;
        Vector2 entrada;
        Vector2 ultimaEntrada;
        float siguienteEmbestida;

        void Awake()
        {
            rb = GetComponent<Rigidbody>();
            render = GetComponent<Renderer>();
            netTransform = GetComponent<NetworkTransform>();
        }

        public override void OnNetworkSpawn()
        {
            Todos.Add(this);
            render.material.color = colores[(int)(OwnerClientId % (ulong)colores.Length)];
            render.enabled = !eliminado.Value;
            eliminado.OnValueChanged += CambioEliminado;

            if (IsServer)
            {
                vidas.Value = vidasIniciales;
            }
        }

        public override void OnNetworkDespawn()
        {
            Todos.Remove(this);
            eliminado.OnValueChanged -= CambioEliminado;
        }

        void CambioEliminado(bool anterior, bool actual)
        {
            render.enabled = !actual;
        }

        void Update()
        {
            if (!IsSpawned || !IsOwner) return;

            var teclado = Keyboard.current;
            if (teclado == null) return;

            Vector2 dir = Vector2.zero;
            if (teclado.wKey.isPressed) dir.y += 1f;
            if (teclado.sKey.isPressed) dir.y -= 1f;
            if (teclado.dKey.isPressed) dir.x += 1f;
            if (teclado.aKey.isPressed) dir.x -= 1f;
            dir = dir.normalized;

            if (dir != ultimaEntrada)
            {
                ultimaEntrada = dir;
                MoverRpc(dir);
            }

            if (teclado.spaceKey.wasPressedThisFrame)
            {
                EmbestidaRpc();
            }
        }

        [Rpc(SendTo.Server)]
        void MoverRpc(Vector2 dir)
        {
            entrada = Vector2.ClampMagnitude(dir, 1f);
        }

        [Rpc(SendTo.Server)]
        void EmbestidaRpc()
        {
            if (eliminado.Value || Time.time < siguienteEmbestida) return;

            Vector3 dir = new Vector3(entrada.x, 0f, entrada.y);
            if (dir.sqrMagnitude < 0.01f)
            {
                dir = rb.linearVelocity;
                dir.y = 0f;
            }
            if (dir.sqrMagnitude < 0.01f) return;

            siguienteEmbestida = Time.time + cooldownEmbestida;
            rb.AddForce(dir.normalized * fuerzaEmbestida, ForceMode.Impulse);
        }

        void FixedUpdate()
        {
            if (!IsSpawned || !IsServer || eliminado.Value) return;

            rb.AddForce(new Vector3(entrada.x, 0f, entrada.y) * fuerza, ForceMode.Force);

            if (transform.position.y < -1.5f)
            {
                CaerDelMapa();
            }
        }

        public void CaerDelMapa()
        {
            if (!IsServer || eliminado.Value) return;

            vidas.Value--;

            if (vidas.Value <= 0)
            {
                eliminado.Value = true;
                Teletransportar(new Vector3(0f, -20f, 0f));
                rb.isKinematic = true;
            }
            else
            {
                Reaparecer();
            }
        }

        public void Reiniciar()
        {
            if (!IsServer) return;

            vidas.Value = vidasIniciales;
            eliminado.Value = false;
            rb.isKinematic = false;
            siguienteEmbestida = 0f;
            Reaparecer();
        }

        void Reaparecer()
        {
            Vector2 r = Random.insideUnitCircle * 1.5f;
            Teletransportar(new Vector3(r.x, 0.5f, r.y));
        }

        void Teletransportar(Vector3 posicion)
        {
            if (!rb.isKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            rb.position = posicion;
            transform.position = posicion;
            netTransform.Teleport(posicion, Quaternion.identity, transform.localScale);
        }
    }
}
