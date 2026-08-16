# fix3.md — the graph surface is lit from the wrong side, and the head light is too bright

**Goal:** two changes asked for after the first look at `materialUpdate.md`'s work.

1. **Less light.** The surface is throwing back more reflection than it should. Turn the light source
   down "a little".
2. **The gradient colouring only lands on one side of the surface.** The other side does not read as
   the same object.

**The finding this document turns on:** those are almost certainly **one bug, not two**, and the
first one is a symptom of the second. §1 derives it, §1.5 confirms it in sixty seconds, §2 fixes it,
and §3 turns the light down afterwards — which is the only order that lets you judge "a little".

**Audience:** the developer doing the work. Every file, line number, serialized value and package
source quoted below was read out of the working tree on **2026-08-15** (branch `mr-passthrough`,
commit `1ba4249`, i.e. the tree with `materialUpdate.md` already applied). Where a number is quoted,
it is the number in the file right now.

**Prerequisites:** `CLAUDE.md`'s *How the graph surface is shaded* section, and `materialUpdate.md`
— in particular **§3.7, which predicted exactly this problem and told you not to fix it
pre-emptively.** You have now seen it. §2 is §3.7, with the two facts that were missing from it.

**Size:** §2 is four nodes and three edges in `GradientShaderGraph.shadergraph`, no C#, no scene
edit, no prefab edit, no keyword, no new shader variant, no new interpolator and no runtime cost.
§3 is between one and three float literals in `Assets/Scripts/GraphEnvironment.cs`, plus one
optional float in `Gradient1.mat` and one optional ten-line developer convenience.

**Nothing here is networked.** Both `Graph.prefab` and `Network Graph.prefab` carry the same
`FunctionRenderer` and the same `Gradient1.mat` (`Assets/Prefabs/Graph.prefab` line 66 and its twin),
so every change below lands on the local copy and the networked twin at once, on every client,
with no RPC and no `NetworkVariable`.

**Status: §2 applied on 2026-08-15**, together with §3.3's dim and §3.5's optional live-tune block.
The `.shadergraph` went in as **text** (§2.5), because there is no way to drive the Editor GUI from
here — validated structurally by §2.5's five checks, which proves the file is well formed and
**not** that ShaderGraph will import it. §4.2 is therefore still the first real test, and nothing
else in §4 has been run: not in the Editor, not on a headset.

One correction to the plan: §2.1, §2.5 and §5 all say **three** edges; the change needs **four**.
The diagram in §0 is the one that counts — three edges into `Branch` (Predicate, True, False) and a
fourth out of `Branch` into `NormalTS`. Deliberately not done: §3.4's three knobs and
`Gradient1.mat`'s `_Smoothness`, because §3.2 says to judge those only after looking at what §2 did.

---

## 0. The answer, in one line each

**The gradient is not one-sided.** The albedo is a function of **object-space Y** — `Position` node
(`m_Space: 0`) → `Split` → `G` → `Smoothstep(_BottomHeight, _TopHeight)` → two `Lerp`s through
`_BottomColor` / `_MidColor` / `_TopColor`. A fragment has the same position whether you are looking
at it from above or below, so both sides get **byte-for-byte the same base colour**. What differs
between the two sides is **light**, and it differs because URP's ShaderGraph forward pass never
flips the shading normal on a back face.

**And the side you are looking at is the back face.** `FunctionRenderer`'s triangle winding
(lines 204–217) puts the surface's *front* faces on the **underside**. So the top of every graph —
the side everybody looks at — is shaded with a normal pointing down into the floor. That single
fact predicts both complaints at once:

| term | top of the surface today | why |
| --- | --- | --- |
| directional diffuse | **none** | `N·L = -0.77`, clamped to 0 |
| head light | **none** | the light is above your head, the normal points away from it |
| ambient | the **ground** colour `(0.12, 0.11, 0.10)` | gradient ambient sampled with a downward normal |
| environment specular | the **sky**, at **full grazing strength**, everywhere | `saturate(dot(N, V)) = 0` → `fresnelTerm = 1` → `grazingTerm ≈ 0.84` |

Multiply a saturated gradient by an ambient of 0.11 and then add a near-white wash of ~0.7 over the
whole thing and you get precisely what was reported: **too much reflection, and the colour has
stopped reading.** Turn the surface over and you see the front faces, correctly lit by everything
`materialUpdate.md` §3 added — the gradient "only on one side".

**The fix** is two real nodes and two constants:

```
Is Front Face ──────────────┐
Vector 3 (0, 0,  1) ── True ┤
Vector 3 (0, 0, -1) ── False┴─ Branch ──→ SurfaceDescription.NormalTS
```

It is correct **whichever way round the winding actually is**, which is the point of doing it with
`Is Front Face` rather than by negating something unconditionally.

**Then, and only then, turn the light down.** Once the top is lit through a normal that faces you,
`saturate(dot(N, V))` goes from 0 to ~1 over most of the surface, `fresnelTerm = Pow4(1 - NoV)`
collapses from **1** to **near 0**, and the environment reflection stops being a flat wash and
becomes an edge effect. **Most of the "too much reflection" disappears on its own.** If you dim the
head light first you will dim it against a picture that is about to change completely, and then have
to do it again.

---

## 1. What is actually happening

### 1.1 The gradient is applied to both sides. Confirmed, from the graph file.

