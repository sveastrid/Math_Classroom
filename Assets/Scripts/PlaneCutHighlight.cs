using UnityEngine;

/// <summary>
/// Publishes the room's cutting planes to the graph shader as global uniforms, once a frame.
///
/// Globals rather than material properties, deliberately: FunctionRenderer.Awake makes a fresh
/// material instance per graph, so per-material properties would mean finding every graph every
/// frame and setting four vectors on each; and every graph in the room should react to every
/// plane in the room, which is genuinely global state. Uniforms declared at file scope in
/// ContourPlanes.hlsl are true globals rather than members of UnityPerMaterial, which is what
/// the SRP Batcher requires.
///
/// Creates itself -- there is no scene edit anywhere in this feature. Same idea as
/// ClassroomAnchor.EnsureInstance() creating "Anchor Manager" at runtime, and for the same reason:
/// re-saving a scene in this project is a risk (CLAUDE.md, Build and test, item 1) and this
/// component has nothing to serialize that a constant cannot carry.
/// </summary>
public class PlaneCutHighlight : MonoBehaviour
{
    public const int MaxPlanes = 4;   // must equal CONTOUR_MAX_PLANES in ContourPlanes.hlsl

    [Tooltip("Full width of the highlight band, world metres.")]
    public float bandWidth = 0.008f;

    [Tooltip("Used raw as a linear colour -- the project renders in Linear space and " +
             "Shader.SetGlobalColor does no conversion. With HDR off it clips at 1, so a " +
             "saturated white or yellow reads better than a dim one.")]
    public Color bandColor = Color.white;

    [Tooltip("On: only where the visible quad crosses the surface. Off: the whole level set.")]
    public bool clampToQuad = true;

    static readonly int EqId    = Shader.PropertyToID("_ContourPlaneEq");
    static readonly int OId     = Shader.PropertyToID("_ContourPlaneO");
    static readonly int UId     = Shader.PropertyToID("_ContourPlaneU");
    static readonly int VId     = Shader.PropertyToID("_ContourPlaneV");
    static readonly int CountId = Shader.PropertyToID("_ContourPlaneCount");
    static readonly int WidthId = Shader.PropertyToID("_ContourBandWidth");
    static readonly int ClampId = Shader.PropertyToID("_ContourClampToQuad");
    static readonly int ColorId = Shader.PropertyToID("_ContourBandColor");

    readonly Vector4[] eq = new Vector4[MaxPlanes];
    readonly Vector4[] o  = new Vector4[MaxPlanes];
    readonly Vector4[] u  = new Vector4[MaxPlanes];
    readonly Vector4[] v  = new Vector4[MaxPlanes];

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        if (FindFirstObjectByType<PlaneCutHighlight>(FindObjectsInactive.Include) != null) return;
        GameObject go = new GameObject("Plane Cut Highlight");
        go.AddComponent<PlaneCutHighlight>();
        // Runs once, in OpeningScene. Survive the load into SecondScene the way the
        // NetworkManager does (PersistentObject); in the lobby there are no planes and it
        // publishes a count of 0 every frame, which is what the shader already assumes.
        DontDestroyOnLoad(go);
    }

    // LateUpdate, so hands and grabbers have already moved this frame. XR poses are refreshed
    // again in onBeforeRender, so a plane held in a moving hand is up to one frame stale -- about
    // 11 ms of lag on a band that is 8 mm wide, which nobody can see.
    void LateUpdate()
    {
        int n = 0;

        for (int i = 0; i < CuttingPlane.Active.Count && n < MaxPlanes; i++)
        {
            CuttingPlane p = CuttingPlane.Active[i];
            if (p == null || p.IsMyOwnNetworkTwin()) continue;

            Transform t = p.transform;

            // TransformVector, not lossyScale: it applies the full local-to-world linear part, so
            // this stays exact under the rotation the two-handed resize and a grab both apply.
            Vector3 U = t.TransformVector(new Vector3(CuttingPlane.MeshHalfExtent, 0f, 0f));
            Vector3 V = t.TransformVector(new Vector3(0f, 0f, CuttingPlane.MeshHalfExtent));

            // Cross(V, U) rather than t.up: under a non-uniform scale the transformed local up is
            // not necessarily perpendicular to the transformed quad. The sign does not matter --
            // the shader takes abs(d).
            Vector3 nrm = Vector3.Cross(V, U);
            if (nrm.sqrMagnitude < 1e-12f) continue;   // scaled flat: there is no plane left
            nrm.Normalize();

            eq[n] = new Vector4(nrm.x, nrm.y, nrm.z, -Vector3.Dot(nrm, t.position));
            o[n]  = t.position;
            u[n]  = U;
            v[n]  = V;
            n++;
        }

        for (int i = n; i < MaxPlanes; i++)
        {
            eq[i] = Vector4.zero; o[i] = Vector4.zero; u[i] = Vector4.zero; v[i] = Vector4.zero;
        }

        // Always the full-length array: Unity fixes a global array's size at the first assignment,
        // and a later, shorter one does not resize it -- it leaves stale values in the tail.
        Shader.SetGlobalVectorArray(EqId, eq);
        Shader.SetGlobalVectorArray(OId, o);
        Shader.SetGlobalVectorArray(UId, u);
        Shader.SetGlobalVectorArray(VId, v);
        Shader.SetGlobalFloat(CountId, n);
        Shader.SetGlobalFloat(WidthId, bandWidth);
        Shader.SetGlobalFloat(ClampId, clampToQuad ? 1f : 0f);
        Shader.SetGlobalColor(ColorId, bandColor);
    }
}
