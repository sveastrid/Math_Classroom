# Make the graph surface read as a surface, and light up where a plane cuts it

**Goal:** two changes to how `z = f(x,y)` surfaces are shaded.

1. **The surface should be shiny**, the way the drawn tubes are shiny, so that the relief of the
   function — ridges, saddles, the fold of a wave — reads at a glance instead of being carried
   entirely by the height gradient's colour.
2. **Where a `Plane` object passes through the surface, the intersection curve should light up.**
   For a horizontal plane that curve is a level set, which is the same information a contour map
   carries, so the two halves of this document end up sharing one piece of shader plumbing.

**Audience:** the developer doing the work. Every file, line number and serialized value below was
read out of the working tree on **2026-08-15** (branch `mr-passthrough`, commit `1ba4249`). Where a
number is quoted, it is the number in the file right now.

**Prerequisites:** the *Mixed reality*, *Graphing* and *Dual-copy drawing replication* sections of
`CLAUDE.md`. You need to know that the app renders on a transparent background with the Meta runtime
compositing passthrough underneath, that HDR is off and must stay off, and that every drawing exists
twice — a local copy and a networked twin.

**Size:** §3 is a material edit, two lighting values and (optionally) three nodes in the shader
graph. §4 is one new 40-line `.hlsl`, two new small C# files, one Custom Function node, and a
component added to two prefab roots. **No RPC signature changes and no new networked state** — §4.2
explains why the plane's pose is already replicated and the highlight is a pure rendering decision
each client makes for itself.

**Status:** **applied on 2026-08-15**, all of §3 and §4, plus §1.4's optional hoist. `Assembly-CSharp`
compiles clean (0 errors, the same baseline `CS0618` warnings as before). **§6's test plan has not
been run — not in the Editor, not on a headset.** Nothing here has been seen working.

Three deliberate deviations from the document, all recorded in the code:

1. **§4.6 step 5's `Multiply` node does not exist.** `ContourPlanes.hlsl` gained a fourth output,
   `BandEmission = BandColor * Band`, which goes straight into `SurfaceDescription.Emission`. Same
   result, one fewer node, and one fewer node type to hand-write into the `.shadergraph`.
2. **§3.4 and §3.5 are provisioned at runtime, not serialized into the scene.** They live in
   `Assets/Scripts/GraphEnvironment.cs`, which self-creates the way `PlaneCutHighlight` does. The
   reflection cubemap is generated procedurally rather than being an asset, and the `Head Light` is
   parented to `Main Camera` on every scene load. This is §5.6's own warning taken seriously: the
   Editor was never opened for this work, so `SecondScene` was never re-saved. **Neither is visible
   in the Editor outside Play mode.** §3.2 *is* a scene edit — a three-value change to
   `RenderSettings`, which needs no fileID allocation and no Unity re-save.
3. **§3.3's note about the graph's own `_Smoothness` default was taken as "don't".** The
   `.shadergraph` still defaults to 0.65; `Gradient1.mat` overrides it to 0.8, and it is the only
   material this graph has.

The `.shadergraph` was edited as text after all, against §1.1's advice, because there was no Editor
to open it in. The result was validated structurally: 141 objects all parse as JSON, every `m_Id`
resolves, no object is orphaned, every edge endpoint names a slot that exists on its node with the
right direction, and no input slot has two edges. That proves the file is well formed; it does not
prove ShaderGraph will import it. **Open the graph in the Editor before trusting anything below.**

---

## 0. The answer in one line, twice

**Shine.** The graph material is *already* exactly as shiny as the lines. Same shader family, same
`_Smoothness: 0.65`, same `_Metallic: 0`:

| material | used by | shader | `_Smoothness` | `_Metallic` |
| --- | --- | --- | --- | --- |
| `Assets/Materials/Gradient1.mat` | `Graph.prefab`, `Network Graph.prefab` | `GradientShaderGraph` (URP Lit graph) | **0.65** (line 111) | 0 (line 105) |
| `red/orange/yellow/green/blue/purple/white.mat` | `Line.prefab`'s `LineControl.materials` | URP/Lit | **0.65** | 0 |
| `Assets/Materials/Pipe.mat` | `Line.prefab`'s `MeshRenderer` slot | URP/Lit | **0.65** | 0 |

There is no shininess dial that is turned down. What a tube has and a function surface does not is:

* **a normal that sweeps through 360°**, so from any viewpoint *some* band of the tube is at the
  exact angle that reflects the one directional light into your eye — the surface's normals turn
  slowly, so the same specular lobe is smeared over half a square metre instead of concentrated
  into a streak;
* **headroom.** The gradient's colours peak at `1.0` in their dominant channel (`_TopColor` is
  `(1, 0.30, 0.22)`), the scene's ambient is a **flat** `(0.58, 0.68, 0.88)` at intensity 1, and
  **HDR is off** (`URP-HighFidelity.asset`, `m_SupportsHDR: 0`). Over most of the lit surface the
  red channel is already clipped before the specular arrives, so the highlight reads as a wash-out
  rather than a glint;
* **something to reflect.** `SecondScene`'s `m_SkyboxMaterial` is `{fileID: 0}` and
  `m_DefaultReflectionMode: 1` (Custom) with `m_CustomReflection: {fileID: 0}` — no cubemap. The
  environment half of the specular term is *black*. The only specular in the room comes from one
  directional light with shadows off.

So §3 is not "raise smoothness". It is: give the surface headroom, give it something to reflect,
and give the diffuse term a reason to vary with slope.

**Intersection.** The curve where a plane meets the surface is `dot(float4(positionWS, 1), planeEq)
== 0`. One dot product per fragment, evaluated on the surface that is already being drawn. Nothing
new has to be networked, because the plane's transform is already replicated and every client can
compute the same curve from what it already has.

---

## 1. What the graph material actually is today

### 1.1 The shader

`Assets/Materials/GradientShaderGraph.shadergraph`, 3968 lines of JSON. **Do not hand-edit it** —
it is a flat list of objects cross-referenced by GUID and a text edit will corrupt the graph with
no error until you open it. Open it in the Editor.

Target settings (line 3870–3888):

