using System.Collections;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

[RequireComponent(typeof(BallController))]
public class ShotInput : MonoBehaviour
{
    [Header("Apuntado")]
    public float distanciaMaxima = 4f;
    public float distanciaMinima = 0.3f;
    public bool mostrarLineaGuia = true;

    [Header("Taco")]
    public float longitudTaco = 5f;
    public float separacionBola = 0.05f;
    public float retrocesoMaximo = 1.6f;
    public float inclinacionGrados = 10f;
    public float duracionGolpe = 0.1f;
    public float pausaTrasGolpe = 0.3f;

    BallController bola;
    LineRenderer linea;
    Camera cam;
    Transform taco;
    float radioBola = 0.3f;
    bool apuntando;
    bool golpeando;

    void Awake()
    {
        bola = GetComponent<BallController>();

        var sc = GetComponent<SphereCollider>();
        if (sc != null) radioBola = sc.radius * transform.lossyScale.x;

        linea = gameObject.AddComponent<LineRenderer>();
        linea.material = new Material(Shader.Find("Sprites/Default"));
        linea.useWorldSpace = true;
        linea.positionCount = 2;
        linea.startWidth = 0.06f;
        linea.endWidth = 0.02f;
        linea.startColor = new Color(1f, 1f, 1f, 0.8f);
        linea.endColor = new Color(1f, 1f, 1f, 0.15f);
        linea.enabled = false;
    }

    void OnDestroy()
    {
        if (taco != null) Destroy(taco.gameObject);
    }

    void Update()
    {
        if (!bola.IsSpawned || !bola.IsOwner) return;
        if (golpeando) return;

        var gm = GameManager.Instance;
        bool miTurno = gm != null
                       && gm.estado.Value == EstadoPartida.EsperandoTiro
                       && gm.turnoClientId.Value == bola.OwnerClientId;

        if (!miTurno) { Cancelar(); return; }

        if (cam == null) cam = Camera.main;
        if (cam == null) return;

        if (!apuntando && BotonPresionado())
        {
            apuntando = true;
            if (taco == null) CrearTaco();
        }
        if (!apuntando) return;

        if (CancelarPresionado()) { Cancelar(); return; }

        var plano = new Plane(Vector3.up, transform.position);
        Ray rayo = cam.ScreenPointToRay(PosicionMouse());
        if (!plano.Raycast(rayo, out float t)) return;

        Vector3 dir = rayo.GetPoint(t) - transform.position;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f) return;

        float dist = Mathf.Min(dir.magnitude, distanciaMaxima);
        Vector3 dirN = dir.normalized;
        float pot = dist / distanciaMaxima;

        taco.gameObject.SetActive(true);
        PosicionarTaco(dirN, pot * retrocesoMaximo);

        if (mostrarLineaGuia)
        {
            linea.enabled = true;
            linea.SetPosition(0, transform.position + dirN * radioBola);
            linea.SetPosition(1, transform.position + dirN * (radioBola + dist));
        }

        if (BotonSoltado())
        {
            if (dist >= distanciaMinima) StartCoroutine(Golpear(dirN, pot, pot * retrocesoMaximo));
            else Cancelar();
        }
    }

    IEnumerator Golpear(Vector3 dirN, float pot, float retrocesoInicial)
    {
        golpeando = true;
        apuntando = false;
        linea.enabled = false;

        float t = 0f;
        while (t < duracionGolpe)
        {
            t += Time.deltaTime;
            float k = Mathf.Clamp01(t / duracionGolpe);
            k *= k;
            PosicionarTaco(dirN, Mathf.Lerp(retrocesoInicial, 0f, k));
            yield return null;
        }

        PosicionarTaco(dirN, 0f);
        bola.DispararServerRpc(dirN, pot);

        yield return new WaitForSeconds(pausaTrasGolpe);

        taco.gameObject.SetActive(false);
        golpeando = false;
    }

    void PosicionarTaco(Vector3 dirN, float retroceso)
    {
        float a = inclinacionGrados * Mathf.Deg2Rad;
        Vector3 adelante = (dirN * Mathf.Cos(a) + Vector3.down * Mathf.Sin(a)).normalized;

        float distanciaCentro = radioBola + separacionBola + retroceso;
        taco.position = transform.position - adelante * distanciaCentro;
        taco.rotation = Quaternion.LookRotation(adelante);
    }

    void Cancelar()
    {
        apuntando = false;
        if (linea != null) linea.enabled = false;
        if (taco != null) taco.gameObject.SetActive(false);
    }

    void CrearTaco()
    {
        taco = new GameObject("TacoLocal").transform;

        float largoEje = longitudTaco * 0.55f;
        CrearSegmento("Punta", 0f, 0.06f, 0.06f, new Color(0.2f, 0.5f, 0.9f));
        CrearSegmento("Casquillo", 0.06f, 0.14f, 0.06f, Color.white);
        CrearSegmento("Eje", 0.2f, largoEje, 0.07f, new Color(0.85f, 0.70f, 0.45f));
        CrearSegmento("Mango", 0.2f + largoEje, longitudTaco - 0.2f - largoEje, 0.14f, new Color(0.25f, 0.12f, 0.05f));

        taco.gameObject.SetActive(false);
    }

    void CrearSegmento(string nombre, float inicio, float largo, float diametro, Color color)
    {
        var g = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        g.name = nombre;
        Destroy(g.GetComponent<Collider>());

        g.transform.SetParent(taco, false);
        g.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        g.transform.localPosition = new Vector3(0f, 0f, -(inicio + largo * 0.5f));
        g.transform.localScale = new Vector3(diametro, largo * 0.5f, diametro);

        g.GetComponent<Renderer>().material.color = color;
    }

    static Vector2 PosicionMouse()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null ? Mouse.current.position.ReadValue() : Vector2.zero;
#else
        return Input.mousePosition;
#endif
    }

    static bool BotonPresionado()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame;
#else
        return Input.GetMouseButtonDown(0);
#endif
    }

    static bool BotonSoltado()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null && Mouse.current.leftButton.wasReleasedThisFrame;
#else
        return Input.GetMouseButtonUp(0);
#endif
    }

    static bool CancelarPresionado()
    {
#if ENABLE_INPUT_SYSTEM
        return (Mouse.current != null && Mouse.current.rightButton.wasPressedThisFrame)
               || (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame);
#else
        return Input.GetMouseButtonDown(1) || Input.GetKeyDown(KeyCode.Escape);
#endif
    }
}