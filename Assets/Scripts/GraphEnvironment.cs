using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Gives the graph surface something to reflect and something to reflect it towards.
///
/// The surface material is already as smooth as the drawn tubes (_Smoothness 0.65, now 0.8), but
/// two things a tube has and a gently curved surface does not are (a) an environment in the
/// specular term and (b) a light that moves with the viewer. SecondScene has neither: its
/// reflection source is Custom with nothing assigned, so unity_SpecCube0 is black, and its only
/// light is one directional at a fixed world angle with shadows off.
///
/// This provisions both AT RUNTIME rather than in the scene, deliberately. materialUpdate.md
/// specifies these as scene edits (§3.4, §3.5), but re-saving a scene in this project strips the
/// MR components off XRRig if scripts were unloadable when it was opened (CLAUDE.md, Build and
/// test, item 1), and neither of these has anything to serialize that a constant cannot carry.
/// PassthroughController provisions OVRManager and the passthrough layer the same way and for the
/// same reason. RenderSettings are per-scene, so everything here is re-applied on every load.
///
/// PASSTHROUGH-SAFE, and that is not obvious. The background comes from the camera's clear flags,
/// which PassthroughController sets to SolidColor (0,0,0,0), plus a null RenderSettings.skybox.
/// RenderSettings.customReflectionTexture is a different field: it feeds unity_SpecCube0 and is
/// never drawn to the screen. Setting the reflection SOURCE to Skybox instead would not work --
/// the skybox is nulled the moment passthrough comes up.
/// </summary>
public class GraphEnvironment : MonoBehaviour
{
    // Not one of the names CLAUDE.md lists as resolved by GameObject.Find, and it is parented to
    // Main Camera rather than sitting at the root, so it cannot collide with one either.
    public const string HeadLightName = "Head Light";

    [Header("Reflection environment (§3.4)")]
    [Tooltip("Face size of the generated cubemap. 64 is plenty -- it is never drawn, only " +
             "reflected, and at _Smoothness 0.8 the surface samples a low mip anyway.")]
    public int cubemapSize = 64;

    public Color skyColor     = Color.black;
    public Color horizonColor = Color.black;
    public Color groundColor  = Color.black;

    [Tooltip("A bright soft blob in the environment, so a highlight travels across the surface " +
             "as the student walks. Aimed to agree with SecondScene's directional light, whose " +
             "euler (50, -30, 0) puts it up, +x and -z of the room.")]
    public Color keyColor = Color.white;
    [Range(0f, 1f)] public float keyStrength = 0.9f;
    public float reflectionIntensity = 1f;

    [Header("Directional light boost")]
    [Tooltip("Overrides the scene's directional light intensity. Raised to compensate for " +
             "the black cubemap background — without the old grey environment reflection, " +
             "the surface needs more direct light to stay visible at distance.")]
    public float directionalIntensity = 1.5f;

    [Header("Head light (§3.5)")]
    [Tooltip("Point, not directional: a second directional light competes for URP's main-light " +
             "slot. Above the head, so the highlight sits above the facing-you point and sweeps " +
             "as you move rather than sitting dead centre.")]
    public float headLightHeight = 0.4f;
    public float headLightRange = 8f;          // covers a classroom; a graph spawns 1 m away
    public float headLightIntensity = 0.7f;    // tune against passthrough, not the Editor's grey
    public Color headLightColor = Color.white;

    [Header("Editor convenience")]
    [Tooltip("Tick in Play mode to rebuild the cubemap after changing the colours above. " +
             "Nothing sets this at runtime.")]
    public bool rebuildEnvironment;

    static readonly Vector3 KeyDirection = new Vector3(0.32f, 0.77f, -0.56f);