| field | value | means |
| --- | --- | --- |
| `m_ActiveSubTarget` | `UniversalLitSubTarget` (line 2617) | URP **Lit**, so it has real specular |
| `m_WorkflowMode` | `1` | Metallic |
| `m_NormalDropOffSpace` | `0` | Tangent |
| `m_SurfaceType` | `0` | Opaque |
| `m_RenderFace` | `0` | **Both** — the surface is double-sided |
| `m_AllowMaterialOverride` | **`false`** | see §1.3 |
| `m_CastShadows` / `m_ReceiveShadows` | `true` / `true` | but the one light has shadows off |
| `m_GraphPrecision` | `1` | Single — matters for the Custom Function suffix in §4.5 |

The graph itself is a three-stop vertical gradient and nothing else:

```
Position (Object) ─ Split.G ─┬─ Smoothstep(TopHeight, (Bottom+Top)/2) ── T ─ Lerp(TopColor, MidColor) ─┐
                             │                                                                          ├─ Lerp ─→ BaseColor
                             ├─ Smoothstep((Bottom+Top)/2, BottomHeight) ─ T ─ Lerp(MidColor, BottomColor) ┘
                             └─ Smoothstep(TopHeight, BottomHeight) ────────── T (outer Lerp)

Property _Smoothness (0.65) ──────────────────────────────────────────────────→ Smoothness
Property _Metallic   (0.0)  ──────────────────────────────────────────────────→ Metallic
```

**All three `Position` nodes are Object space** (`m_Space: 0`). That is correct — `_TopHeight` and
`_BottomHeight` are written by `FunctionRenderer` in the mesh's own units (±0.6, or ±0.75 in big
mode), so the gradient does not slide when the graph is moved or the whole `Drawings` tree is
resized. **§4 needs a *World* space Position node; do not repurpose one of these three.**

Everything else on the master node is unconnected and sitting on its default:

| block | state | default |
| --- | --- | --- |
| `SurfaceDescription.NormalTS` | unconnected | resolves to the geometric normal (see §1.4) |
| `SurfaceDescription.Emission` | **unconnected** | `(0,0,0)` — §3.5 and §4.6 both want this |
| `SurfaceDescription.Occlusion` | unconnected | `1` |
| `SurfaceDescription.Alpha` | unconnected | `0.9`, ignored because the surface is opaque |

The four exposed properties are `_TopColor`, `_MidColor`, `_BottomColor`, `_TopHeight`,
`_BottomHeight`, `_Smoothness`, `_Metallic`. Nothing else.

### 1.2 The material

`Assets/Materials/Gradient1.mat` — referenced by **both** `Graph.prefab` (line 66) and
`Network Graph.prefab` (line 67), so one edit to the asset covers the local copy and the networked
twin. There is no second graph material to keep in step.

```
line 105   _Metallic: 0
line 111   _Smoothness: 0.65
line 122   _BottomColor: {r: 0.2145959, g: 0.37400275, b: 0.8301887, a: 0}
line 125   _MidColor:    {r: 0.393707,  g: 1,          b: 0.2584905, a: 0}
line 127   _TopColor:    {r: 1,         g: 0.30090562, b: 0.22075468, a: 0}
```

The `a: 0` on all three is harmless today — the surface is opaque and the `Alpha` block is
unconnected — but it is a trap if anyone ever flips this graph to transparent.

`FunctionRenderer.Awake()` (line 32) does `material = new Material(material)`, so **every graph gets
its own instance**. That is why the per-graph `SetFloat("_TopHeight", …)` calls do not leak between
graphs, and it is also why editing the asset while the Editor is in Play mode will not retro-apply
to graphs that already exist.

### 1.3 Half the material file is dead weight — do not tune it

`m_AllowMaterialOverride: false` on the graph's target means the generated shader **does not declare**
`_Cull`, `_Surface`, `_SpecularHighlights`, `_EnvironmentReflections`, `_GlossyReflections`,
`_Glossiness`, `_GlossMapScale`, `_WorkflowMode`, `_ZWrite`, `_SrcBlend`, `_ReceiveShadows` or any of
the other twenty-odd URP/Lit floats still serialized in `Gradient1.mat` at lines 86–119. They are
left over from when this material pointed at URP/Lit; Unity keeps unknown properties on a material
in case the shader changes back. **Nothing reads them.**

Concretely: `_SpecularHighlights: 1` and `_EnvironmentReflections: 1` at lines 113 and 100 are not
why the surface has specular, `_GlossyReflections: 0` at line 103 is not why it has no reflections,
and `_Cull: 2` at line 94 is not culling anything — the render face comes from `m_RenderFace: 0` in
the graph. If you spend an afternoon toggling these you will see no change at all.

The two floats that *are* live are `_Smoothness` and `_Metallic`, because those two exist as graph
properties wired into the master node.

### 1.4 The mesh

`FunctionRenderer.GenerateGraph()` writes a 101×101 vertex grid (`numPoints = 100`) with shared
indices and calls `mesh.RecalculateNormals()` at line 210. Shared indices means the normals come out
smooth, which is what you want. But note what is **not** there:

* **no tangents** (`RecalculateTangents()` is never called) and **no UVs**. Anything tangent-space
  (a normal map, a detail map) or texture-space is off the table until someone adds them. The
  unconnected `NormalTS` block is fine *because* it is unconnected: ShaderGraph substitutes the
  geometric normal for an unconnected space slot rather than the literal `(0,0,0)` you see in the
  JSON, so the missing tangents never enter the maths. Plug anything into `NormalTS` and they do.
* Everything in §3 and §4 below is position- and normal-based for exactly this reason.

While you are in this file: lines 151–152, 159–160 and 173–174 call
`GetComponent<MeshRenderer>().material.SetFloat(…)` **from inside the `for (int i = 0; i <
vertexCount; i++)` loop** at line 133. That is 10,201 `GetComponent` calls and 20,402 `SetFloat`
calls per graph, all writing the same two values. Hoisting them above the loop is a two-line change
and is not required by anything below, but it is in the file you are about to open.

### 1.5 The scene it is lit by

