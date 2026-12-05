using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

[RequireComponent(typeof(Collider))]
public class ScoreZone : MonoBehaviour
{
    public static readonly List<ScoreZone> Todas = new List<ScoreZone>();

    public int puntos = 1;
    public string nombreZona = "Verde";

    readonly HashSet<BallController> tocando = new HashSet<BallController>();
    readonly HashSet<BallController> yaPuntuaron = new HashSet<BallController>();
    Collider col;

    void Awake()
    {
        col = GetComponent<Collider>();
        col.isTrigger = true;
    }

    void OnEnable() { Todas.Add(this); }
    void OnDisable() { Todas.Remove(this); }

    void OnTriggerEnter(Collider other)
    {
        var bola = other.GetComponentInParent<BallController>();
        if (bola != null) tocando.Add(bola);
    }

    void OnTriggerExit(Collider other)
    {
        var bola = other.GetComponentInParent<BallController>();
        if (bola == null) return;
        tocando.Remove(bola);
        yaPuntuaron.Remove(bola);
    }

    public void EvaluarReposo()
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer) return;

        tocando.RemoveWhere(b => b == null);
        yaPuntuaron.RemoveWhere(b => b == null);

        foreach (var bola in tocando)
        {
            if (yaPuntuaron.Contains(bola)) continue;
            if (!bola.EstaQuieta) continue;
            if (!CentroDentro(bola)) continue;

            yaPuntuaron.Add(bola);
            GameManager.Instance.SumarPuntos(bola, puntos, nombreZona);
        }
    }

    bool CentroDentro(BallController bola)
    {
        Vector3 c = bola.transform.position;
        c.y = col.bounds.center.y;
        Vector3 p = col.ClosestPoint(c);
        return (p - c).sqrMagnitude < 0.0001f;
    }

    void Limpiar()
    {
        tocando.Clear();
        yaPuntuaron.Clear();
    }

    public static void LimpiarTodas()
    {
        foreach (var z in Todas) z.Limpiar();
    }
}