`Assets/Materials/GradientShaderGraph.shadergraph` is MultiJson, one record per object, separated by
a blank line. Parsed, the colour chain is:

```
_BottomHeight ─┐
               Add ─ Divide(2) ─ mid          (built twice, once for each half)
_TopHeight ────┘

Position (Object) ─ Split ─ G ─┬─ Smoothstep(_TopHeight, mid)           ─ T ─ Lerp(_TopColor,  _MidColor)    ─── A ─┐
                               ├─ Smoothstep(mid, _BottomHeight)        ─ T ─ Lerp(_MidColor,  _BottomColor) ─── B ─┤
                               └─ Smoothstep(_TopHeight, _BottomHeight) ─────────────────────────────────────── T ─ Lerp ─┐
                                                                                                                          │
Position (World) ─ ContourPlanes ─┬─ Band ──────────────────────────────────────────────────────── T ─ Lerp(A = that) ─────┴─→ SurfaceDescription.BaseColor
                                  ├─ BandColor ─────────────────────────────────────────────────── B ─┘
                                  └─ BandEmission ────────────────────────────────────────────────────→ SurfaceDescription.Emission
```

Three `Position` nodes feed the gradient and all three carry `"m_Space": 0` — **object space**
(the `mid` value is the `Add`→`Divide` pair, `(_BottomHeight + _TopHeight) / 2`, built once per
half so each `Smoothstep` spans one colour step rather than the whole range). The fourth `Position`,
feeding `ContourPlanes`, carries `"m_Space": 2` — world, as `CLAUDE.md` says it must.

Nothing in that chain reads a normal, a view direction, a face sign or a screen position. **There is
no expression in this shader that can produce a different base colour for the front and back of the
same fragment.** If the two sides show different *hues*, this document is about the wrong thing —
see the second test in §1.5.

`Emission` is also side-independent: the contour band is `dot(float4(positionWS, 1), planeEq)`,
position only, and emission is added after lighting, so the band is equally bright on both sides
today and stays that way after §2.

### 1.2 The surface is genuinely double-sided, and the material cannot change that

From the `UniversalTarget` record in the `.shadergraph`:

```json
"m_AllowMaterialOverride": false,
"m_SurfaceType": 0,
"m_RenderFace": 0,
```

`RenderFace` is `Front = 2, Back = 1, Both = 0` (`UniversalTarget.cs`, in
`Library/PackageCache/com.unity.render-pipelines.universal@…/Editor/ShaderGraph/Targets/`), so
`0` is **Both**. Because `m_AllowMaterialOverride` is `false`, URP emits the cull state as a literal
rather than as `Cull [_Cull]` — `UniversalTarget.cs` builds the render state with
`RenderState.Cull(RenderFaceToCull(target.renderFace))` on the no-override branch. The shader says
`Cull Off` and there is no `_Cull` property on it at all.

**Therefore `_Cull: 2` on line 94 of `Gradient1.mat` is dead weight and must not be "fixed".** It is
one of the URP/Lit leftovers `materialUpdate.md` §1.3 warns about, along with `_BaseMap`,
`_Parallax`, `_Glossiness`, `_SpecColor`, `_WorkflowMode` and the rest. The shader has exactly seven
properties — `_TopColor`, `_MidColor`, `_BottomColor`, `_TopHeight`, `_BottomHeight`, `_Metallic`,
`_Smoothness` — and everything else in that file is ignored.

So both faces really are rasterized. The problem is what they are rasterized *with*.

### 1.3 URP never flips the normal on a back face

`Library/PackageCache/com.unity.render-pipelines.universal@…/Editor/ShaderGraph/Includes/PBRForwardPass.hlsl`,
`InitializeInputData` — this is the whole of the normal handling in the pass the graph compiles into:

```hlsl
#ifdef _NORMALMAP
    float crossSign = (input.tangentWS.w > 0.0 ? 1.0 : -1.0) * GetOddNegativeScale();
    float3 bitangent = crossSign * cross(input.normalWS.xyz, input.tangentWS.xyz);
    inputData.tangentToWorld = half3x3(input.tangentWS.xyz, bitangent.xyz, input.normalWS.xyz);
    #if _NORMAL_DROPOFF_TS
        inputData.normalWS = TransformTangentToWorld(surfaceDescription.NormalTS, inputData.tangentToWorld);
    ...
#else
    inputData.normalWS = input.normalWS;
#endif
inputData.normalWS = NormalizeNormalPerPixel(inputData.normalWS);
```

There is no `SV_IsFrontFace`, no `FRONT_FACE_SEMANTIC` and no sign flip anywhere in that file. The
**only** URP ShaderGraph pass that consults the face sign is `SixWayForwardPass.hlsl`
(`float signNormal = frontFace ? 1.0f : -1.0f;`), which belongs to the six-way lit subtarget used by
VFX smoke — not this graph.

This is a real difference from HDRP, which has a Double-Sided Normal Mode dropdown (Flip / Mirror /
None). **URP has no such setting.** In URP, a double-sided surface is your problem to solve in the
graph, and `Is Front Face` is the tool it gives you to solve it with.

### 1.4 Which side is the back face — the part that is worth reading twice

`FunctionRenderer.GenerateGraph` writes vertices at line 123 as `new Vector3(xi, zi, yi)` — the
documented axis flip, maths `z` into Unity `y`. Vertex index is `i * rowCount + j` with `i` stepping
**x** and `j` stepping **maths y (Unity z)**. The first triangle of each quad, lines 208–210:

```csharp
triangles[currentIndex++] = (startingVertex + j);              // a = (i,   j  )
triangles[currentIndex++] = startingVertex + j + rowCount;     // b = (i+1, j  )   -> a + Δx
triangles[currentIndex++] = (j + 1) + startingVertex;          // c = (i,   j+1)   -> a + Δz
```

`Mesh.RecalculateNormals` (line 222) takes the front normal of a triangle as
`Vector3.Cross(b - a, c - a)`, which for a clockwise-when-seen-from-the-front winding in Unity's
left-handed space points **at the viewer**. Here:

```
b - a ≈ (Δx, 0,  0)
c - a ≈ (0,  0, Δz)
Cross((Δx, 0, 0), (0, 0, Δz)) = (0, -Δx·Δz, 0)
```

`xmax > xmin` and `ymax > ymin` are both enforced (lines 67–74), so `Δx` and `Δz` are positive and
the front normal is **(0, −1, 0): straight down.**

**The top of a graph is a back face.** Every vertex normal on the surface everyone looks at points
away from them, into the floor. Swap `b` and `c` in those three lines and it would point up; nobody
ever had a reason to check.

Why this was never obvious before `materialUpdate.md`: the old scene had **flat** ambient. A flat
ambient term is by definition the same for every normal, so the entire surface was lit by one
constant colour and an inverted normal cost you nothing visible. The environment reflection was
black (`m_DefaultReflectionMode: 1` Custom with nothing assigned), and the one directional light
contributed nothing to a downward normal. The result was a flat but perfectly legible coloured
sheet — which is exactly the complaint `materialUpdate.md` set out to fix, and it attributed to
smoothness and headroom what was really an inverted normal.

§3's changes then landed on top of that:

* **gradient ambient** (`m_AmbientMode: 1`, `SecondScene` line 27) replaced the constant with a
  sky/equator/ground blend, so a downward normal now fetches `m_AmbientGroundColor: (0.12, 0.11, 0.10)`
  (line 25) instead of the old bright constant — **the diffuse term collapsed by roughly 8×**;
* **a reflection cubemap** (`GraphEnvironment.BuildEnvironmentCubemap`) replaced a black
  `unity_SpecCube0` with a bright sky, and it is sampled through `reflect(-V, N)` which, with `N`
  pointing at the floor and `V` at your eye above, points **up into the sky**;
* and because `saturate(dot(N, V))` is **0** on a back face, URP's
  `fresnelTerm = Pow4(1 - saturate(dot(normalWS, viewDirectionWS)))` is **1** — the maximum. The
  environment BRDF returns `surfaceReduction * lerp(specular, grazingTerm, fresnelTerm)` with
  `surfaceReduction ≈ 0.998` at `_Smoothness: 0.8` and `grazingTerm ≈ 0.84`. **The whole surface is
  rendered at the reflectivity a correctly-lit surface only reaches at its silhouette.**
* **the head light** (`GraphEnvironment.headLightIntensity = 1.2`) contributes nothing at all,
  because it sits above your head and the normal points away from it.

Which is: *a colourless bright wash you cannot get rid of, on the side you look at, and the proper
gradient on the side you don't.* Both reported symptoms, one cause.

### 1.5 Confirm it in sixty seconds before you touch anything

Three tests. The first is decisive; the second tells you whether §2 is even the right document; the
third works on device, where you cannot drag an Inspector field.

**(a) The head-light sweep — decisive, Editor Play mode.** Enter Play mode, open the
`DontDestroyOnLoad` scene in the Hierarchy, select **`Graph Environment`**, and drag
`headLightIntensity` from `1.2` up to `5`. `GraphEnvironment.Update()` re-applies intensity, range,
colour and height every frame (lines 105–110) precisely so that this works live. Now look at a graph
from above, and from below.

> **If §1.4 is right: the underside blows out and the top does not move at all.** That is a normal
> pointing away from the light, and there is no other explanation for it. If instead the top
> responds and the underside does not, the winding is the other way round from the derivation —
> **the fix in §2 is unchanged and still correct**, only the prose in §1.4 and §3.2 is backwards.

**(b) The hue test — is this the right document at all.** Graph `x^2+y^2` (a bowl) and read the
colours from above and from below. Blue in the middle, red at the rim, **in the same places**, on
both sides. §1.1 says that is guaranteed. If the two sides show genuinely different *hues* rather
than different brightness, stop — something is wrong that none of §2 addresses, and the first thing
to check is whether `_TopHeight` / `_BottomHeight` are being written per-material as intended
(`FunctionRenderer.Awake` line 32 instances the material; lines 143–153 write the two floats once).

**(c) The tilt test — works on device.** Look at the dull side straight on, then at a shallow angle.
A back-face-lit fragment is pinned at `fresnelTerm = 1` no matter where you stand, so **its
reflection does not change as you tilt your head** — a mirror-like sheen that is exactly as strong
face-on as edge-on is not physical and is the signature of this bug. A correctly lit surface's
environment term is weak face-on and strengthens toward the silhouette.

---

## 2. The fix — branch the tangent-space normal on the face sign

### 2.1 The nodes

Four nodes, three new edges, into the **already active** `SurfaceDescription.NormalTS` block
(object id `89aa76481aac4057820dc7ed4aaa16ca` in the graph file, currently unconnected):