`Assets/Scenes/SecondScene.unity`:

| line | setting | value | consequence |
| --- | --- | --- | --- |
| 27 | `m_AmbientMode` | `3` = **Flat** | every fragment gets the *same* ambient regardless of which way it faces |
| 23 | `m_AmbientSkyColor` | `(0.583, 0.681, 0.877)` | and that constant is large |
| 26 | `m_AmbientIntensity` | `1` | |
| 29 | `m_SkyboxMaterial` | none | and `PassthroughController.SetPassthrough` nulls it at runtime anyway (line 97) |
| 35 / 39 | `m_DefaultReflectionMode` / `m_CustomReflection` | `1` (Custom) / **none** | `unity_SpecCube0` is black |
| 415–512 | the only `Light` in the scene | Directional, intensity 1, **shadows off** (`m_Shadows.m_Type: 0`), euler `(50, -30, 0)` | one specular source, fixed in world space |
| — | reflection probes | **none** | |

`Assets/Settings/URP-HighFidelity.asset` (the active quality level): `m_SupportsHDR: 0`,
`m_MSAA: 2`, `m_AdditionalLightsRenderingMode: 1` (per-pixel), `m_AdditionalLightsPerObjectLimit: 8`,
`m_UseSRPBatcher: 1`, `m_ColorGradingMode: 0` (LDR).

Flat ambient is the single most relief-destroying setting in that list: it adds the same
`albedo × 0.58…0.88` to a slope facing the ceiling and a slope facing the floor. Combined with a
clipping dominant channel it means a large part of the surface is rendering at a constant colour
that varies only with the height gradient — which is exactly what the surface looks like.

---

## 2. Why "just raise the smoothness" is not the fix

URP's specular lobe gets **narrower and brighter** as smoothness rises — peak intensity scales
roughly as `1 / roughness²`. On a tube that is a win: the tube's normal passes through every angle
along its circumference, so a narrower lobe just means a thinner, brighter streak, and the streak is
always somewhere on the tube.

On a gently curved surface, a narrower lobe means the region where the half-vector lines up gets
*smaller*, and with one fixed directional light it may not land on the visible part of the surface
at all. You can push `_Smoothness` to 0.95 and end up with less visible shine than you started with,
plus specular aliasing against MSAA 2×.

Raise it — §3.3 does, to 0.8 — but raise it **after** §3.1 and §3.2, or you will be tuning a
highlight that has nowhere to be seen.

---

## 3. Part 1 — shine

Ordered by cost and by blast radius. §3.1 and §3.2 are one-file edits with no scene involvement.
§3.4 and §3.5 are scene edits — read the warning at the top of §3.4 before you open a scene.

### 3.1 Give the specular somewhere to go — dim the gradient (material only)

`Assets/Materials/Gradient1.mat`, lines 122/125/127. Multiply the RGB of all three stops by ~0.6 and
leave alpha alone:

```yaml
    - _BottomColor: {r: 0.12875754, g: 0.22440165, b: 0.49811322, a: 0}
    - _MidColor:    {r: 0.2362242,  g: 0.6,        b: 0.1550943,  a: 0}
    - _TopColor:    {r: 0.6,        g: 0.18054337, b: 0.13245281, a: 0}
```

0.6 is a starting point, not a derived constant. The reasoning: with flat ambient at 0.58–0.88 and a
directional at intensity 1, a stop whose dominant channel is 1.0 clips as soon as `N·L` clears about
0.45, and once a channel is clipped the specular added on top of it is invisible in that channel.
Dimming the albedo restores the ratio of specular to diffuse; the surface does not get darker in any
way a student notices, because the ambient term is doing most of the work anyway.

This is only necessary because HDR is off, and **HDR must stay off** — `CLAUDE.md` lists
`m_SupportsHDR: 0` among the settings that silently destroy the alpha channel the passthrough
compositor needs.

You can equally do this inside the shader graph with a `Multiply` before `BaseColor` and an exposed
`_Exposure` float, if you would rather have a dial than three retyped colours. Same result; one more
property on the blackboard.

### 3.2 Make the diffuse depend on slope — gradient ambient (scene)

`SecondScene`, `RenderSettings`, line 27: `m_AmbientMode: 3` (Flat) → **`1`** (Gradient/Trilight).

Flat ambient is why two slopes at right angles to each other shade almost identically. Gradient
ambient evaluates the SH against the fragment normal, so an upward-facing slope picks up the sky
colour and a downward-facing one picks up the ground colour — free curvature shading, no shader
change, no per-frame cost (it is the same SH evaluation that already happens).

The scene already has the other two colours, but they are near-black and will make the surface look
murky if you switch the mode and nothing else:

```yaml
line 23    m_AmbientSkyColor:     {r: 0.583, g: 0.681, b: 0.877, a: 1}   # keep
line 24    m_AmbientEquatorColor: {r: 0.30,  g: 0.32,  b: 0.35,  a: 1}   # was 0.114, 0.125, 0.133
line 25    m_AmbientGroundColor:  {r: 0.12,  g: 0.11,  b: 0.10,  a: 1}   # was 0.047, 0.043, 0.035
```

Judge this one against passthrough, not against the Editor's grey background: in a bright real
classroom a graph that is too dark on its underside reads as a hole rather than a surface.

### 3.3 Raise the smoothness (material only)

`Gradient1.mat` line 111: `_Smoothness: 0.65` → `0.8`.

Do this after §3.1/§3.2 and §3.4. If the highlight turns into a small hot dot that pops in and out
as you move your head, come back down to 0.75 — with MSAA 2× and no HDR there is no bloom to soften
a highlight that is smaller than a few pixels, and it will crawl.

Leave `_Metallic` at 0. Raising it does not add shine; it *replaces* diffuse with tinted specular,
which on a saturated gradient means the surface goes dark and the colour coding stops reading.

The graph's own default is `_Smoothness: 0.65` (`Vector1ShaderProperty` at line 3424 of the
`.shadergraph`). That default only affects materials created in the future — `Gradient1.mat`
overrides it — so change it too or don't, it makes no difference to anything shipping.

### 3.4 Give the surface something to reflect (scene)