    Cubemap environment;
    Light headLight;
    Light directionalLight;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        if (FindFirstObjectByType<GraphEnvironment>(FindObjectsInactive.Include) != null) return;
        GameObject go = new GameObject("Graph Environment");
        go.AddComponent<GraphEnvironment>();
        DontDestroyOnLoad(go);
    }

    void OnEnable()
    {
        SceneManager.sceneLoaded += OnSceneLoaded;
        ApplyRenderSettings();
    }

    void OnDisable()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        // RenderSettings are per-scene and the old head light went down with the old camera.
        headLight = null;
        directionalLight = null;
        ApplyRenderSettings();
    }

    void Update()
    {
        // Camera.main is not guaranteed to resolve on the frame the scene loads, and Unity caches
        // the lookup, so retrying until it lands costs nothing. A destroyed light compares equal
        // to null too, so this also covers a scene going away underneath us.
        if (headLight == null)
            TryAttachHeadLight();

        if (directionalLight == null)
            TryFindDirectionalLight();

        // Comparisons each frame so the fields above can be dragged in Play mode. They have to
        // be: URP's point-light falloff is inverse-square, so the effective brightness at half a
        // metre is four times what it is at the metre a graph spawns at, and the only way to judge
        // that is to look at it.
        if (headLight != null)
        {
            if (!Mathf.Approximately(headLight.intensity, headLightIntensity)) headLight.intensity = headLightIntensity;
            if (!Mathf.Approximately(headLight.range, headLightRange)) headLight.range = headLightRange;
            if (headLight.color != headLightColor) headLight.color = headLightColor;

            Vector3 local = new Vector3(0f, headLightHeight, 0f);
            if (headLight.transform.localPosition != local) headLight.transform.localPosition = local;
        }

        if (directionalLight != null &&
            !Mathf.Approximately(directionalLight.intensity, directionalIntensity))
            directionalLight.intensity = directionalIntensity;

        // The reflection fields are read once, by BuildEnvironmentCubemap behind a null check, so
        // unlike the four above them dragging them in Play mode does nothing on its own. These two
        // make the environment side tunable the same way the light already is: reflectionIntensity
        // is a plain push, and the tick box throws the cubemap away so ApplyRenderSettings builds a
        // new one. Nothing sets rebuildEnvironment at runtime, so this is inert on device.
        if (!Mathf.Approximately(RenderSettings.reflectionIntensity, reflectionIntensity))
            RenderSettings.reflectionIntensity = reflectionIntensity;

        if (rebuildEnvironment)
        {
            rebuildEnvironment = false;
            if (environment != null) Destroy(environment);   // or it leaks one cubemap per tick
            environment = null;
            ApplyRenderSettings();
        }
    }

    void ApplyRenderSettings()
    {
        if (environment == null) environment = BuildEnvironmentCubemap();

        RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
        RenderSettings.customReflectionTexture = environment;
        RenderSettings.reflectionIntensity = reflectionIntensity;
    }

    void TryAttachHeadLight()
    {
        Camera cam = Camera.main;
        if (cam == null) return;

        Transform existing = cam.transform.Find(HeadLightName);
        GameObject go;
        if (existing != null)
        {
            go = existing.gameObject;
        }
        else
        {
            go = new GameObject(HeadLightName);
            go.transform.SetParent(cam.transform, false);
        }

        go.transform.localPosition = new Vector3(0f, headLightHeight, 0f);
        go.transform.localRotation = Quaternion.identity;

        Light light = go.GetComponent<Light>();
        if (light == null) light = go.AddComponent<Light>();

        light.type = LightType.Point;
        light.range = headLightRange;
        light.intensity = headLightIntensity;
        light.color = headLightColor;
        // The existing directional has shadows off too; URP would spend a shadow map per
        // additional light and shadows are not what this light is for.
        light.shadows = LightShadows.None;
        light.cullingMask = ~0;

        headLight = light;
    }

    void TryFindDirectionalLight()
    {
        foreach (var light in FindObjectsByType<Light>(FindObjectsSortMode.None))
        {
            if (light.type == LightType.Directional)
            {
                directionalLight = light;
                directionalLight.intensity = directionalIntensity;
                return;
            }
        }
    }

    /// <summary>
    /// A sky/horizon/ground gradient with one soft key blob, as a small cubemap. It does not have
    /// to look like the room -- what it buys is the thing that actually sells "shiny" in stereo:
    /// a highlight that moves as the student walks, consistently in both eyes, because it is a
    /// reflection of a fixed environment rather than a shading term.
    ///
    /// Everything stays inside 0..1 on purpose. HDR is off and must stay off (CLAUDE.md lists
    /// m_SupportsHDR: 0 among the settings that silently destroy the alpha channel the passthrough
    /// compositor needs), so there is no headroom above white to spend.
    /// </summary>
    Cubemap BuildEnvironmentCubemap()
    {
        int size = Mathf.Max(4, cubemapSize);
        Cubemap cube = new Cubemap(size, TextureFormat.RGBA32, true);
        cube.name = "Graph Environment";
        cube.filterMode = FilterMode.Trilinear;
        cube.wrapMode = TextureWrapMode.Clamp;

        Vector3 key = KeyDirection.normalized;
        Color[] pixels = new Color[size * size];

        for (int face = 0; face < 6; face++)
        {
            for (int row = 0; row < size; row++)
            {
                // Cubemap.SetPixels takes the face image top row first, left to right -- the
                // opposite of Texture2D.SetPixels. OVRCubemapCapture.RenderIntoCubemap flips a
                // rendered face vertically for exactly this reason.
                float v = 1f - 2f * (row + 0.5f) / size;

                for (int col = 0; col < size; col++)
                {
                    float u = 2f * (col + 0.5f) / size - 1f;
                    pixels[row * size + col] = Sample(FaceDirection(face, u, v).normalized, key);
                }
            }
            cube.SetPixels(pixels, (CubemapFace)face);
        }

        cube.SmoothEdges();
        cube.Apply();
        return cube;
    }

    Color Sample(Vector3 dir, Vector3 key)
    {
        float elevation = dir.y;
        Color c = elevation >= 0f
            ? Color.Lerp(horizonColor, skyColor, Mathf.Pow(elevation, 0.55f))
            : Color.Lerp(horizonColor, groundColor, Mathf.Pow(-elevation, 0.9f));

        float blob = Mathf.Pow(Mathf.Max(0f, Vector3.Dot(dir, key)), 16f) * keyStrength;

        return new Color(
            Mathf.Clamp01(c.r + keyColor.r * blob),
            Mathf.Clamp01(c.g + keyColor.g * blob),
            Mathf.Clamp01(c.b + keyColor.b * blob),
            1f);
    }

    /// <summary>
    /// Standard cube face parameterisation: u runs left to right and v runs bottom to top of the
    /// stored face image, both in -1..1. CubemapFace is PositiveX, NegativeX, PositiveY,
    /// NegativeY, PositiveZ, NegativeZ in that order.
    /// </summary>
    static Vector3 FaceDirection(int face, float u, float v)
    {
        switch (face)
        {
            case 0: return new Vector3(1f, v, -u);    // +X
            case 1: return new Vector3(-1f, v, u);    // -X
            case 2: return new Vector3(u, 1f, -v);    // +Y
            case 3: return new Vector3(u, -1f, v);    // -Y
            case 4: return new Vector3(u, v, 1f);     // +Z
            default: return new Vector3(-u, v, -1f);  // -Z
        }
    }
}
