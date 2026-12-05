using System;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

public class HudZonaImpacto : MonoBehaviour
{
    const ushort Puerto = 7777;
    const float AlturaVirtual = 720f;

    string ip = "127.0.0.1";
    BallController[] bolas = new BallController[0];
    float proximoRefresco;
    bool listo;

    Texture2D texPanel, texBoton, texBotonHover, texPrimario, texPrimarioHover, texFila, texCirculo;
    GUIStyle sPanel, sFila, sTitulo, sTituloCentro, sSub, sSubCentro, sMensaje, sNombre, sPuntos, sHint;
    GUIStyle sBoton, sBotonPrimario, sCampo;

    void Update()
    {
        if (Time.time < proximoRefresco) return;
        proximoRefresco = Time.time + 0.5f;

        bolas = FindObjectsByType<BallController>(FindObjectsSortMode.None);
        Array.Sort(bolas, (a, b) => a.ColorIndex.Value.CompareTo(b.ColorIndex.Value));
    }

    void OnDestroy()
    {
        Destroy(texPanel);
        Destroy(texBoton);
        Destroy(texBotonHover);
        Destroy(texPrimario);
        Destroy(texPrimarioHover);
        Destroy(texFila);
        Destroy(texCirculo);
    }

    void OnGUI()
    {
        var nm = NetworkManager.Singleton;
        if (nm == null) return;

        if (!listo)
        {
            CrearEstilos();
            listo = true;
        }

        float s = Screen.height / AlturaVirtual;
        GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
        float W = Screen.width / s;
        float H = AlturaVirtual;

        if (!nm.IsClient && !nm.IsServer) MenuConexion(nm, W, H);
        else Partida(nm, W, H);
    }

    void MenuConexion(NetworkManager nm, float W, float H)
    {
        var r = new Rect((W - 360f) / 2f, (H - 340f) / 2f, 360f, 340f);
        GUI.Box(r, GUIContent.none, sPanel);

        GUILayout.BeginArea(new Rect(r.x + 28f, r.y + 26f, r.width - 56f, r.height - 52f));
        GUILayout.Label("ZONA DE IMPACTO", sTitulo);
        GUILayout.Label("Billar multijugador · hasta 8 jugadores", sSub);
        GUILayout.Space(18f);
        GUILayout.Label("IP DEL HOST", sSub);
        ip = GUILayout.TextField(ip, sCampo, GUILayout.Height(38f));
        GUILayout.Space(16f);

        var utp = nm.GetComponent<UnityTransport>();

        if (GUILayout.Button("Crear partida", sBotonPrimario, GUILayout.Height(40f)))
        {
            utp.SetConnectionData("127.0.0.1", Puerto, "0.0.0.0");
            nm.ConnectionApprovalCallback = GameManager.Instance.AprobarConexion;
            nm.StartHost();
        }

        GUILayout.Space(8f);

        if (GUILayout.Button("Unirme", sBoton, GUILayout.Height(40f)))
        {
            utp.SetConnectionData(ip, Puerto);
            nm.StartClient();
        }

        GUILayout.EndArea();
    }