> **Before you open either scene:** run `powershell -File Tools/MetaSdkPatch/Apply-MetaSdkPatch.ps1`
> and confirm the project compiles with no errors. `CLAUDE.md` *Build and test* §1: opening with
> unloadable scripts and then re-saving a scene strips the MR components off `XRRig`. Everything in
> §3.4 and §3.5 saves `SecondScene`.

`Lighting > Environment > Environment Reflections`: the source is **already** set to Custom
(`m_DefaultReflectionMode: 1`) with nothing assigned (`m_CustomReflection: {fileID: 0}`). Assign a
cubemap.

**This is passthrough-safe, and that is not obvious.** The background comes from the camera's clear
flags — `PassthroughController.SetPassthrough` sets `CameraClearFlags.SolidColor` with
`(0,0,0,0)` (lines 93–94) and nulls `RenderSettings.skybox` (line 97). `RenderSettings.customReflectionTexture`
is a different field: it feeds `unity_SpecCube0` and is **never drawn to the screen**. You get
reflections without putting a single pixel behind the maths.

Setting the reflection source to *Skybox* instead would not work, for the same reason — the skybox
is nulled at runtime, so the probe would go black the moment passthrough came up.

A small cubemap is enough (64² per face). Anything with a bright top, a mid band and a darker bottom
will do; it does not have to look like the room. What it buys you is the thing that actually sells
"shiny" in stereo: a highlight that **moves as the student walks**, consistently in both eyes,
because it is a reflection of a fixed environment rather than a shading term.

There are no reflection probes in `SecondScene` and there is no point adding one — with the skybox
nulled and passthrough underneath, a probe would have nothing but the drawings to capture.

### 3.5 Add a light that moves with the viewer (scene)

One point light as a child of `Main Camera` (`SecondScene` line 2214):

| field | value | why |
| --- | --- | --- |
| Type | Point | a second *directional* light competes for URP's main-light slot |
| Local position | `(0, 0.4, 0)` | above the head, so the highlight sits above the facing-you point and sweeps as you move rather than sitting dead centre |
| Range | 8 | covers a classroom; a graph spawns 1 m away (`LineDrawer.SpawnDistance`) |
| Intensity | ~1.2 | tune against passthrough |
| Shadows | Off | the existing directional has them off too; shadows are not the point here |
| Culling mask | Everything | |

`m_AdditionalLightsRenderingMode: 1` (per-pixel) with `m_AdditionalLightsPerObjectLimit: 8` means
this costs one extra light loop iteration on lit fragments. One light is affordable on Quest; do not
turn this into four.

Name it something that cannot collide with the `GameObject.Find` lookups `CLAUDE.md` lists
(`XRRig`, `Main Camera`, `Left Hand`, `Right Hand`, `Left Grabber`, `Right Grabber`,
`Seating Manager`, `Menu Manager`, `Scene Two Manager`, `Drawings`, `Network Manager`,
`Input Reader`). `Head Light` is safe.

### 3.6 A rim term in the graph (shader graph, optional but cheap)

The `Emission` block is unconnected. A Fresnel term into it gives a view-dependent edge light that
does not depend on where any light happens to be — which in a scene with one fixed directional and
no reflections is the most reliable shading cue available:

```
Fresnel Effect (Power 4) ─ Multiply ─ Multiply ─→ SurfaceDescription.Emission
                             │          │
              _RimColor ─────┘          └── _RimStrength (float, ~0.25)
```

Two new blackboard properties (`_RimColor` as a Color, `_RimStrength` as a Float, both exposed) plus
three nodes. On a folded surface the rim lands along every ridge and every silhouette edge, which is
precisely where you want an outline. Keep `_RimStrength` low — with HDR off, emission clips at 1 and
an over-driven rim turns the whole silhouette into a white band.

Adding **exposed** properties means existing materials pick up the graph defaults for them, and
`Gradient1.mat` will gain `_RimColor`/`_RimStrength` entries the next time it is saved. That is
fine; nothing in §4 adds an exposed property, deliberately (see §4.5).

### 3.7 One thing to check, not to change: the underside

`m_RenderFace: 0` means the surface is **double-sided**, and students will walk under a graph that
spawns 0.5 m above the floor. Look at a bowl-shaped function (`x^2+y^2`) from below.

If the underside shades as though it were still facing up — flat, wrong-way-round, or oddly dark
where the top is bright — the back-face normal is not being flipped, and the fix is two nodes:

```
Is Front Face ─ Branch(True = (0,0,1), False = (0,0,-1)) ─→ SurfaceDescription.NormalTS
```

Do not do this pre-emptively. Connecting `NormalTS` means the tangent basis starts mattering, and
per §1.4 this mesh has no tangents. `(0,0,±1)` is the one pair of values that is safe without them
(it selects the normal row of the tangent-to-world matrix and never touches the tangent or
bitangent rows), so if you do need this, use exactly those constants and nothing else.

---

## 4. Part 2 — light up the intersection with a plane

### 4.1 The maths

A plane is `n · p + w = 0` with `n` a unit world normal and `w = -(n · centre)`. For any fragment on
the graph surface at world position `p`, the signed distance to the plane is
`d = dot(float4(p, 1), float4(n, w))`. The intersection curve is `d == 0`; the *highlight* is a band
`|d| < width/2`, softened at the edge.

That is it. There is no geometry to build, no CPU pass, and no dependence on the function's
expression — it works for anything the mesh contains, including a graph replayed onto a late joiner
from a function string.

Two details that turn a demo into something usable:

**The band must widen to at least a pixel or two.** A fixed world-space width becomes a sub-pixel
dashed line where the surface is steep relative to the plane and a fat stripe where it is grazing.
`fwidth(d)` is the per-pixel rate of change of the distance, so `max(width, fwidth(d) * 1.5)` keeps
it a line at both ends. This is the difference between a clean curve and a crawling dotted mess on a
90 Hz headset.