| node | setting |
| --- | --- |
| **Is Front Face** | no inputs, Boolean out |
| **Vector 3** | `(0, 0, 1)` |
| **Vector 3** | `(0, 0, -1)` |
| **Branch** | `Predicate` ← Is Front Face; `True` ← `(0,0,1)`; `False` ← `(0,0,-1)`; `Out` → `SurfaceDescription.NormalTS` |

That is the whole change. Then save the graph and look at a bowl from underneath and from on top.

### 2.2 Why `(0, 0, ±1)` and nothing else

The mesh has **no tangents and no UVs** — `FunctionRenderer` writes `mesh.vertices`,
`mesh.triangles` and `RecalculateNormals()` and nothing more (lines 219–222). So `input.tangentWS`
in the pass quoted in §1.3 is not meaningful data.

That does not matter here, and the reason is exact rather than lucky.
`TransformTangentToWorld(dirTS, tangentToWorld)` is `mul(dirTS, tangentToWorld)`, and the three rows
of `tangentToWorld` are `(tangent, bitangent, normal)`:

```
result = dirTS.x * tangentWS + dirTS.y * bitangentWS + dirTS.z * normalWS
```

With `dirTS = (0, 0, ±1)` the first two terms are multiplied by zero, whatever garbage is in them,
and the result is exactly `±normalWS`. `NormalizeNormalPerPixel` then normalizes it. **Any value
with a non-zero x or y would sample an undefined tangent frame** — which is `materialUpdate.md`
§3.7's warning, stated as a mechanism rather than a rule of thumb.

So: do not "improve" this into a normal map, a detail normal, a perturbation, or anything that
varies in x or y in tangent space, without giving the mesh real tangents first.

### 2.3 There is no new keyword, no new variant, and no new interpolator

This is the fact that was missing from §3.7, and it removes its only objection to doing this.
§3.7 said connecting `NormalTS` "means the tangent basis starts mattering". **It already does.**

`_NORMALMAP` is switched on by the presence of an *active* Normal block, not a *connected* one:

* `UniversalLitSubTarget.GetFields` (line 140) does
  `context.AddField(UniversalFields.Normal, descs.Contains(BlockFields.SurfaceDescription.NormalTS) || …)`
  where `descs` comes from `context.blocks`;
* `TargetFieldContext.blocks` is the **activeBlocks** list
  (`com.unity.shadergraph@…/Editor/Generation/Contexts/TargetFieldContext.cs`), and `Generator.cs`
  line 430 builds it as `m_ActiveBlocks.Select(x => (x.descriptor, …IsUsingDefaultValue()))` — every
  active block, with "is it still the default" recorded as a *flag*, not as a filter. The
  connected-only list is a separate field (`connectedBlockDescriptors`) and URP's Lit subtarget does
  not use it for this;
* `UniversalFields.cs` line 24: `public static FieldDescriptor Normal = new FieldDescriptor(string.Empty, "Normal", "_NORMALMAP 1");` — the field *is* the define.

`SurfaceDescription.NormalTS` is one of the ten active blocks in this graph today. So the shipping
shader **already** compiles the `#ifdef _NORMALMAP` branch and already runs
`TransformTangentToWorld(float3(0,0,1), …)` every fragment — which, by §2.2's algebra, is an
identity on the normal. Connecting the branch changes the *value* flowing into an expression that is
already there. No keyword changes, no extra shader variant, no extra varying, no measurable cost:
one `movc` on a bool that the hardware already has in a register.

### 2.4 The trap: do not type the constants into the Branch node's ports

`BranchNode.cs` (`com.unity.shadergraph@…/Editor/Data/Nodes/Utility/Logic/BranchNode.cs`, lines
23–26):

```csharp
[Slot(0, Binding.None)] Boolean Predicate,
[Slot(1, Binding.None, 1, 1, 1, 1)] DynamicDimensionVector True,
[Slot(2, Binding.None, 0, 0, 0, 0)] DynamicDimensionVector False,
[Slot(3, Binding.None)] out DynamicDimensionVector Out
```

`True` and `False` are **dynamic** slots. ShaderGraph resolves a dynamic slot's concrete type from
the types of the inputs that are *connected to it*; with nothing connected to either, the resolution
list is empty and it falls back to **Vector1**. Typing `1` and `-1` into the port fields and wiring
`Out` straight to `NormalTS` therefore gives you a float that broadcasts to `(1,1,1)` / `(-1,-1,-1)`
— a tangent-space normal pointing diagonally, normalized to `(0.577, 0.577, 0.577)`, which lands
partly on the undefined tangent and bitangent rows. It will look almost right and be wrong.

**Use two explicit `Vector 3` nodes.** Their concrete type forces the branch to Vector3.

### 2.5 If you cannot open the Editor

`materialUpdate.md`'s status header already says **"Open the graph in the Editor before trusting
anything below"** — the `.shadergraph` was hand-edited as text for the `ContourPlanes` node and has
never been imported. Doing §2 in the Editor is therefore free: you have to open the file anyway, and
if it does not import, you have a much bigger problem than four nodes.

If there is genuinely no Editor, the text route works — `Assets/Materials/GradientShaderGraph.shadergraph`
was built that way. The format and the rules are in the project memory note on hand-editing
`.shadergraph` files; the short version:

1. MultiJson: one JSON object per record, **separated by a blank line**, LF-only, first record is
   `GraphData`. Append `{...}\n\n` at the end for each new object.
2. Each new node needs its own record **plus one record per slot**, and its `m_ObjectId` (32
   lowercase hex, unique within the file) goes into `GraphData.m_Nodes`.
3. Three entries go into `GraphData.m_Edges`, each
   `{"m_OutputSlot": {"m_Node": {"m_Id": …}, "m_SlotId": n}, "m_InputSlot": {…}}`. `BranchNode`'s
   slot ids are `0` Predicate, `1` True, `2` False, `3` Out (§2.4); the `NormalTS` block's single
   input slot is `e31f03bedd6545a7ae8ace86eb6af3e6`, and its `m_Id` is the number to quote as
   `m_SlotId`.
4. **Copy the record shapes from real examples rather than inventing them.** All three node types
   appear together in
   `Library/PackageCache/com.unity.shadergraph@…/Samples~/NodeReference/Utility/IsFrontFace.shadergraph`
   (`IsFrontFaceNode` + `BranchNode`) and
   `…/Samples~/NodeReference/Math/Normalize.shadergraph` (`Vector3Node`).
5. Validate before believing it: every record parses as JSON, every `m_Id` resolves to a real
   `m_ObjectId`, no record is orphaned, every edge endpoint names a slot that exists on that node
   with the right direction, and no input slot has two edges. That proves the file is *well formed*.
   **It does not prove ShaderGraph will import it** — say so in the commit message, as
   `materialUpdate.md` did.

### 2.6 Alternative B — a two-sided mesh instead (only if §2.5 is not viable)

Build the sheet twice, the second copy wound backwards, and let the hardware pick. It is pure C#
plus one integer, so it is fully testable headlessly today.

In `FunctionRenderer.GenerateGraph`, replace lines 219–222:

```csharp
        // Two-sided geometry: a second copy of every vertex, wound the other way. The copies get
        // their own indices, so RecalculateNormals gives the second sheet the opposite normal
        // instead of averaging the two to zero.
        Vector3[] twoSided = new Vector3[vertexCount * 2];
        vertices.CopyTo(twoSided, 0);
        vertices.CopyTo(twoSided, vertexCount);

        int[] bothWindings = new int[triangles.Length * 2];
        triangles.CopyTo(bothWindings, 0);
        for (int i = 0; i < triangles.Length; i += 3)
        {
            bothWindings[triangles.Length + i]     = triangles[i]     + vertexCount;
            bothWindings[triangles.Length + i + 1] = triangles[i + 2] + vertexCount;   // swapped
            bothWindings[triangles.Length + i + 2] = triangles[i + 1] + vertexCount;   // swapped
        }

        mesh.Clear();
        mesh.vertices = twoSided;        // 20,402 verts -- still inside the 65,535 UInt16 limit
        mesh.triangles = bothWindings;   // 40,000 triangles
        mesh.RecalculateNormals();
```

**And you must also change the graph from double-sided to front-only**, in the same commit:
`"m_RenderFace": 0` → `"m_RenderFace": 2` in the `UniversalTarget` record (`Front = 2`, §1.2). This
is not optional and not cosmetic. With `Cull Off`, the two coincident sheets rasterize at *identical*
depth; `ZTest LEqual` passes for the second one every time, so the later half of the index buffer
always wins and you would see the back copy from both sides — worse than the bug. And the two edits
must land **together**: `m_RenderFace: 2` on a single-sided mesh makes the top of every graph
**invisible**.

| | **A** — branch on `Is Front Face` | **B** — two-sided mesh |
| --- | --- | --- |
| graph edit | 4 nodes, 3 edges | one integer (`m_RenderFace` 0 → 2) |
| C# | none | ~14 lines in `GenerateGraph` |
| per-graph cost | none | 10,201 → **20,402** verts, 20,000 → **40,000** triangles, ≈0.7 MB more per graph, on both the local copy and the networked twin |
| risk | the `.shadergraph` has to import | cannot break the JSON; two edits that must not be split |
| also fixes | the DepthNormals pass | ditto |

**Prefer A.** B doubles the vertex cost of every graph in the room, on a Quest, to buy something the
hardware already tells the fragment shader for free.

### 2.7 Alternative C — switch Fragment Normal Space to World

`UniversalLitSubTarget`'s `m_NormalDropOffSpace` is `0` (Tangent). Setting it to World (`2`) turns
the block into `SurfaceDescription.NormalWS`, and `PBRForwardPass.hlsl` then does
`inputData.normalWS = surfaceDescription.NormalWS;` with no tangent frame involved at all — you feed
it `Branch(IsFrontFace, NormalVector(World), NormalVector(World) * -1)`.