    void Partida(NetworkManager nm, float W, float H)
    {
        var gm = GameManager.Instance;
        if (gm == null || !gm.IsSpawned)
        {
            Pastilla(W, "Conectando...", 16f, 220f);
            return;
        }

        var estado = gm.estado.Value;
        bool miTurno = estado == EstadoPartida.EsperandoTiro && gm.turnoClientId.Value == nm.LocalClientId;

        var top = new Rect((W - 640f) / 2f, 16f, 640f, 74f);
        GUI.Box(top, GUIContent.none, sPanel);
        GUI.Label(new Rect(top.x, top.y + 8f, top.width, 18f),
            $"RONDA {Mathf.Max(1, gm.ronda.Value)} / {gm.rondasMaximas}   ·   META {gm.puntosParaGanar} PUNTOS", sSubCentro);
        GUI.Label(new Rect(top.x + 20f, top.y + 28f, top.width - 40f, 38f), gm.mensaje.Value.ToString(), sMensaje);

        Marcador(gm, estado, 16f, 16f);

        if (GUI.Button(new Rect(W - 96f, 16f, 80f, 34f), "Salir", sBoton))
        {
            nm.Shutdown();
            return;
        }

        if (estado == EstadoPartida.FinPartida)
        {
            var c = new Rect((W - 600f) / 2f, H / 2f - 60f, 600f, 120f);
            GUI.Box(c, GUIContent.none, sPanel);
            GUI.Label(new Rect(c.x + 20f, c.y + 14f, c.width - 40f, 60f), gm.mensaje.Value.ToString(), sTituloCentro);
            GUI.Label(new Rect(c.x, c.y + 84f, c.width, 20f),
                nm.IsServer ? "Pulsa «Volver al lobby» para jugar otra vez" : "Esperando al host", sSubCentro);
        }

        float yInferior = H - 70f;

        if (nm.IsServer)
        {
            if (estado == EstadoPartida.Lobby)
            {
                if (bolas.Length >= gm.minJugadores)
                {
                    if (GUI.Button(new Rect((W - 220f) / 2f, yInferior, 220f, 44f), "Iniciar partida", sBotonPrimario))
                        gm.IniciarPartida();
                }
                else
                {
                    Pastilla(W, $"Esperando jugadores  ({bolas.Length}/{gm.minJugadores} mínimo)", yInferior + 4f, 360f);
                }
            }
            else if (estado == EstadoPartida.FinPartida)
            {
                if (GUI.Button(new Rect((W - 220f) / 2f, yInferior, 220f, 44f), "Volver al lobby", sBotonPrimario))
                    gm.VolverALobby();
            }
        }
        else if (estado == EstadoPartida.Lobby)
        {
            Pastilla(W, "Esperando a que el host inicie", yInferior + 4f, 340f);
        }

        if (miTurno)
            Pastilla(W, "TU TURNO  ·  mantén clic izquierdo, apunta y suelta", yInferior + 4f, 480f);
    }

    void Marcador(GameManager gm, EstadoPartida estado, float x, float y)
    {
        int n = 0;
        foreach (var b in bolas) if (b != null) n++;

        var panel = new Rect(x, y, 230f, 44f + n * 32f);
        GUI.Box(panel, GUIContent.none, sPanel);
        GUI.Label(new Rect(x + 18f, y + 10f, 190f, 20f), "MARCADOR", sSub);

        float fy = y + 34f;
        foreach (var b in bolas)
        {
            if (b == null) continue;

            var fila = new Rect(x + 8f, fy, 214f, 30f);
            bool activo = (estado == EstadoPartida.EsperandoTiro || estado == EstadoPartida.BolasEnMovimiento)
                          && gm.turnoClientId.Value == b.OwnerClientId;

            if (activo) GUI.Box(fila, GUIContent.none, sFila);

            int idx = Mathf.Clamp(b.ColorIndex.Value, 0, BallController.Paleta.Length - 1);

            var viejo = GUI.color;
            GUI.color = BallController.Paleta[idx];
            GUI.DrawTexture(new Rect(fila.x + 10f, fila.y + 9f, 12f, 12f), texCirculo);
            GUI.color = viejo;

            string nombre = BallController.NombresColor[idx] + (b.IsOwner ? "  · tú" : "");
            GUI.Label(new Rect(fila.x + 30f, fila.y, 130f, 30f), nombre, sNombre);
            GUI.Label(new Rect(fila.x + fila.width - 64f, fila.y, 54f, 30f), b.Score.Value.ToString(), sPuntos);

            fy += 32f;
        }
    }

    void Pastilla(float W, string texto, float y, float ancho)
    {
        var r = new Rect((W - ancho) / 2f, y, ancho, 36f);
        GUI.Box(r, GUIContent.none, sPanel);
        GUI.Label(r, texto, sHint);
    }