**The band must stop at the edge of the quad.** The mathematical plane is infinite; the object the
user sees is 1 m across (`Plane.prefab` root `m_LocalScale: {0.1, 1, 0.1}` on Unity's built-in Plane
mesh, which spans ±5 in local units). Highlighting the level set out beyond the visible quad looks
like a bug. Clamp to the quad — but make it a switch, because the unclamped version *is* the level
curve of the function and a teacher may well want it (see §4.9).

### 4.2 What is already replicated, and what is not

Nothing new goes over the wire. The plane's pose already travels:

* `LineDrawer.MakePlane()` (line 600) spawns the local `Plane.prefab` and calls
  `netLineDraw.MakeNetworkPlane(...)`; `NetworkLineDrawer.MakeNetworkPlaneServerRpc` (line 368)
  spawns `Network Plane.prefab` with ownership and positions it.
* Both prefabs use the same mesh at the same scale and the same material (`plane.mat`, guid
  `e1fa70d5896a91842991aaadeb538ea9`).
* When a plane is grabbed and released, `LineDrawer`'s `grabbingRH`/`grabbingLH` branches call
  `netLineDraw.MoveNetworkLines(...)` → `NetLineControl.SyncTransforms` (line 67), which pushes
  position/rotation/scale to every client.

So every client can compute the same band from transforms it already has. **The highlight is a
rendering decision, not networked state.**

The one honest limitation, and you should say it out loud in the demo: **`SyncTransforms` fires on
grip release, not per frame.** While a student is dragging a plane through a surface, *they* see the
curve sweep live (their local plane is moving under their grabber); everyone else sees it jump when
they let go. That is the existing behaviour for every grabbable object in this project, so it is
consistent rather than a regression — but "watch the contour sweep as I move the plane" is the first
thing anyone will try in a room with two headsets, and only the person holding it gets it. Making it
live for everyone is a `NetworkTransform` on the plane, which is a different piece of work with its
own bandwidth story.

### 4.3 Do this first — one plane, no HLSL, 30 minutes

Before writing any C#, prove the maths and the look entirely inside the shader graph:

1. Add blackboard properties: `_PlaneNormal` (Vector3), `_PlaneOrigin` (Vector3), `_BandWidth`
   (Float, default 0.008), `_BandColor` (Color, default white).
2. `Position (World)` → `Subtract(_PlaneOrigin)` → `Dot Product(_PlaneNormal)` → `Absolute` →
   `Smoothstep(edge1 = _BandWidth * 0.5, edge2 = _BandWidth)` → `One Minus` = `Band`.
3. `Lerp(A = the existing outer Lerp's output, B = _BandColor, T = Band)` → `BaseColor`.
4. Select the graph in the scene, drag a plane through it, and type normal/origin values into the
   material inspector by hand.

This tells you within half an hour whether the band width, the colour and the softness are right,
and it costs nothing when you throw it away. It cannot ship as-is for three reasons: one plane only,
the properties are per-material (and `FunctionRenderer` instances a material per graph, so something
would have to push them to each one), and there is no quad clamp.

### 4.4 The shipping shape

```
                  CuttingPlane (component on both plane prefab roots)
                        │  static Active list, OnEnable/OnDisable
                        ▼
        PlaneCutHighlight (one per session, self-created, no scene edit)
                        │  LateUpdate: pack up to 4 planes
                        ▼
              Shader.SetGlobalVectorArray / SetGlobalFloat
                        │  true globals, outside UnityPerMaterial
                        ▼
        ContourPlanes.hlsl  ──  Custom Function node in GradientShaderGraph
                        │
                        ▼
             every graph in the room, local copy and networked twin
```

Globals rather than material properties, deliberately:

* **No per-graph work.** `FunctionRenderer` makes a fresh material instance per graph
  (`FunctionRenderer.cs:32`); pushing per-material properties would mean finding every graph every
  frame and setting four vectors on each. A global is set once and every instance of the shader sees
  it.
* **It is genuinely global state.** Every graph in the room should react to every plane in the room.
  There is no selection mechanism in this project — `LineDrawer.ScaleVectorFields` has the same
  comment (line 519) — and inventing one here would be the odd feature out.
* **SRP Batcher stays happy.** Uniforms declared at file scope in an include are true globals, not
  members of `UnityPerMaterial`; that is exactly the arrangement the batcher requires
  (`m_UseSRPBatcher: 1`).

**Do not also add these names to the shader's blackboard.** A material property shadows a global of
the same name and the material's value wins, silently. That is why the band colour in §4.5 is read
inside the HLSL and returned as a second output instead of being a `Color` property.

### 4.5 `Assets/Materials/ContourPlanes.hlsl` (new)

```hlsl
#ifndef CONTOUR_PLANES_INCLUDED
#define CONTOUR_PLANES_INCLUDED

// Cutting planes for the graph surface, set from PlaneCutHighlight.LateUpdate with
// Shader.SetGlobalVectorArray / SetGlobalFloat.
//
// Declared at file scope, OUTSIDE any CBUFFER: these are true globals. Putting them in
// UnityPerMaterial would break SRP Batcher compatibility, and declaring them on the graph's
// blackboard instead would make the MATERIAL's copy win over Shader.SetGlobal* -- silently.
#define CONTOUR_MAX_PLANES 4

float4 _ContourPlaneEq[CONTOUR_MAX_PLANES];  // xyz = unit world normal, w = -dot(n, centre)
float4 _ContourPlaneO [CONTOUR_MAX_PLANES];  // xyz = quad centre, world space
float4 _ContourPlaneU [CONTOUR_MAX_PLANES];  // xyz = world half-extent vector, quad local +X
float4 _ContourPlaneV [CONTOUR_MAX_PLANES];  // xyz = world half-extent vector, quad local +Z
float4 _ContourBandColor;
float  _ContourPlaneCount;                   // float, not int: SetGlobalFloat works on every
                                             // Unity version; SetGlobalInt does not set an int
float  _ContourBandWidth;                    // full width of the band, world metres
float  _ContourClampToQuad;                  // 1 = only inside the visible quad, 0 = whole level set

void ContourPlanes_float(float3 PositionWS, out float Band, out float3 BandColor)
{
    Band      = 0;
    BandColor = _ContourBandColor.rgb;

    int count = (int)_ContourPlaneCount;

    for (int i = 0; i < CONTOUR_MAX_PLANES; i++)
    {
        if (i >= count) break;

        float d = dot(float4(PositionWS, 1.0), _ContourPlaneEq[i]);

        // A fixed world width is sub-pixel where the surface is steep against the plane and a
        // fat stripe where it is grazing. Never let the band be thinner than ~1.5 pixels of
        // gradient, or it dashes and crawls.
        float w   = max(_ContourBandWidth, fwidth(d) * 1.5);
        float hit = 1.0 - smoothstep(w * 0.5, w, abs(d));

        // The maths plane is infinite; the quad the user can see is 1 m across. Project onto the
        // quad's own half-extent vectors -- |dot(rel,U)| <= dot(U,U) is the same test as
        // |rel projected onto U, in units of U| <= 1, with no normalize and no matrix.
        float3 rel = PositionWS - _ContourPlaneO[i].xyz;
        float3 U   = _ContourPlaneU[i].xyz;
        float3 V   = _ContourPlaneV[i].xyz;
        float  insideU = step(abs(dot(rel, U)), dot(U, U));
        float  insideV = step(abs(dot(rel, V)), dot(V, V));
        float  inside  = lerp(1.0, insideU * insideV, _ContourClampToQuad);

        Band = max(Band, hit * inside);
    }
}

#endif
```