It is defensible and it removes the tangent question permanently. It is also **five nodes instead of
four, and a bigger text edit** (the subtarget value, the block node's `m_Name` *and*
`m_SerializedDescriptor`, and the normal slot's own space field), for an outcome §2.2 already
achieves exactly rather than approximately. Not recommended, but if the graph ever gains a real
normal map this is the version to move to.

### 2.8 What else changes when the normal flips

* **The top of every graph gets brighter and more three-dimensional.** It picks up the directional
  diffuse it has never had, the head light, and sky-vs-ground ambient across its slopes. Read §3 in
  that light — literally.
* **The reflection wash goes away by itself** (§0). `fresnelTerm` drops from 1 to `Pow4(1 - NoV)`.
* **The contour band is unaffected** — position-based, and emission is added after lighting.
* **The underside is unaffected** — it was already the correctly lit face, and `Is Front Face`
  leaves it alone.
* **The DepthNormals pass** gets the same correction, which matters only if SSAO is ever switched on.
* **Shadows are unaffected**: the graph's `m_CastShadows: 1`, but `SecondScene`'s only light has
  `m_Shadows.m_Type: 0`.
* **Nothing else in the room uses this shader.** A sweep of `Assets/` for the shader GUID
  (`6ed5e9a734905b7489ff222e8e4679cc`) returns exactly one material, `Gradient1.mat`, used by exactly
  two prefabs, `Graph.prefab` and `Network Graph.prefab`. The drawn tubes are URP/Lit and untouched.

---

## 3. Change 1 — less light, once §2 is in

### 3.1 Everything that puts light on the surface right now

| # | source | where | value | what it does to the graph |
| --- | --- | --- | --- | --- |
| 1 | **Head Light** (point, at your head + 0.4 m) | `GraphEnvironment.cs:55` `headLightIntensity` | **1.2** | the highlight that follows your gaze. Inverse-square: ≈4× stronger at 0.5 m than at the 1 m a graph spawns at |
| 2 | environment **key blob** | `GraphEnvironment.cs:46` `keyStrength` | **0.9** | the sheen that slides across the surface as you walk |
| 3 | environment **master dial** | `GraphEnvironment.cs:47` `reflectionIntensity` → `RenderSettings.reflectionIntensity` | **1** | scales *all* of the cubemap, sky and ground included |
| 4 | **smoothness** | `Gradient1.mat:111` `_Smoothness` | **0.8** (was 0.65) | how tight and how hot the highlight is, and which cubemap mip is sampled |
| 5 | directional | `SecondScene:444` `m_Intensity`, euler (50, −30, 0), shadows off | **1** | the base shading of the whole room |
| 6 | ambient gradient | `SecondScene:23–27`, `m_AmbientMode: 1`, sky `(0.58, 0.68, 0.88)` | intensity **1** | the slope cue — a ceiling-facing slope vs a floor-facing one |
| 7 | contour band emission | `PlaneCutHighlight.bandColor` | white | **not a light.** Emission is added after lighting and none of the above touch it |

1–4 are the graph's own; 5 and 6 light every drawing, hand and avatar in the room as well.

### 3.2 Read this before turning any of them down

If §1.5(a) confirms §1.4, then **most of what looks like "too much reflection" is row 3 arriving at
grazing strength on a wrongly-oriented normal, and §2 deletes it.** Apply §2, look again, and only
then decide how much of §3 you still want. There is a real chance the answer is "none of it", and a
real chance it is "the top is now too bright for a different reason" — the top is about to receive a
directional diffuse term it has never had.

If §1.5(a) shows the normals are already fine, everything below stands on its own and §2 is a
no-op you should apply anyway for the underside.

### 3.3 The recommended dim

`Assets/Scripts/GraphEnvironment.cs` line 55:

```csharp
    public float headLightIntensity = 1.2f;    // tune against passthrough, not the Editor's grey
```
→
```csharp
    public float headLightIntensity = 0.7f;    // tune against passthrough, not the Editor's grey
```

Why 0.7 and not, say, 0.9: at the 1 m a graph spawns at (`LineDrawer.SpawnDistance`) URP's distance
attenuation is ≈1, so the number is close to a linear dial *there*; the case that actually blows out
is a student leaning in to 0.5 m, where the effective value goes from ≈4.8 to ≈2.8. Half is "a
little" at reading distance and a lot at arm's length, which is the right shape for this problem.

Two adjustments that change the *character* rather than the amount, if the hot spot is the
complaint rather than the brightness:

* `headLightHeight` (line 53) `0.4f` → `0.55f`: pushes the specular blob up and off the centre of
  the surface, so it sweeps rather than sitting where you are looking.
* `headLightColor` (line 56): a slightly warm off-white reads as softer than pure white at the same
  intensity, and costs nothing.

**`headLightRange` (line 54, `8f`) is not a brightness dial.** URP's range only shapes the far
end of the falloff; shortening it to 5 makes the light *end* sooner, it does not make it dimmer at
1 m. Leave it at 8 — a classroom is bigger than a graph.

**Do not add a second light and do not make this one directional.** `materialUpdate.md` §3.5: a
second directional competes for URP's main-light slot, and with
`m_AdditionalLightsRenderingMode: 1` (per-pixel) and `m_AdditionalLightsPerObjectLimit: 8`
(`Assets/Settings/URP-HighFidelity.asset` lines 47–48) each extra light is another light-loop
iteration on every lit fragment on a Quest.

### 3.4 If it is the environment rather than the light

Tell them apart in ten seconds: **back away.** The head light falls off with 1/d²; the cubemap does
not fall off at all. If the surface calms down markedly at 2 m, it is row 1. If the sheen instead
*slides across the surface* as you step sideways while your head stays still relative to the graph,
it is rows 2–3.

In order of preference:

1. `keyStrength` (line 46) `0.9f` → `0.5f`. Dims **only** the bright blob (`Sample()`, line 208,
   `Mathf.Pow(max(0, dot(dir, key)), 16) * keyStrength`) and leaves the sky/horizon/ground gradient
   intact — so you lose the glare and keep the thing that makes the surface read as curved.
2. `_Smoothness` in `Gradient1.mat` line 111, `0.8` → `0.72`. Spreads the same energy over a wider
   lobe: dimmer peak, softer edge, and a blurrier cubemap mip. `materialUpdate.md` §3.3 already
   anticipated coming back down from 0.8, for the related reason that a highlight smaller than a few
   pixels crawls when there is no HDR and no bloom to soften it.
3. `reflectionIntensity` (line 47) `1f` → `0.7f`. Last resort: it scales the sky and the ground with
   the blob, so it takes the shading cue down with the glare.

One knob at a time, and write down what you changed — three of these four live in different files.

**Leave `_Metallic` at 0** (`Gradient1.mat:105`). Raising it does not add shine, it *replaces*
diffuse with tinted specular, and on a saturated gradient the colour coding stops reading
(`materialUpdate.md` §3.3).

### 3.5 The gotcha: only four of these are tunable in Play mode

`GraphEnvironment` is **not in either scene** — a sweep of `SecondScene.unity` and
`OpeningScene.unity` for its GUID (`64032c6b2413483397394d41a2f48b5a`) returns nothing. It
self-creates via `[RuntimeInitializeOnLoadMethod]` (lines 63–70), deliberately, because re-saving a
scene in this project is a risk (`CLAUDE.md` *Build and test* §1). **The field initialisers in the
`.cs` are the only source of these values, and nothing you drag in the Inspector survives Play
mode.**

Worse, of the eleven public fields only four *do* anything while you drag them:

| live in Play mode | inert until the next Play |
| --- | --- |
| `headLightIntensity`, `headLightRange`, `headLightColor`, `headLightHeight` — re-applied every frame by `Update()` (lines 105–110) | `keyStrength`, `keyColor`, `skyColor`, `horizonColor`, `groundColor`, `cubemapSize` — only read by `BuildEnvironmentCubemap()`, which runs once behind `if (environment == null)` (line 115) |
| | `reflectionIntensity` — only pushed by `ApplyRenderSettings()`, i.e. on enable and on scene load |

So §3.4's knobs cannot be dialled in by eye the way §3.3's can. If you are going to iterate on them,
this ten-line developer convenience is worth it (**optional**, and harmless on device — the flag is
never set at runtime):

```csharp
    [Header("Editor convenience")]
    [Tooltip("Tick in Play mode to rebuild the cubemap after changing the colours above. " +
             "Nothing sets this at runtime.")]
    public bool rebuildEnvironment;
```

```csharp
        // in Update(), after the head light block
        if (!Mathf.Approximately(RenderSettings.reflectionIntensity, reflectionIntensity))
            RenderSettings.reflectionIntensity = reflectionIntensity;

        if (rebuildEnvironment)
        {
            rebuildEnvironment = false;
            if (environment != null) Destroy(environment);   // or it leaks one cubemap per tick
            environment = null;
            ApplyRenderSettings();
        }
```

Whatever you settle on, **copy the numbers back into the field initialisers**. There is nowhere else
for them to live.

### 3.6 What not to touch

* **The scene's directional light** (`SecondScene:444`). It lights the tubes, the hands, the avatars
  and the menus. Dimming it to calm one surface dims the whole room.
* **The ambient gradient** (`SecondScene:23–27`). It is the entire reason a slope facing the ceiling
  and one facing the floor no longer shade identically, and after §2 the top of the surface finally
  benefits from it.
* **HDR.** `m_SupportsHDR: 0` in `URP-HighFidelity.asset` (line 26) is load-bearing for the
  passthrough alpha channel. There is no headroom above white here and there must not be.
* **The dead half of `Gradient1.mat`** — `_Cull` (§1.2), `_SpecColor`, `_Glossiness`,
  `_GlossyReflections`, `_WorkflowMode`, `_BaseColor`, all the `_TexEnvs`. The shader has seven
  properties; nothing else in that file is read.
* **`PlaneCutHighlight.bandColor`.** The band is emission and is not affected by any of §3. If the
  band is too bright that is a separate, deliberate knob.

---

## 4. Test plan

Nothing below has been run. **Run it.**

### 4.1 Before

Run `powershell -File Tools/MetaSdkPatch/Apply-MetaSdkPatch.ps1` and confirm the project compiles
with no errors *before* opening the Editor. If Unity offers Safe Mode, take it. Neither change here
needs a scene to be saved — do not save one.

### 4.2 The graph imports

Open `Assets/Materials/GradientShaderGraph.shadergraph`. It must import with **no errors and no
warnings** — this is also the first real test of `materialUpdate.md`'s `ContourPlanes` hand-edit, so
budget for that being where the trouble is rather than §2. Check the node count and that the
`ContourPlanes` Custom Function node still resolves its `.hlsl` by GUID.

### 4.3 Editor, single client — the surface

1. `x^2+y^2` over the default bounds. From above and from below: **same hues in the same places**
   (§1.5b), and now the same *shading* as well — the specular highlight and the ambient variation
   should read on both.
2. Walk the Scene view camera through the surface. There must be no frame where a side goes black,
   white, or flat, and no discontinuity along a silhouette.
3. `sin(x)*cos(y)` — the ridges and troughs should now read on the underside too.
4. Re-run §1.5(a): drag `headLightIntensity` to 5. **Both** sides should now blow out.
5. `Draw Grid`, a `Plane` and a graph together: the contour band still lights up where the plane
   crosses the surface, at the same brightness as before, on both sides of the surface.

### 4.4 Editor — the brightness

6. Settle `headLightIntensity` at reading distance (≈1 m) **and** leaning in (≈0.5 m). Judge it in
   Play mode against the dark grey Editor background, then reserve the right to change it again on
   device — `GraphEnvironment`'s own comment says exactly this, and it is right.
7. Confirm the tubes, the axes, the arrows and the avatars look unchanged. If any of them changed,
   you edited row 5 or 6 of §3.1 and should not have.

### 4.5 Device

8. Build, put it on a Quest, and look at a graph in passthrough with the real room behind it. This is
   the only judgement that counts for §3 — a bright real room raises the bar for what reads as
   "shiny" and lowers the bar for what reads as "washed out".
9. Stand under a graph. This is the case §2 exists for and it cannot be evaluated on a monitor.
10. Confirm passthrough is still passthrough: no skybox, no grey background, alpha intact. Nothing
    here touches the camera clear flags, `RenderSettings.skybox` or HDR, so a regression here means
    something else got saved by accident.

### 4.6 Two clients

11. Host + client, one graph each. Both must render identically on both machines — every change here
    is a per-client rendering decision made from state that is already replicated, so a difference
    between the two means the *material* differs, not the lighting.
12. Late joiner: a graph replayed by `LateSyncLinePointsServerRpc` (function string + bounds, not
    vertices) must come back with the same shading as the original.

---

## 5. Files touched

| file | change | required |
| --- | --- | --- |
| `Assets/Materials/GradientShaderGraph.shadergraph` | 4 nodes + 3 edges into `SurfaceDescription.NormalTS` (§2.1) | **yes** |
| `Assets/Scripts/GraphEnvironment.cs` | `headLightIntensity` 1.2 → 0.7 (line 55); optionally `keyStrength` (46), `reflectionIntensity` (47), `headLightHeight` (53) | yes, after §2 |
| `Assets/Scripts/GraphEnvironment.cs` | the live-tune block and `rebuildEnvironment` flag (§3.5) | no — developer convenience |
| `Assets/Materials/Gradient1.mat` | `_Smoothness` 0.8 → 0.72 (line 111) | no — only if §3.4 says so |
| `Assets/Scripts/FunctionRenderer.cs` + `m_RenderFace` | **alternative B only** (§2.6), instead of the graph nodes | no |

No scene edit. No prefab edit. No C# API change. No RPC change. No new `NetworkVariable`. No new
serialized asset.

---

## 6. Things not to do

1. **Do not dim the light before fixing the normal.** §3.2. You would be tuning against a picture
   that is about to change, and the reflection you are dimming is mostly an artefact that §2 removes.
2. **Do not "fix" `_Cull: 2` in `Gradient1.mat`.** It is dead — the shader hardcodes `Cull Off`
   because `m_AllowMaterialOverride` is false (§1.2). Setting it to 0 changes nothing; deleting it
   changes nothing; believing it changes everything.
3. **Do not negate the normal unconditionally** to "fix the top" once §1.4 convinces you. That
   trades one broken side for the other. The whole point of `Is Front Face` is that it is right on
   both.
4. **Do not type the branch constants into the Branch node's ports.** §2.4 — dynamic slots resolve
   to Vector1 with nothing connected, and the result looks nearly right.
5. **Do not feed anything with a non-zero x or y into `NormalTS`** while the mesh has no tangents.
   §2.2.
6. **Do not add any of `ContourPlanes.hlsl`'s eight uniforms to the graph's blackboard** while you
   are in there. `CLAUDE.md` is explicit: a blackboard property shadows a global of the same name and
   the material's copy wins silently, with no error and no band.
7. **Do not re-save either scene** unless you have verified the project compiled *before* the Editor
   opened. Nothing in this document needs a scene saved.
8. **Do not fix the winding in `FunctionRenderer` by swapping `b` and `c`** as an alternative to §2.
   It would flip which side is the back face without making the back face correct, so the bug simply
   moves to the underside — where students walk. And it silently changes the winding of a mesh whose
   vertex order is depended on nowhere else *today*, which is not a guarantee worth spending.
9. **Do not raise `_Metallic`**, do not switch HDR on, and do not add a second light. §3.6.

---

## 7. Explicitly out of scope

* `materialUpdate.md` §3.6 (a Fresnel rim into `Emission`) and §4.10 (ten free iso-lines) are still
  undone and still worth doing. §3.6 in particular gets *better* after §2, because a Fresnel term
  computed from a correctly oriented normal is a rim rather than a full-surface wash — the same
  reason the reflection stops washing out.
* A menu key for the band width or the band colour.
* Giving the graph mesh real tangents and normals computed analytically from `∂f/∂x`, `∂f/∂y` rather
  than by `RecalculateNormals`. Analytic normals would be smoother on coarse grids and would let a
  normal map work, but nothing in the app needs one and `RecalculateNormals` on a 101×101 grid is
  not a measured cost.
* `PipeRenderer`'s own winding, which is derived from the stroke direction and degenerates for a
  perfectly vertical downward stroke. Same family of bug, no evidence it has ever been visible on a
  1 cm tube, and it is not what was reported.