    void CrearEstilos()
    {
        texPanel = Redondeada(new Color(0.06f, 0.07f, 0.09f, 0.80f), 14, 32);
        texBoton = Redondeada(new Color(1f, 1f, 1f, 0.10f), 10, 32);
        texBotonHover = Redondeada(new Color(1f, 1f, 1f, 0.18f), 10, 32);
        texPrimario = Redondeada(new Color(0.94f, 0.94f, 0.94f, 1f), 10, 32);
        texPrimarioHover = Redondeada(Color.white, 10, 32);
        texFila = Redondeada(new Color(1f, 1f, 1f, 0.14f), 8, 32);
        texCirculo = Redondeada(Color.white, 16, 32);

        var blanco = new Color(1f, 1f, 1f, 0.94f);
        var gris = new Color(1f, 1f, 1f, 0.55f);
        var oscuro = new Color(0.07f, 0.08f, 0.10f, 1f);

        sPanel = Caja(texPanel, 14);
        sFila = Caja(texFila, 8);

        sTitulo = Texto(26, blanco, FontStyle.Bold, TextAnchor.MiddleLeft, false);
        sTituloCentro = Texto(24, blanco, FontStyle.Bold, TextAnchor.MiddleCenter, true);
        sSub = Texto(12, gris, FontStyle.Normal, TextAnchor.MiddleLeft, false);
        sSubCentro = Texto(12, gris, FontStyle.Normal, TextAnchor.MiddleCenter, false);
        sMensaje = Texto(16, blanco, FontStyle.Normal, TextAnchor.MiddleCenter, true);
        sNombre = Texto(15, blanco, FontStyle.Normal, TextAnchor.MiddleLeft, false);
        sPuntos = Texto(17, blanco, FontStyle.Bold, TextAnchor.MiddleRight, false);
        sHint = Texto(14, blanco, FontStyle.Normal, TextAnchor.MiddleCenter, false);

        sBoton = Boton(texBoton, texBotonHover, blanco, 10);
        sBotonPrimario = Boton(texPrimario, texPrimarioHover, oscuro, 10);

        sCampo = new GUIStyle(GUI.skin.textField)
        {
            fontSize = 15,
            alignment = TextAnchor.MiddleLeft,
            border = new RectOffset(10, 10, 10, 10),
            padding = new RectOffset(14, 14, 9, 9),
            margin = new RectOffset(0, 0, 0, 0)
        };
        sCampo.normal.background = texBoton;
        sCampo.hover.background = texBoton;
        sCampo.active.background = texBotonHover;
        sCampo.focused.background = texBotonHover;
        sCampo.normal.textColor = blanco;
        sCampo.hover.textColor = blanco;
        sCampo.active.textColor = blanco;
        sCampo.focused.textColor = blanco;
    }

    static GUIStyle Caja(Texture2D tex, int radio)
    {
        var s = new GUIStyle(GUI.skin.box);
        s.normal.background = tex;
        s.hover.background = tex;
        s.active.background = tex;
        s.focused.background = tex;
        s.border = new RectOffset(radio, radio, radio, radio);
        s.padding = new RectOffset(0, 0, 0, 0);
        s.margin = new RectOffset(0, 0, 0, 0);
        return s;
    }

    static GUIStyle Boton(Texture2D normal, Texture2D hover, Color texto, int radio)
    {
        var s = Caja(normal, radio);
        s.hover.background = hover;
        s.active.background = hover;
        s.normal.textColor = texto;
        s.hover.textColor = texto;
        s.active.textColor = texto;
        s.focused.textColor = texto;
        s.alignment = TextAnchor.MiddleCenter;
        s.fontSize = 15;
        return s;
    }

    static GUIStyle Texto(int tamano, Color color, FontStyle estilo, TextAnchor alineacion, bool ajustar)
    {
        var s = new GUIStyle(GUI.skin.label)
        {
            fontSize = tamano,
            fontStyle = estilo,
            alignment = alineacion,
            wordWrap = ajustar
        };
        s.normal.textColor = color;
        return s;
    }

    static Texture2D Redondeada(Color color, int radio, int tamano)
    {
        var t = new Texture2D(tamano, tamano, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.HideAndDontSave
        };

        for (int y = 0; y < tamano; y++)
        {
            for (int x = 0; x < tamano; x++)
            {
                float px = x + 0.5f;
                float py = y + 0.5f;
                float dx = Mathf.Max(Mathf.Max(radio - px, px - (tamano - radio)), 0f);
                float dy = Mathf.Max(Mathf.Max(radio - py, py - (tamano - radio)), 0f);
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01(radio - d + 0.5f);
                t.SetPixel(x, y, new Color(color.r, color.g, color.b, color.a * a));
            }
        }

        t.Apply();
        return t;
    }
}