Notes:

* The `_float` suffix is required and sufficient: the graph is `m_GraphPrecision: 1` (Single). Set
  the Custom Function node's precision to Single so Unity looks for `ContourPlanes_float`. If you
  ever set the node to Half you must add a `ContourPlanes_half` with the same body.
* `fwidth` is a fragment-stage intrinsic. `Band` only ever feeds `BaseColor` and `Emission`, which
  are fragment blocks, so ShaderGraph infers the stage correctly. If it ever complains, delete the
  `fwidth` line and use `_ContourBandWidth` directly — you lose the distance behaviour, not the
  feature.
* `[unroll]` is deliberately absent. The loop is four iterations with a uniform bound and the
  compiler will handle it; forcing it has caused grief on some Android compilers with a `break`
  inside.
* Cost: 4 × (one 4-wide dot, one `fwidth`, one `smoothstep`, three 3-wide dots) ≈ 40 ALU on lit
  fragments, and zero when `_ContourPlaneCount` is 0 — which is the state of the world until the
  first plane is spawned.

### 4.6 The graph edit

In `GradientShaderGraph`:

1. **Position** node, Space = **World**. (New. The three existing ones are Object space and drive
   the height gradient — §1.1.)
2. **Custom Function** node:
   * Type **File**, Source `Assets/Materials/ContourPlanes.hlsl`, Name `ContourPlanes`
   * Input: `PositionWS`, Vector3
   * Outputs: `Band`, Float · `BandColor`, Vector3
   * Precision: Single
3. `Position(World).Out` → `ContourPlanes.PositionWS`.
4. `Lerp(A = existing outer Lerp output, B = BandColor, T = Band)` → `SurfaceDescription.BaseColor`
   (replaces the current direct edge).
5. `Multiply(BandColor, Band)` → `SurfaceDescription.Emission`.

Both 4 and 5, not one or the other. Replacing the base colour guarantees the line is legible over
any part of the gradient; the emission makes it survive being on the unlit side of the surface and
gives it the "lit up" quality the feature is named for. With HDR off the emission clips at 1, so a
saturated white or yellow `_ContourBandColor` reads better than a dim one.

**No exposed property is added**, so `Gradient1.mat` needs no edit and no existing material changes
behaviour. Before the driver in §4.7 runs, `_ContourPlaneCount` is 0 and the shader is byte-for-byte
equivalent to today's output.

### 4.7 The C# (two new files in `Assets/Scripts/`)

```csharp
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Marks a plane the graph shader cuts against. Goes on the ROOT of Plane.prefab and of
/// Network Plane.prefab -- not on their child (which is the same physical plane, flipped 180
/// degrees so the one-sided built-in mesh is visible from both sides).
/// </summary>
public class CuttingPlane : MonoBehaviour
{
    // Unity's built-in Plane mesh spans -5..5 in mesh-local units on X and Z.
    public const float MeshHalfExtent = 5f;

    public static readonly List<CuttingPlane> Active = new List<CuttingPlane>();

    // OnEnable/OnDisable rather than Awake/OnDestroy on purpose. LineDrawer deactivates the whole
    // networked drawings container while its owner is grabbing (myNetworkDrawings.SetActive(false)),
    // and a plane nobody can see should not be cutting anything. OnDisable also runs before
    // OnDestroy, so a scene load or a NetworkReconnectHandler respawn drains the list on its own --
    // which matters, because the list is static and outlives both.
    void OnEnable()  { Active.Add(this); }
    void OnDisable() { Active.Remove(this); }

    /// <summary>
    /// True for MY OWN networked twin. The author of a plane has both copies live at the same pose
    /// (NetLineControl.SyncTransformsClientRpc re-activates the owner's Network Drawings), and
    /// registering both would burn two of the four slots on one visible plane.
    /// </summary>
    public bool IsMyOwnNetworkTwin()
    {
        NetworkObject no = GetComponent<NetworkObject>();
        return no != null && no.IsSpawned && no.IsOwner;
    }
}
```

```csharp
using UnityEngine;

/// <summary>
/// Publishes the room's cutting planes to the graph shader as global uniforms, once a frame.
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
```

### 4.8 The prefab edit

Add `CuttingPlane` to the **root** of both:

* `Assets/Prefabs/Plane.prefab` — the GameObject named `Plane` at line 3 (the one with the
  `LineControl`, `MeshCollider` and kinematic `Rigidbody`), **not** the child at line 156.
* `Assets/Prefabs/Network Plane.prefab` — the root at line 3 (with `NetLineControl` and
  `NetworkObject`), not the child at line 160.

Adding a component to a root **does not shift any child index**, so this is safe against the
hardcoded-child-index rule in `CLAUDE.md`. Adding it to the child as well would register the same
physical plane twice.

Doing it without touching the prefabs is not worth it: `LineDrawer.MakePlane()` could `AddComponent`
on the local copy, but `MakeNetworkPlaneServerRpc` runs on the *server* and a component added there
does not replicate — every other client instantiates the prefab as authored and would have no
`CuttingPlane` at all.

### 4.9 Degenerate cases, decided rather than discovered

| case | what happens | verdict |
| --- | --- | --- |
| Plane exactly coplanar with a flat region of the surface (`z = 0` and a horizontal plane at the same height) | the whole flat region lights up | correct — the intersection *is* the whole region. Do not "fix" it. |
| Plane misses the surface entirely | no band | correct |
| More than 4 planes in the room | the first 4 registered win, silently | acceptable for a classroom; if it ever matters, raise `MaxPlanes` **and** `CONTOUR_MAX_PLANES` together |
| Plane behind the surface, seen through it | you see the band through the translucent quad | `plane.mat` is transparent (`_Surface: 1`, `_ZWrite: 0`, queue 3000, `DepthOnly` and `SHADOWCASTER` passes disabled) and the graph is opaque, so the graph draws first and the magenta quad blends over the band. It tints. Pick a band colour that survives 39 % magenta — white or yellow — or drop `plane.mat`'s `_BaseColor` alpha from `0.392`. |
| Whole `Drawings` tree resized two-handed | band stays on the surface, at a constant width in metres | correct. Both objects scale together and the maths is world-space. The band gets relatively thicker as the graph shrinks, which is what you want on a graph that is now 10 cm across. |
| `clampToQuad` off | the full level curve of the function at that height, running off past the quad | this is a *feature* for a maths class — "the plane shows you where; turn the clamp off to see the whole contour". Worth a menu key eventually (§7). |
| The plane also wants a highlight drawn on *it* | not possible with this design | the plane's shader would have to evaluate `f`, which lives in a C# parser. Out of scope. |

### 4.10 Optional: the same band, ten times, for free

The user's stated goal for Part 1 is "so that the contours show up better", and once §4.6's wiring
exists, literal contour lines cost four more nodes and no new uniform:

```
Position (Object) ─ Split.G ─ Divide by ((_TopHeight - _BottomHeight) / 10)
                                   │
                            Fraction ─ Subtract 0.5 ─ Absolute ─ Smoothstep ─→ another Band
```

Because it divides by the graph's own height range, it always gives ten evenly spaced iso-lines
whatever the function's amplitude, and because it reads **object** space it stays put when the
graph is moved or resized. `max()` it into the Part 2 band before the `Lerp` and both effects share
one path into `BaseColor`.

This is a bigger legibility win per node than anything in §3, and it is the direct route to the
stated goal. It is listed as optional because it is not what was asked for, and because the plane
band and the contour band drawn in the same colour at the same time will be confusing — give the
iso-lines a dimmer, desaturated colour and the plane cut the bright one.

---

## 5. Things that will break silently

1. **Blackboard property vs global with the same name.** If any of `_ContourPlaneEq`, `_ContourPlaneO`,
   `_ContourPlaneU`, `_ContourPlaneV`, `_ContourBandColor`, `_ContourPlaneCount`,
   `_ContourBandWidth`, `_ContourClampToQuad` ends up on the shader's blackboard, the material's
   copy wins and `Shader.SetGlobal*` is ignored. No error, no warning, no band.
2. **Global array length.** Unity fixes a global array's size at its first assignment. Always send
   the full `MaxPlanes`-length array; a shorter one later leaves stale planes cutting the surface.
3. **`MaxPlanes` and `CONTOUR_MAX_PLANES` are two copies of one number.** They must match.
4. **`CuttingPlane` on a prefab child** registers the same plane twice, halving the usable slots.
5. **Editing the `.shadergraph` as text.** It is a GUID-linked object list, not a config file.
6. **Re-saving a scene while scripts are unloadable** strips the MR components off `XRRig`
   (`CLAUDE.md`, *Build and test* §1). Apply the Meta SDK patch and confirm a clean compile before
   §3.2, §3.4 or §3.5.
7. **Tuning the dead properties in `Gradient1.mat`** (§1.3). `_SpecularHighlights`,
   `_EnvironmentReflections`, `_GlossyReflections`, `_Cull`, `_Surface` and friends do nothing on
   this material. Twenty minutes lost, no other harm.
8. **Plugging anything but `(0,0,±1)` into `NormalTS`** on a mesh with no tangents (§1.4, §3.7).
9. **A pre-existing bug you will meet during §6.4, which is not yours.**
   `NetworkLineDrawer.LateSyncLinePointsServerRpc`'s final `else` (line 147) assumes a
   `PipeRenderer` and reads `.positionCount` off it. `Network Plane.prefab` is tagged `Line` and has
   **no `PipeRenderer`** — its only components are `NetLineControl` and `NetworkObject`. A client
   joining while any plane exists should therefore throw on the server inside that ServerRpc and cut
   the late joiner's replay short at the plane. Reproduce it on a clean tree *before* you start, so
   nobody spends an afternoon blaming the shader.

---

## 6. Test plan

None of this has been run. §6.1–§6.3 need no headset — `InputReader` falls back to keyboard, and
graphs, planes and grabs all work in the Editor.

### 6.1 Compile and no-op

1. `Assembly-CSharp` compiles: 0 errors, and the same baseline `CS0618` warnings as before.
2. Enter Play in `SecondScene` **before** adding `CuttingPlane` to either prefab. Graph a function.
   The surface must render exactly as it does today — `_ContourPlaneCount` is 0, so the loop never
   runs and the `Lerp` passes the gradient through with `T = 0`.
3. Check the frame debugger or just the material inspector: `Gradient1.mat` gained no new properties
   (§4.6 adds none). If it did, you put something on the blackboard — see §5.1.

### 6.2 Shine (§3), in the Editor

1. Graph `x^2+y^2` with auto-scale on. Orbit the Scene view. Before §3: the surface reads as a
   coloured sheet. After §3.1–§3.4: a highlight should travel across the bowl as the view moves.
2. Graph `sin(x)*sin(y)` over `x,y ∈ [-10, 10]` (`p` is pi in `FunctionEvaluator` if you want
   multiples of π). The egg-carton is the shape that shows whether relief reads: count how many
   individual bumps you can distinguish at 2 m, before and after.
3. Look at both from underneath (§3.7).
4. Toggle passthrough off (`MenuControl`'s `Passthrough` key, if you have run
   `Math Classroom > MR > Add Passthrough Key To Menus`) and confirm nothing looks wrong against
   `Space.mat` either — the VR path is still reachable.

### 6.3 Intersection (§4), in the Editor

1. Graph `x^2+y^2`, then `Plane` from the menu. Both spawn at `SpawnCenter()` — 1 m in front of the
   head, 0.5 m above the floor — so they will already be intersecting. Expect a circle.
2. Grip the plane and drag it up and down. The circle grows and shrinks continuously; the band width
   stays visually constant.
3. Rotate the plane to vertical. Expect a parabola.
4. Graph `sin(x)*sin(y)`, horizontal plane. Expect several closed loops appearing and vanishing as
   the plane crosses each bump — this is the shot worth recording.
5. Push the plane sideways until the surface is beyond the quad's edge. With `clampToQuad` on, the
   band must stop at the quad's boundary, not continue across the surface. Turn it off and confirm
   the full level set appears.
6. Two-handed grip and resize the whole tree. The band stays on the surface.
7. Delete the plane (B button on the last drawing, or `Delete All`). The band disappears in the same
   frame — `OnDisable` drains the registry before the next `LateUpdate`.
8. Spawn two planes at different angles. Both cut. Spawn five; the fifth silently does not.

### 6.4 Two clients

Run a second Editor/build instance and join the same room.

1. Client A graphs a function and drops a plane. Client B sees the same band in the same place on
   B's copy of A's graph.
2. B graphs a function. A's plane cuts B's graph — planes are global, not per-owner.
3. A grabs the plane and sweeps it. **A sees the band move live; B sees it jump on release.**
   Expected (§4.2). Write it down rather than filing it.
4. B drops a plane too. A now has A's local plane, A's own network twin (skipped by
   `IsMyOwnNetworkTwin`), and B's network plane → **two** slots used, not three. Check by graphing a
   surface and confirming exactly two bands.
5. Late join: C joins while a plane exists. Compare against the same test on a clean tree (§5.9).

### 6.5 Device

Everything above plus:

1. Frame time on Quest 3 with two graphs, two planes and a vector field up, before and after. The
   shader cost should be lost in the noise; the additional point light from §3.5 is the item most
   likely to show.
2. The specular against real passthrough, not the Editor's grey. This is the only test that answers
   whether §3.1's 0.6 and §3.3's 0.8 are right.
3. Walk around a graph. The reflection highlight from §3.4 should slide across the surface; if it is
   locked in place you have a probe/cubemap that is not being sampled.
4. Colocated: two headsets aligned to the classroom anchor, one plane, one graph. Both must see the
   band in the same physical place — which they will if alignment is working, since the band is
   derived from world-space transforms both clients already agree on. This is a *free* alignment
   check and a good one: a band that lands in two different places on the same real surface means
   the alignment is off, not the shader.

---

## 7. Explicitly out of scope

* **A menu key for any of this.** No toggle for the band, the clamp, or the iso-lines. When you want
  one, `Assets/Editor/AddAnchorMenuKeys.cs` is the template (clone a key, `SetAsLastSibling()`, set
  `keyName`), and the dispatch goes next to `pressedKey.keyName == "Plane"` at
  `MenuControl.cs:631`.
* **Highlighting the curve on the plane as well as on the surface** (§4.9, last row).
* **A real, grabbable intersection curve.** The alternative to §4 is marching squares over the
  101×101 grid on the CPU and a `PipeRenderer` tube through the result: it would look identical to a
  drawn line, be grabbable, and be a real object in the scene. It also needs recomputing every frame
  the plane moves, a new prefab pair, a new tag, and a new branch in
  `NetworkLineDrawer.LateSyncLinePointsServerRpc` (whose final `else` already breaks on unhandled
  content — see §5.9). The shader band is the right first version; this is the upgrade path if
  someone asks to *grab* a contour.
* **Live plane replication.** §4.2.
* **Anything about the vector field's arrows or the drawn lines.** `Arrow.prefab` and the seven
  colour materials are untouched.
* **HDR.** It stays off. Every brightness decision here is made inside a 0–1 range on purpose.

---

## 8. Files touched

What was actually touched on 2026-08-15:

| file | change | new? |
| --- | --- | --- |
| `Assets/Materials/Gradient1.mat` | `_TopColor` / `_MidColor` / `_BottomColor` × 0.6; `_Smoothness` 0.65 → 0.8 | |
| `Assets/Materials/GradientShaderGraph.shadergraph` | World Position + Custom Function + Lerp into `BaseColor`, `BandEmission` straight into `Emission`. The rim (§3.6) and the iso-lines (§4.10) were **not** done | |
| `Assets/Materials/ContourPlanes.hlsl` | the whole thing, plus a fourth output (`BandEmission`) | **new** |
| `Assets/Scripts/CuttingPlane.cs` | the whole thing | **new** |
| `Assets/Scripts/PlaneCutHighlight.cs` | the whole thing | **new** |
| `Assets/Scripts/GraphEnvironment.cs` | §3.4 and §3.5 at runtime: procedural reflection cubemap + `Head Light` under `Main Camera` | **new** |
| `Assets/Prefabs/Plane.prefab` | `CuttingPlane` on the root | |
| `Assets/Prefabs/Network Plane.prefab` | `CuttingPlane` on the root | |
| `Assets/Scenes/SecondScene.unity` | `m_AmbientMode` 3 → 1 and two ambient colours (§3.2), and **nothing else** — see the status header | |
| `Assets/Scripts/FunctionRenderer.cs` | hoisted the two `SetFloat` calls, and the degenerate-z-range fix-up, out of the vertex loop (§1.4) | |

No RPC signature changes. No new networked state. No changes to `LineDrawer`, `NetworkLineDrawer`,
`MenuControl`, `LineControl`, `NetLineControl` or any prefab child ordering.
