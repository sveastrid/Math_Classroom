# 3D vector fields — `Fz`, the arrow renderer, replication, and live scaling

**Goal:** `Enter` on the Vector Fields page draws a real 3D vector field. A shared set of axes goes
down, and at every **even** lattice point `(x, y, z)` inside those axes — every coordinate a
multiple of 2 — the app evaluates `F = (Fx, Fy, Fz)` and plants an `Arrow.prefab` pointing along `F`
with length proportional to `|F|`. Over the ±5 box that is `{-4, -2, 0, 2, 4}` on each axis, so
**5³ = 125 arrows**, not 11³ = 1331. Every arrow is visible to everyone in the Relay room. The
arrows are auto-scaled so the **average** arrow is one lattice step long, and the user can hold **A**
and push a joystick to grow or shrink all of them at once — live, for everyone.

Each of `Fx`, `Fy` and `Fz` may be written in terms of **`x`, `y` and `z`**: the field is a map
**R³ → R³**, not a 2D field extruded upward.

**Audience:** the developer doing the work. Every file, line number, child index and serialized
value below was read out of the working tree on **2026-08-14** (branch `mr-passthrough`), *after*
§0–§9 of `vectorFieldUpdates.md` were applied and after the `Function z` key, the **`z` variable
key** and the three `(x,y,z)` labels landed in `Vector Fields Keyboard.prefab`. Where a number is
quoted, it is the number in the file right now.

**Prerequisites:** read `vectorFieldUpdates.md` (this is its §13), then the *"Conventions that break
silently"* and *"Dual-copy drawing replication"* sections of `CLAUDE.md`. This change adds a new
networked drawing type, and that is the part of the codebase that punishes you hardest for guessing.

**Status — applied 2026-08-14.** §0 through §10 are all in the working tree and `Assembly-CSharp`
compiles clean (30 `CS0618` warnings, the documented pre-existing baseline). **Nothing has been
run**: not §13's Editor steps, not the device steps, and `vectorFieldUpdates.md` §12 is still unrun
underneath it, so this is code that compiles and has never been exercised.

Three things were done differently from the text below; each is marked *(deviation)* where it
appears.

1. **§4's roll reference is `Cross(Vector3.up, dir)`, not `Vector3.up`.** §4's own prose says the
   head's plane should end up vertical; its formula makes it horizontal. See §4.
2. **§9's RPCs carry `min`/`max`/`stride`/`units`** instead of repeating the literals, which is the
   option §9 offers and §15's checklist asks for outright.
3. **The axes are the *last* child of a field, not the first** — `SetField` fills the root with 125
   arrows before the axes are parented in. `GetChild(0)` would have found an arrow, so
   `NetworkLineDrawer.FindAxesChild` searches by tag and the two delete paths go through it. This
   one is not a preference; §9 and §1.2 as written are wrong about it. See §9.
4. §0.1's optional `Function x` → `Function Name x` rename was **not** taken (§15's checklist does
   not ask for it, and §7's code assumes it was not).

---

## 0. Read this first — where the working tree actually is

Two of the three items below still block the feature. The third, §0.3, used to be an open question
and has since been decided *by the prefab* — which is the most important thing in this section,
because it is a decision nobody wrote down in code.

### 0.1 `Function z` carries the wrong `keyName` (blocking, 10 seconds to fix)

`Function z` was duplicated from `Function y` and its `keyInfo.keyName` was never changed. Both keys
serialize the identical string:

| GameObject | `Background` index | prefab line | `keyName` | label (`overrideNameChange: 1`) |
| --- | --- | --- | --- | --- |
| `Function x` | 0 | 5159 | `Function Name` | `Fx(x,y,z)=` |
| `Function y` | 1 | 9361 | **`Function Name y`** | `Fy(x,y,z)=` |
| `Function z` | 2 | 6261 | **`Function Name y`** | `Fz(x,y,z)=` |

`MenuControl.cs:190` dispatches on `currentPointer.currentLetter == "Function Name y"`, so pressing
`Fz(x,y,z)=` today selects the **y** box. There is no compile error, no exception and no log line —
the highlight moves to `Fy`, which looks close enough to working that it is easy to miss.

The labels have since been changed to `(x,y,z)` (§3.6) but the `keyName` has not, so the key now
*advertises* a third component and still writes to the second one. That is worse than before, not
better: the page looks finished.

Fix: open `Assets/Prefabs/Vector Fields Keyboard.prefab`, select `Function z`, set `keyName` to
`Function Name z`. The label is authored text and `overrideNameChange` is `1`, so it will not be
overwritten either way.

> While you are in there: `Function x`'s `keyName` is still `Function Name`, the same string the
> graphing keyboard's own function-select key uses. `vectorFieldUpdates.md` §7.2 offered to rename
> it to `Function Name x` and the rename was not taken. With three boxes instead of two the
> asymmetry now actively reads as a bug. Rename it and update the branch at `MenuControl.cs:184` in
> the same commit, or leave both alone — do not do half.

### 0.2 The keyboard now offers a `z` the parser cannot read

**The `z` key exists.** It was added to `Vector Fields Keyboard.prefab` as the sixth and last child
of `Row3`, beside the `x` key:

| key | row | child idx | localPosition | localScale | `keyName` | `overrideNameChange` |
| --- | --- | --- | --- | --- | --- | --- |
| `x` | `Row3` | 4 | `(0.9, 0.011, 0.163)` | `(0.1, 0.01, 0.1)` | `x` | 0 |
| **`z`** | **`Row3`** | **5** | **`(1.035, 0.011, 0.163)`** | `(0.1, 0.01, 0.1)` | `z` | 0 |
| `y` | `Row4` | 5 | `(0.9, 0.011, 0.163)` | `(0.1, 0.01, 0.1)` | `y` | 0 |

(Prefab lines 12051 and 12066; `Row3`'s transform is at line 12394 and now lists six children.
Row3's other keys sit at `0, 0.15, 0.3, 0.6` — `1 2 3 tan` — on a 0.15 pitch with 0.1-wide keys, so
`z` at 1.035 leaves a 0.035 gap to `x` instead of the usual 0.05. Tighter than its neighbours, not
overlapping. The wide `Enter` / `Back` keys that reach `x = 1` are on `Row1` / `Row2`, so they are
nowhere near it.)

**`FunctionEvaluator` has no `z`.** `EvaluateFunction(string, float x, float y)`
(`FunctionEvaluator.cs:8`) takes two variables. Its variable cases are `p`(i), `e`, `x`, `y` at
lines 54–73; a `z` in the input falls through to `FunctionEvaluator.cs:86-89` and throws
`"Function couldn't find the first number.  Possibly two operation in a row."` — a message that
says nothing at all about `z`, on a key the keyboard offers.

**Why nobody has hit that yet, and why it is about to become loud.** Pressing `z` today appends the
character through `MenuControl`'s vector-page fallthrough (`MenuControl.cs:234-246`) and stops
there: `Enter` on this page is still the placeholder at `MenuControl.cs:522-530`, which calls
`drawLine.DrawGraphAxes()` and never evaluates any of the three strings. Nothing parses them, so
nothing throws. **The first `Enter` you write in §7 turns every `z` a user has typed into that
exception.**

So the order is not negotiable: **§5 (the parser) before §7 (`Enter`)**. They can land in one
commit; they cannot land the other way round.

### 0.3 What the field is a function of — decided, in the prefab

This was the open question when this document was written. **It is now settled by the working tree**:
the three labels read `Fx(x,y,z)=`, `Fy(x,y,z)=`, `Fz(x,y,z)=` and there is a `z` key to type. The
field is a map **R³ → R³** — `z` is an input, not only an output.

| Reading | Status | What you get |
| --- | --- | --- |
| **`F(x,y,z)`** | **Chosen.** Keyboard done (§3.6); parser outstanding (§5, ~12 lines) | An actual 3D vector field. `(-y, x, 0)` swirls, `(x, y, z)/r³` radiates, curl and divergence demos work. |
| `F(x,y)` extruded along z | Backing out now costs four label/key edits | Every horizontal slice identical. 125 arrows to say what 25 would. Students will ask why the field is the same all the way up. |

The rest of this document assumes the first. The only thing standing between the keyboard and the
promise it is already making is §5.

---

## 1. What already exists

### 1.1 `Arrow.prefab`, measured

`Assets/Prefabs/Arrow.prefab`, guid `e419a7fc81fd0544787f5f9d19f407eb`, referenced by **no scene, no
prefab and no script**. It is art, not a component — there is nothing on it but transforms, meshes
and colliders.

```
Arrow                       identity transform
├─ Shaft                    Unity built-in Cylinder (mesh fileID 10206)
│                           localPosition (0, 0, 0)   localScale (0.02, 0.1, 0.02)
└─ Tip                      empty pivot, localPosition (0, 0, 0), identity rotation
   ├─ Cylinder (1)          localPosition ( 0.0201, 0.08, 0)  rot +36.44° about Z  scale (0.02, 0.03, 0.02)
   └─ Cylinder (2)          localPosition (-0.0193, 0.08, 0)  rot -36.14° about Z  scale (0.02, 0.03, 0.02)
```

Everything below follows from three facts about that:

1. **Unity's built-in cylinder is 2 units tall, radius 0.5, centred on its own origin.** So
   `Shaft.localScale.y` is a **half**-length: the authored shaft is 0.2 long and spans
   arrow-local `y ∈ [-0.1, +0.1]`. The arrow's tail is at `-0.1`, **not** at the root origin. Any
   renderer that plants an arrow at a lattice point has to fix that or every arrow will be half
   buried in its own sample point.
2. **The head's apex is at arrow-local `y ≈ 0.1041`** and its base at `y ≈ 0.0558`, i.e. the head is
   about **0.048 long** and overlaps the top of the shaft. (Cylinder (1): centre `y = 0.08`, half
   length `0.03`, tilted `36.44°` off `+Y`, so its far end is at `0.08 + 0.03·cos 36.44° = 0.1041`.
   Cylinder (2) mirrors it to within 0.3°.) Those two numbers are the only ones `ArrowControl`
   needs.
3. **The head is flat.** Both cylinders sit at `z = 0` and rotate about `Z`, so the arrowhead is a
   2D chevron lying in the arrow's local **XY** plane. Seen along the arrow's local X it is
   edge-on — a hairline. Which way that plane faces is decided by the *roll* of the rotation you
   give the arrow, so §4 picks the roll deliberately instead of letting `FromToRotation` choose.

Also: **three `CapsuleCollider`s and three `MeshRenderer`s per arrow**, and the material on all
three cylinders is guid `31321ba15b8f8eb4c954353edc038b1d` — URP's package `Lit.mat`
(`Library/PackageCache/com.unity.render-pipelines.universal@…/Runtime/Materials/Lit.mat`), not a
project material. §3.2 deals with both.

### 1.2 The replication path you are about to clone

`DrawFunction` → `CreateNetworkGraph` is the exact shape this feature needs, and it is worth reading
end to end before writing anything:

| Step | Where |
| --- | --- |
| Instantiate the local copy at `Vector3.zero`, parent to `Drawings` | `LineDrawer.cs:338-339` |
| Configure it inside a `try`; on `InvalidOperationException`, `Destroy` and rethrow | `LineDrawer.cs:340-357` |
| `UnpairedLines.Enqueue(NewGraph)` **then** move it to `center` | `LineDrawer.cs:358-359` |
| Fire the ServerRpc | `LineDrawer.cs:360` |
| Instantiate the local axes as a **child of the graph**, enqueue second | `LineDrawer.cs:362`, `365-388` |
| Server: spawn with ownership, reparent under the caller's `Network Drawings`, `UpdateParentClientRpc` | `NetworkLineDrawer.cs:185-193` |
| Server: configure, offset by `center`, fan out with a ClientRpc guarded by `if (IsServer) return;` | `NetworkLineDrawer.cs:195-206`, `223-244` |
| Server: spawn the networked axes **parented to the graph** by reusing `CreateNetworkGraphAxesWithOwnerServerRpc` | `NetworkLineDrawer.cs:208`, `331-362` |
| Late joiner: the `"Graph"` branch replays *function string + bounds*, then the child axes | `NetworkLineDrawer.cs:42-81` |

Two consequences you get for free by following it:

- **Deletion already works.** `RemoveNetworkLineServerRpc` (`NetworkLineDrawer.cs:496-499`) and
  `DeleteAllLinesServerRpc` (`NetworkLineDrawer.cs:519-525`) both despawn `GetChild(0)` when it is
  tagged `Axes`. Parent the field's axes the same way graphs do and the B-button delete and
  `Delete All` need no changes at all.
- **The axes are two existing calls, not new code.** Locally,
  `DrawLocalGraphAxes(-5, 5, -5, 5, -5, 5, true, .12f, .12f, .12f, NewField.transform, false)`;
  over the network, `CreateNetworkGraphAxesWithOwnerServerRpc(sender, fieldNetId, center, -5, 5,
  -5, 5, -5, 5, .12f, .12f, .12f, true, false)`. Both resolve to
  `SetAxesAutoScale(-5, 5, -5, 5, -5, 5, 1.2f, 1.2f, 1.2f)`, which is the same box `Draw Grid`
  makes.

### 1.3 The grid the arrows have to land on

`GraphAxisControl.SetAxesAutoScale` (`GraphAxisControl.cs:170-287`) computes
`xIncrement = boxXSize / (xmax - xmin)` at lines 179–181. For the ±5 / 1.2 m box that is
**`0.12` world metres per graph unit on all three axes**, and it lays vertices out as
`new Vector3(x·xInc, z·zInc, y·yInc)` (lines 247–271).

**That is the axis flip, and it is the single easiest thing to get wrong here.** `GraphAxisControl`
and `FunctionRenderer` both use *math* coordinates — x right, y forward, **z up** — while Unity is
y-up. `FunctionRenderer.cs:123` writes `new Vector3(xi, zi, yi)` for exactly this reason. Your
sample points **and** your vector components both have to go through the same swap, or the arrows
will be beautifully wrong: consistent with each other and ninety degrees off the labelled axes.

`SetAxesAutoScale` also applies `shift = (-xInc·(xmax+xmin)/2, -zInc·(zmax+zmin)/2,
-yInc·(ymax+ymin)/2)` (line 273). For the symmetric ±5 box that is `(0,0,0)`. It is zero today and
it must stay zero, or you owe the field the same shift — see §12.5.

The visible grid is drawn by `StretchGrid` (`GraphAxisControl.cs:34-49`): **11 lines in each
direction**, spaced `boxSize / 10` = `0.12` m, i.e. exactly one line per graph unit, in the
horizontal plane through the origin. So the even lattice of §2 puts arrows on **every second grid
line**, with the outermost ring one square inside the ends of the axes. That is the acceptance
picture — §13 step 4 is built on it.

---

## 2. Decisions taken

Most of these are judgement calls the brief leaves open, and each is one constant, so disagree
freely. The first is not a judgement call — it is the brief — but it is recorded here because
everything else in the section follows from it.

**The lattice is every *even* coordinate in ±5 — `{-4, -2, 0, 2, 4}` per axis, so 5³ = 125 arrows.**
Multiples of 2, anchored on the **origin**, not on `min`. That distinction is the whole of §6's
sampling loop and of §12.9, and it is not pedantry: stepping by 2 up from `min = -5` gives
`{-5, -3, -1, 1, 3, 5}` — 216 arrows, all on odd coordinates, nothing at the origin, and an
outermost ring sitting exactly on the ends of the axes. In a headset that is a plausible-looking
wrong answer, which is the kind this codebase specialises in. §1.3 has the picture correct output
makes; §13 step 4 is how you check it.

**"Average length 1 unit" now means one *lattice step*, which is two graph units.** The axes span
1.2 m for ±5, so one graph unit is **0.12 m** and one lattice step is **0.24 m**. The brief's "the
average arrow is 1 unit long" was written when the lattice step *was* one unit, and what it was
describing is the standard quiver look: the mean arrow just reaches its neighbour. Keeping the
literal 1 alongside a stride of 2 halves every arrow and leaves the field looking sparse and timid,
so §6 normalises the mean magnitude to `stride` graph units instead of to 1 — which also means the
density knob has no second adjustment to remember. To go back to the literal reading, change
`autoScale = stride / mean` to `1f / mean` in `VectorFieldRenderer.Sample()`. (An average arrow of
1 *metre* in a 1.2 m box is not a vector field, it is a hedgehog — that reading was never on the
table.)

**`stride` is a `SetField` parameter, not just a serialized field.** It has to travel with the
functions and the bounds, because the local copy and the networked twin are two separate prefab
assets and a hand-edited Inspector value on one of them would silently desynchronise the lattice —
and, through the auto scale, the arrow lengths too. §12.9. One constant in `LineDrawer` (§8) is the
source; the RPCs carry it (§9).

**Scaling is on the LEFT joystick, held with A.** The right stick vertical is locomotion
(`CameraController2.cs:125-126`) and would walk you across the room during the gesture; gating that
means editing a second script. The left stick vertical is `changingLineWidth`
(`LineDrawer.cs:73-76`), which lives in the same `if/else if` chain — so testing `A + stick` one
branch earlier claims the gesture with no other change and leaves plain-stick line width working.
One line to switch if you disagree.

**Scaling affects every vector field under the local `Drawings` tree**, not a selected one. There is
no selection mechanism in this project, and `Delete All` already means "everything I own". Scoping
it to the nearest field instead is a distance test in `LineDrawer.ScaleVectorFields`.

**A blank equation box is `"0"`, not an error.** `EvaluateFunction("")` throws *"Possible missing
number in your function"* (`FunctionEvaluator.cs:21-24`), which would make `Fz` mandatory the moment
it exists and break every 2D field anyone already has typed. `VectorFieldRenderer.SetField`
substitutes `"0"`.

---

## 3. Prefab, asset and project-settings work

Do all of this first. Every code section below assumes it is done.

### 3.1 A new tag

`ProjectSettings/TagManager.asset` currently holds `key`, `DebugText`, `Drawings`, `Graph`, `Axes`,
`Line`. Add **`VectorField`**.

It has to be a tag rather than a `GetComponent` test because
`NetworkLineDrawer.LateSyncLinePointsServerRpc` (`NetworkLineDrawer.cs:33-119`) dispatches on
`nextDrawing.tag` and its final `else` (`NetworkLineDrawer.cs:102-115`) assumes a `PipeRenderer`.
See §12.1 — this is the landmine that breaks the *whole room*, not just the new object.

### 3.2 `Arrow.prefab`

1. **Delete all three `CapsuleCollider`s.** 125 arrows × 3 colliders × 2 copies is 750 colliders in
   the physics scene for a single field, and nothing needs them: a vector field is not grabbable
   (§12.3) and the pointer only cares about things tagged `key`. Still worth doing at the new
   density — it is free, and it is the difference between one field and eight being cheap.
2. **Add `ArrowControl` (§4) to the root** and wire its `shaft` / `tip` fields to the two children.
3. **Reassign the material.** All three cylinders currently point at URP's package `Lit.mat`. Give
   them one of the project's own — `Assets/Materials/white.mat` (`0857704c15dbf9a4fa83f1eb8b9dbd58`)
   or one of the seven colour materials `LineControl` uses — and tick **Enable GPU Instancing** on
   it (§11). Never assign to `sharedMaterial` at runtime with a package material in the slot; you
   would be editing the package.
4. **Leave the head alone.** An earlier draft of this section had you halve it, because at a mean
   arrow of 0.12 m the authored 0.048 m head is 40% of the whole arrow. §2's lattice step is now
   0.24 m, so the head is **20%** of the mean arrow — almost exactly the proportion it was authored
   at (0.048 of 0.2 = 24%). Nothing to do. If you *do* re-author it after seeing it on device,
   **re-measure `authoredHeadApex`** in §4 — it is the one constant `ArrowControl` cannot derive,
   and getting it wrong moves every apex without moving any shaft.
5. Turn **Cast Shadows off** and **Receive Shadows off** on all three renderers.

### 3.3 `Assets/Prefabs/Vector Field.prefab` (the local copy)

Model it on `Graph Axis.prefab`, which is the closest thing in the project — a root with no renderer
of its own that owns generated children.

- Root: empty GameObject named `Vector Field`, **tag `Line`**.
- `VectorFieldRenderer` (§6), with `arrowPrefab` = `Arrow.prefab`.
- `LineControl`, with `materials` left **empty**.

Both of those last two are load-bearing:

- The tag must be `Line` because that is what `Graph.prefab` and `Graph Axis.prefab` use for their
  local copies; the network copies get the interesting tags.
- `LineControl` is **required**, not optional. `LineDrawer.cs:293` and `LineDrawer.cs:171`
  dereference `Drawings.GetChild(i).GetComponent<LineControl>().pairedNetLineId` with no null check,
  so a direct child of `Drawings` without one makes the two-handed resize and the B-button delete
  throw a `NullReferenceException`.
- `materials` must stay empty because `LineControl.Awake()` (`LineControl.cs:15-18`) does
  `GetComponent<Renderer>().material = materials[materialNumber]` whenever the array is non-empty,
  and this root has no `Renderer`. `Graph Axis.prefab` serializes `materials: []` for exactly this
  reason.

### 3.4 `Assets/Prefabs/Network Vector Field.prefab`

- Root: empty GameObject named `Network Vector Field`, **tag `VectorField`**.
- `VectorFieldRenderer` (same component, same settings).
- `NetworkObject`.
- `NetLineControl`, `materials` **empty**.
- `NetVectorFieldControl` (§10.3).

`NetLineControl` is required for two reasons and neither is obvious. Its `Start()`
(`NetLineControl.cs:13-20`) is what dequeues `UnpairedLines` on the owner and stamps
`pairedNetLineId` on the local twin — that is the whole pairing mechanism. And
`NetworkLineDrawer.MoveNetworkLines` (`NetworkLineDrawer.cs:465-474`) reaches every drawing through
`GetComponent<NetLineControl>().SyncTransforms(...)` during the two-handed resize, with no null
check.

**Do not call `NetLineControl.ChangeMaterial` on this prefab.** It does
`GetComponent<Renderer>().material` (`NetLineControl.cs:36`) and there is no renderer on the root.
Nothing in §9 calls it; just do not add it later out of symmetry with the line path.

### 3.5 Register and wire

1. `Assets/DefaultNetworkPrefabs.asset` — add `Network Vector Field.prefab`. Netcode refuses to
   spawn an unregistered prefab, and the failure is a log line at spawn time on the server only.
   `Vector Field.prefab` and `Arrow.prefab` are local and must **not** be added.
2. `Assets/Scenes/SecondScene.unity`, **`Scene Two Manager`** (the `LineDrawer`, script guid
   `7c4f17589dfed9a46b1bc97c9e8eb94f`, serialized around line 2380): drag `Vector Field.prefab` into
   the new `Vector Field` slot (§8).
3. `Assets/Scenes/SecondScene.unity`, **`Network Line Draw`** (the `NetworkLineDrawer`, script guid
   `615d4f26009c0574e87d2fc037095698`, serialized around line 821): drag
   `Network Vector Field.prefab` into the new `Network Vector Field Prefab` slot (§9). Note this is
   `Network Line Draw`, **not** the `Network Manager` from `OpeningScene`.

### 3.6 The keyboard

In `Assets/Prefabs/Vector Fields Keyboard.prefab`:

1. **Fix `Function z`'s `keyName`** — §0.1. ***Still outstanding.*** It is the one item in this
   section that has not been done, and it is ten seconds of work.
2. ~~**Add a `z` key.**~~ **Done.** It went into **`Row3`** as the last (sixth) child at
   localPosition `(1.035, 0.011, 0.163)`, localScale `(0.1, 0.01, 0.1)`, `keyName: z`,
   `overrideNameChange: 0`, tag `key` — beside the `x` key rather than in `Row5` as this section
   originally suggested. Better place: `x`, `y` and `z` are now two rows apart instead of three, and
   `Row3` had the room. `overrideNameChange: 0` means `keyInfo.Start()` (`keyInfo.cs:22-25`) labels
   it from `keyName`, so the TMP child needed no edit. Measurements in §0.2.
3. ~~**Relabel the three function keys.**~~ **Done** — `Fx(x,y,z)=`, `Fy(x,y,z)=`, `Fz(x,y,z)=`, at
   prefab lines 1922, 12810 and 6401 respectively. (`overrideNameChange: 1` on all three, so these
   are authored TMP strings and `keyInfo` will not overwrite them. Note that the label and the
   `keyName` are independent — which is exactly how item 1 above has survived this long.)

> **Sibling order — and why the `z` key cost nothing.** Two earlier objects were inserted mid-list:
> `Function z` at index 2 and `Equation z` at index 5, pushing `Error Message` from 12 to 14 and
> `Exit` from 13 to 15. Nothing broke, because `MenuControl.OpenVectorFieldMenu` resolves every
> widget with `Find(name)` (`MenuControl.cs:784-792`). That was the whole point of
> `vectorFieldUpdates.md` §6, and it has now paid for itself twice.
>
> The `z` key was cheaper still: it went **inside a `Row`**, and no code addresses a row's children
> at all. Keys are reached at runtime through `currentPointer.currentKey` and dispatched on
> `keyName`, never by index, so a row will take a new key at any position without any code knowing.
> `Background`'s own children are the ones that must be `Find`-addressed, and they still are.
> The **graphing** keyboard remains index-addressed (`MenuControl.cs:712-733`) and still needs new
> keys appended last.

Current `Background` child order, recorded 2026-08-14:

| idx | GameObject | | idx | GameObject |
| --- | --- | --- | --- | --- |
| 0 | `Function x` | | 8 | `Row2` — `4 5 6 cos Back` |
| 1 | `Function y` | | 9 | `Row3` — `1 2 3 tan x` **`z`** |
| 2 | `Function z` | | 10 | `Row4` — `- 0 + ( ) y` |
| 3 | `Equation x` | | 11 | `Row5` — `* / ^ e pi .` |
| 4 | `Equation y` | | 12 | `Vector Field` (`alwaysOn: 1`) |
| 5 | `Equation z` | | 13 | `Functions` |
| 6 | `Clear` | | 14 | `Error Message` |
| 7 | `Row1` — `7 8 9 sin Enter` | | 15 | `Exit` |

The three `Function` keys sit at localPosition y `0.415` / `0.305` / `0.194` — evenly spaced, layout
already correct. This table is unchanged by the `z` key, which is a child of `Row3` and therefore
not a child of `Background` at all.

---

## 4. `ArrowControl` — direction and length without touching the tip

This is the script the brief asks for, and it is short because the prefab hierarchy already has the
right shape: the head hangs off an empty `Tip` pivot, so the head can be *moved* as a rigid body
without ever being *scaled*.

The rule, stated mechanically: **write `Shaft.localScale`, `Shaft.localPosition`,
`Tip.localPosition` and the root's rotation. Never write `Tip.localScale`, never write
`Tip.localRotation`, never write the root's `localScale`.** The head then keeps its authored size
and its authored orientation relative to the arrow's base, by construction rather than by
arithmetic.

`Assets/Scripts/ArrowControl.cs`:

```csharp
using UnityEngine;

// One arrow of a vector field. Everything here is in the arrow's own local frame, in which the
// arrow points along +Y.
//
// Length and direction are applied to the SHAFT and to the ROOT ROTATION only. The tip is a rigid
// child that gets slid up to the end of the shaft and is never scaled and never rotated, so the
// head keeps the size and the orientation it was authored with no matter how long the arrow is or
// which way it points. That is the whole job of this class.
public class ArrowControl : MonoBehaviour
{
    public Transform shaft;
    public Transform tip;

    // Where the two head cylinders meet, in arrow-local Y, measured off Arrow.prefab with Tip at
    // localPosition zero: Cylinder (1) sits at y 0.08 with half length 0.03 tilted 36.44 degrees
    // off +Y, so its far end is 0.08 + 0.03*cos(36.44) = 0.1041.
    // RE-MEASURE THIS if you re-author the head (see vectorFieldUpdates2.md 3.2 step 4).
    public float authoredHeadApex = 0.1041f;

    // Below this the head is longer than the whole arrow and the thing reads as a blob with no
    // shaft. Hiding is also the cheap answer at a singularity, where a field hands you thousands of
    // near-zero samples. This is inherent to "the tip never changes size" -- if too much of your
    // field disappears, author a SMALLER head, do not scale it.
    public float minVisibleLength = 0.05f;

    /// <param name="direction">Unit-ish vector in the PARENT's local space.</param>
    /// <param name="length">Tail-to-apex length, in the parent's local units.</param>
    /// <param name="radius">Shaft radius scale. Does not touch the head, by design.</param>
    public void SetVector(Vector3 direction, float length, float radius)
    {
        if (length < minVisibleLength || direction.sqrMagnitude < 1e-12f)
        {
            if (gameObject.activeSelf) gameObject.SetActive(false);
            return;
        }
        if (!gameObject.activeSelf) gameObject.SetActive(true);

        Vector3 dir = direction.normalized;

        // LookRotation, not FromToRotation. FromToRotation picks an arbitrary roll, and this head
        // is FLAT -- both cylinders lie in the arrow's local XY plane -- so the roll decides
        // whether the arrowhead is a chevron or a hairline. Composing with Euler(90,0,0) maps
        // local +Y onto dir (Euler(90,0,0) takes +Y to +Z, LookRotation takes +Z to dir), and
        // leaves the head's plane vertical, containing the arrow.
        Vector3 reference = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.999f ? Vector3.forward : Vector3.up;
        transform.localRotation = Quaternion.LookRotation(dir, reference) * Quaternion.Euler(90f, 0f, 0f);

        // Unity's built-in cylinder is 2 units tall and centred on its origin, so localScale.y is a
        // HALF length. Setting it to length/2 and pushing the shaft up by the same amount puts the
        // tail on the root origin -- which is the lattice point -- instead of half a shaft below it.
        float half = 0.5f * length;
        shaft.localScale = new Vector3(radius, half, radius);
        shaft.localPosition = new Vector3(0f, half, 0f);

        // The only thing written on the tip. Its apex sits authoredHeadApex above its pivot, so
        // this lands the apex at exactly `length`.
        tip.localPosition = new Vector3(0f, length - authoredHeadApex, 0f);
    }
}
```

**On the flat head.** The construction above puts the head's plane in the vertical plane containing
the arrow, so it reads from the side and goes edge-on from directly above or below. Three ways out,
in ascending cost: accept it (recommended for the first pass); duplicate the two head cylinders
rotated 90° about local Y to make a four-blade head that reads from anywhere (+2 renderers per
arrow — see §11 before you do this); or pass the direction from the arrow to the local camera as
`reference` so the head faces the viewer, recomputed on a coarse timer rather than per frame.

---

## 5. `FunctionEvaluator` gains a `z`

**Do this first.** The `z` key is already on the keyboard and the three boxes are already labelled
`(x,y,z)`, so this is not a new capability being added ahead of demand — it is the half of a
shipped promise that is currently missing (§0.2). Everything else in this document can be built and
tested incrementally; this cannot be deferred past §7, because §7's `Enter` is what first feeds a
user-typed `z` to the parser.

Keep the existing two-argument signature as an overload so `FunctionRenderer` (three call sites,
`FunctionRenderer.cs:87`, `88`, `108`) needs no edit at all. Blast radius: one file.

```csharp
// Existing signature, preserved so FunctionRenderer and anything else that graphs z = f(x,y) is
// untouched. Vector fields are the only caller that needs three variables.
public static float EvaluateFunction(string function, float x, float y)
{
    return EvaluateFunction(function, x, y, 0f);
}

public static float EvaluateFunction(string function, float x, float y, float z)
{
    // ... the existing body, unchanged except for the two edits below ...
}
```

Two edits inside the body:

1. **Thread `z` through all four recursive calls** — `FunctionEvaluator.cs:28` (parenthesised
   sub-expression) and lines `40`, `45`, `50` (the `cos` / `sin` / `tan` arguments). Missing one of
   these is a silent bug, not a compile error: it will resolve to the two-argument overload and
   quietly evaluate `z` as `0` inside parentheses only. Grep for `EvaluateFunction(insideParenthesis`
   and confirm you got all four.
2. **Add the variable branch** immediately after the `'y'` branch at `FunctionEvaluator.cs:69-73`:

   ```csharp
   else if (function[0] == 'z')
   {
       numbers.Add(z);
       function = function.Substring(1);
   }
   ```

   Position matters only in that it must come before the not-a-digit throw at lines 86–89. `z` is
   not a prefix of any function name (`cos`/`sin`/`tan`/`pi`/`e`), so there is no ambiguity with the
   cases above it, and the first-character dispatch at `FunctionEvaluator.cs:31` (`c`/`s`/`t` → trig)
   is untouched by a new letter that is none of those.

**What does not change.** `EvaluateInOrder` and `FindInnerExpression` take no variables, so they
need no edit — the whole change is the signature, four call sites and one `else if`. Grep confirms
the complete call graph: four recursive calls inside `FunctionEvaluator` (lines 28, 40, 45, 50) and
three external ones, all in `FunctionRenderer` (lines 87, 88, 108), all of which keep resolving to
the two-argument overload.

**One forward-looking trap.** The two-argument overload passes `z = 0` silently. That is correct
today, because the *graphing* keyboard has no `z` key — a `z` cannot reach `FunctionRenderer` from
the UI. If a `z` key is ever added to `Graphing Keyboard.prefab`, `z = f(x,y,z)` would quietly
evaluate every `z` on the right-hand side as `0` instead of erroring. If that day comes, delete the
overload and fix the three call sites; the compiler will find them.

---

## 6. `VectorFieldRenderer` — sampling, the axis flip, the auto scale

One component, used on **both** the local prefab and the networked prefab — the same way
`FunctionRenderer` is on both `Graph.prefab` and `Network Graph.prefab`. It owns the arrows and
nothing else; it knows nothing about Netcode.

Its public fields are read straight back off the component by the late-join replay
(`NetworkLineDrawer.LateSyncLinePointsServerRpc`), exactly as `FunctionRenderer.function` / `xmin` /
`ymax` are at `NetworkLineDrawer.cs:44-54`. Keep them public and serialized.

`Assets/Scripts/VectorFieldRenderer.cs`:

```csharp
using System;
using System.Collections.Generic;
using UnityEngine;

// A 3D vector field, drawn as one Arrow.prefab per lattice point, where the lattice is every
// `stride`-th integer measured from the ORIGIN -- multiples of 2 by default, so 125 arrows over the
// +-5 box rather than 1331.
//
// AXIS CONVENTION -- the same trap as FunctionRenderer. This class talks in MATH coordinates
// (x right, y forward, z UP) because that is what the user typed and what GraphAxisControl labels,
// and Unity is y-up. Every conversion goes through ToLocalPoint/ToLocalDirection below and nowhere
// else. FunctionRenderer.cs:123 does the same swap inline for the same reason.
public class VectorFieldRenderer : MonoBehaviour
{
    public GameObject arrowPrefab;

    // What the user typed, and the bounds. Public and serialized because the late-join replay
    // reads them off the component -- see NetworkLineDrawer.LateSyncLinePointsServerRpc.
    public string fx = "0";
    public string fy = "0";
    public string fz = "0";
    public int min = -5;
    public int max = 5;

    // Sample every `stride`-th integer, ANCHORED ON THE ORIGIN rather than on `min`. With stride 2
    // over the +-5 box that is {-4, -2, 0, 2, 4} per axis: 5^3 = 125 arrows, one on every second
    // grid line, one at the dead centre, none on the outer edge. Stepping up from `min` instead
    // would give {-5, -3, -1, 1, 3, 5} -- 216 arrows, all on odd coordinates, nothing at the origin.
    // Sample() is where that is enforced; vectorFieldUpdates2.md 12.9 is why it matters.
    //
    // Serialized so it shows in the Inspector, but SetField overwrites it on every path that gives a
    // field its geometry, and the Inspector value is NOT the source of truth. This component sits on
    // two separate prefab assets -- the local copy and the networked twin -- and two hand-edited
    // ints would drift. LineDrawer.FieldStride is the source; the RPCs carry it.
    public int stride = 2;

    // World metres per graph unit. SetAxesAutoScale(min, max, ..., 1.2f, 1.2f, 1.2f) makes this
    // 1.2 / (max - min) = 0.12 for the default box, and LineDrawer passes the same number, so the
    // arrows land exactly on the grid the axes drew.
    public float unitsPerGraphUnit = 0.12f;

    // Multiplies every arrow. 1 means "the average arrow is one LATTICE STEP long" -- stride graph
    // units, 0.24 m at the defaults -- because autoScale below normalises the mean magnitude to
    // stride first. This is the value the A + joystick gesture drives and the only thing about a
    // field that changes after it is drawn.
    public float lengthScale = 1f;

    // Sized for the old 1331-arrow lattice, where anything thicker turned the box into a thicket.
    // At 125 arrows there is room to go thicker if the arrows read as wires on device; the authored
    // Arrow.prefab proportion would be 0.012 for a 0.24 m arrow. Cheap to try, so try it.
    public float arrowRadius = 0.006f;

    // Same cutoff and the same NaN rule as FunctionRenderer.cs:25 and 109-113, for the same reason:
    // a user can and will type tan(x) and hand you infinities.
    private const float Cutoff = 10000f;

    // The design target is 125 (section 2), so this is pure backstop -- it exists so that
    // experimenting with the bounds or dropping to stride 1 cannot hang the headset. It leaves
    // plenty of room for both: stride 1 over +-5 is 1331, stride 2 over +-12 is 2197.
    private const int MaxArrows = 2200;

    private readonly List<ArrowControl> arrows = new List<ArrowControl>();
    private Vector3[] samplePoints;    // graph space
    private Vector3[] sampleVectors;   // graph space
    private float autoScale = 1f;

    /// <summary>
    /// Throws InvalidOperationException with a user-facing message, the same contract
    /// FunctionRenderer.GenerateGraph has. MenuControl puts e.Message straight in the error label.
    /// </summary>
    public void SetField(string newFx, string newFy, string newFz,
                         int newMin, int newMax, int newStride,
                         float newUnits, float newLengthScale)
    {
        // A blank box is zero, not an error. EvaluateFunction("") throws "Possible missing number
        // in your function", which would make Fz mandatory the day it appears.
        fx = string.IsNullOrEmpty(newFx) ? "0" : newFx;
        fy = string.IsNullOrEmpty(newFy) ? "0" : newFy;
        fz = string.IsNullOrEmpty(newFz) ? "0" : newFz;
        min = newMin;
        max = newMax;
        stride = newStride < 1 ? 1 : newStride;
        unitsPerGraphUnit = newUnits;
        lengthScale = newLengthScale;

        Sample();
        Build();
    }

    /// <summary>
    /// The A + joystick gesture, and the networked echo of it. No re-sampling and no
    /// instantiation: the arrows are already there and already pointing the right way.
    /// </summary>
    public void SetLengthScale(float newLengthScale)
    {
        lengthScale = newLengthScale;
        if (samplePoints != null) Build();
    }

    private void Sample()
    {
        if (max <= min) throw new InvalidOperationException("Invalid bounds");
        if (stride < 1) stride = 1;

        // The lowest multiple of `stride` at or above min. This one line is the difference between
        // 125 arrows on even coordinates and 216 on odd ones.
        //
        // CeilToInt on a FLOAT divide, never integer division: C# truncates toward zero, so
        // (-5 / 2) * 2 == -4 (right) but (3 / 2) * 2 == 2, which is below min (wrong). The bug only
        // shows for a positive min, and the only bounds this feature can produce today are +-5 --
        // so integer division would pass every test in section 13 and fail the first time somebody
        // adds a bounds row. Magnitudes here are single digits, so float precision is not a concern.
        int first = Mathf.CeilToInt(min / (float)stride) * stride;
        int n = first > max ? 0 : (max - first) / stride + 1;
        if (n == 0)
        {
            throw new InvalidOperationException("No lattice points in that range");
        }

        long total = (long)n * n * n;
        if (total > MaxArrows)
        {
            throw new InvalidOperationException("That is " + total + " arrows. Use a smaller range.");
        }

        // Validate all three expressions once, up front, so a typo produces one clear message
        // instead of the first of 125 identical ones. Parse errors do not depend on the sample
        // point, so one probe at the origin catches every one of them -- including a `z` typed into
        // a build where section 5 was skipped.
        Probe("Fx", fx);
        Probe("Fy", fy);
        Probe("Fz", fz);

        samplePoints = new Vector3[total];
        sampleVectors = new Vector3[total];

        int i = 0;
        double magnitudeSum = 0.0;
        for (int gx = first; gx <= max; gx += stride)
        {
            for (int gy = first; gy <= max; gy += stride)
            {
                for (int gz = first; gz <= max; gz += stride)
                {
                    Vector3 v = new Vector3(
                        Clean(FunctionEvaluator.EvaluateFunction(fx, gx, gy, gz)),
                        Clean(FunctionEvaluator.EvaluateFunction(fy, gx, gy, gz)),
                        Clean(FunctionEvaluator.EvaluateFunction(fz, gx, gy, gz)));

                    samplePoints[i] = new Vector3(gx, gy, gz);
                    sampleVectors[i] = v;
                    magnitudeSum += v.magnitude;
                    i++;
                }
            }
        }

        // "Automatically scaled so that the average length of the arrows is 1 unit" -- one LATTICE
        // STEP, hence stride rather than 1f (section 2). Tying the target to stride keeps the look
        // identical at any density: the mean arrow always just reaches its neighbour. Change stride
        // to 1 and the arrows halve to match; nothing else needs touching.
        //
        // Computed here rather than sent over the wire: every client re-derives it from the same
        // strings, bounds and stride, so it is one less thing that can disagree between two
        // headsets. That reasoning is exactly why stride has to be on the wire -- a client sampling
        // a different lattice computes a different mean and draws different-length arrows from the
        // same field. See 12.9.
        float mean = (float)(magnitudeSum / i);
        autoScale = mean > 1e-6f ? stride / mean : 1f;
    }

    private void Build()
    {
        EnsureArrowCount(samplePoints.Length);

        for (int i = 0; i < samplePoints.Length; i++)
        {
            Vector3 v = sampleVectors[i];
            float lengthInGraphUnits = v.magnitude * autoScale * lengthScale;

            arrows[i].transform.localPosition = ToLocalPoint(samplePoints[i]);
            arrows[i].SetVector(ToLocalDirection(v),
                                lengthInGraphUnits * unitsPerGraphUnit,
                                arrowRadius);
        }

        for (int i = samplePoints.Length; i < arrows.Count; i++)
        {
            if (arrows[i].gameObject.activeSelf) arrows[i].gameObject.SetActive(false);
        }
    }

    private void EnsureArrowCount(int wanted)
    {
        // Pool rather than destroy-and-respawn: SetLengthScale runs every frame of the joystick
        // gesture, and instantiating 125 prefabs per frame is still not a thing.
        while (arrows.Count < wanted)
        {
            GameObject go = Instantiate(arrowPrefab, transform);
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;   // ArrowControl assumes the root is unscaled
            arrows.Add(go.GetComponent<ArrowControl>());
        }
    }

    // Math (x, y, z) -> Unity local. The shift matches GraphAxisControl.cs:273 and is (0,0,0) for
    // the symmetric bounds this feature uses today; it is here so that the day the vector page
    // grows a bounds row, the field does not silently drift off its own axes.
    //
    // Note that this centre and Sample()'s lattice anchor are two different things: the box is
    // centred on (max+min)/2, the lattice is anchored on the origin. They coincide for +-5 and only
    // because it is symmetric. Under asymmetric bounds the arrows would sit off-centre in the box --
    // which is correct (they are at whole multiples of stride) and will still look like a bug. 12.5.
    private Vector3 ToLocalPoint(Vector3 g)
    {
        float c = 0.5f * (max + min);
        return new Vector3(g.x - c, g.z - c, g.y - c) * unitsPerGraphUnit;
    }

    // Direction only -- no unitsPerGraphUnit here, the length is applied separately by SetVector.
    // A pure axis swap preserves magnitude, which is why the auto scale can be computed in graph
    // space and applied in world space without a correction.
    private static Vector3 ToLocalDirection(Vector3 v)
    {
        return new Vector3(v.x, v.z, v.y);
    }

    private static float Clean(float value)
    {
        if (float.IsNaN(value) || Mathf.Abs(value) > Cutoff) return 0f;
        return value;
    }

    // Says WHICH box is wrong. With one equation the graph page could get away with a bare message;
    // with three it cannot.
    private static void Probe(string label, string expression)
    {
        try
        {
            FunctionEvaluator.EvaluateFunction(expression, 0f, 0f, 0f);
        }
        catch (InvalidOperationException e)
        {
            throw new InvalidOperationException(label + ": " + e.Message);
        }
    }
}
```

---

## 7. `MenuControl` — the third equation box and `Enter`

All of this mirrors the `y` box that is already there. Line numbers are current.

**Fields** — beside `MenuControl.cs:81-87`:

```csharp
private static string zFunctionString = "";
private TextMeshPro zFunctionText;
private keyInfo ZFunctionKey;
```

`changingXFunction` is now a three-way choice, so replace it with an int in the same place. Keeping
a `bool` and adding a second one gives you a state that means nothing and a bug the first time both
are true:

```csharp
// 0 = Fx, 1 = Fy, 2 = Fz. Static for the same reason the strings are: which box you were typing
// into survives closing and reopening the page.
private static int changingFieldComponent = 0;
```

**`OpenVectorFieldMenu()`** (`MenuControl.cs:776-805`) — three additions:

```csharp
zFunctionText = background.Find("Equation z").GetComponent<TextMeshPro>();
ZFunctionKey  = background.Find("Function z").GetComponent<keyInfo>();
...
zFunctionText.SetText(zFunctionString);
...
changingFieldComponent = 0;
XFunctionKey.KeepOn();
YFunctionKey.TurnOff();
ZFunctionKey.TurnOff();
```

Keep the `KeepOn()` calls where they are, immediately after `Instantiate` and before the clone's
`Start()` runs — `vectorFieldUpdates.md` §11.2 explains why moving them breaks the highlight.

**The vector-page branch** (`MenuControl.cs:170-248`) — the three select handlers collapse into one
helper, `Back` and `Clear` and the fallthrough all need the third box, and there is a **new key** to
handle:

```csharp
else if (currentPointer.currentLetter == "Function Name")        // Fx
{
    SelectFieldComponent(0);
}
else if (currentPointer.currentLetter == "Function Name y")      // Fy
{
    SelectFieldComponent(1);
}
else if (currentPointer.currentLetter == "Function Name z")      // Fz -- see 0.1
{
    SelectFieldComponent(2);
}
else if (currentPointer.currentLetter == "Back")
{
    string s = CurrentFieldString();
    if (s.Length > 0) SetCurrentFieldString(s.Remove(s.Length - 1));
}
else if (currentPointer.currentLetter == "Clear")
{
    xFunctionString = "";
    yFunctionString = "";
    zFunctionString = "";
    xFunctionText.SetText("");
    yFunctionText.SetText("");
    zFunctionText.SetText("");
    errorText.SetText("");
    SelectFieldComponent(0);
}
...
else   // every other key appends to the selected box
{
    SetCurrentFieldString(CurrentFieldString() + currentPointer.currentLetter);
}
```

```csharp
private void SelectFieldComponent(int which)
{
    changingFieldComponent = which;
    XFunctionKey.TurnOff();
    YFunctionKey.TurnOff();
    ZFunctionKey.TurnOff();
    if (which == 0) XFunctionKey.KeepOn();
    else if (which == 1) YFunctionKey.KeepOn();
    else ZFunctionKey.KeepOn();
}

private string CurrentFieldString()
{
    if (changingFieldComponent == 0) return xFunctionString;
    if (changingFieldComponent == 1) return yFunctionString;
    return zFunctionString;
}

private void SetCurrentFieldString(string s)
{
    if (changingFieldComponent == 0)      { xFunctionString = s; xFunctionText.SetText(s); }
    else if (changingFieldComponent == 1) { yFunctionString = s; yFunctionText.SetText(s); }
    else                                  { zFunctionString = s; zFunctionText.SetText(s); }
}
```

> **The `z` key needs no branch of its own, and already has none** — it is a variable, so falling
> through to the `else` and appending the literal `z` to the equation is exactly right. It is in the
> prefab now (§0.2) and it already works: press it today and a `z` lands in the selected box. That
> is the one case where `vectorFieldUpdates.md` §11.1's "every new key needs a branch" does not
> apply. Everything else you add to this page still does.
>
> What is *not* already working is what happens to that `z` next. Until §5 lands, the `Enter` below
> hands it to a two-variable parser and the user gets `Fx: Function couldn't find the first number.`
> — see §0.2 for why this is only a problem from the moment you write this handler.

**`Enter`** — replace the placeholder at `MenuControl.cs:522-530`:

```csharp
if (pressedKey.keyName == "Enter" && vectorOpen)
{
    try
    {
        drawLine.DrawVectorField(xFunctionString, yFunctionString, zFunctionString);
        CloseMenu();
    }
    catch (InvalidOperationException e)
    {
        errorText.SetText(e.Message);
    }
}
```

**Draw first, close second, both inside the `try`.** This is the order the graph page uses
(`MenuControl.cs:559-568`) and the reason is not cosmetic: `CloseMenu()` destroys the menu, and
`errorText` is a component on it. Close first and a bad expression writes its message to a destroyed
label — no error, no field, nothing on screen. `DrawVectorField` destroys the half-built field and
rethrows before it sends anything over the wire (§8), so a failed `Enter` leaves no debris either
locally or on the network.

The three strings are **not** cleared by `Enter`. They are static, so reopening the page shows what
the user typed and they can iterate; `Clear` is the way to empty them.

---

## 8. `LineDrawer.DrawVectorField`

New field beside `LineDrawer.cs:27-29`:

```csharp
public GameObject vectorField;
```

New method, modelled line for line on `DrawFunction` (`LineDrawer.cs:335-363`):

```csharp
// Sizes must match the axes DrawLocalGraphAxes drops below: SetAxesAutoScale(-5, 5, ..., 1.2f)
// gives 1.2 / 10 = 0.12 world metres per graph unit. If you ever change one, change both, or the
// arrows come off the grid.
private const int FieldMin = -5;
private const int FieldMax = 5;
private const float FieldUnitsPerGraphUnit = .12f;

// Plot at multiples of 2 only: {-4, -2, 0, 2, 4} per axis, 5^3 = 125 arrows. This is the source of
// truth for the lattice -- it is passed to SetField and it goes over the wire, so the serialized
// `stride` on either prefab never decides anything. NOT a performance dial; changing it changes
// what everyone in the room sees.
private const int FieldStride = 2;

public void DrawVectorField(string fx, string fy, string fz)
{
    Vector3 center = myCam.position + myCam.forward.normalized * 1f + myCam.up.normalized * .5f;
    GameObject NewField = Instantiate(vectorField, Vector3.zero, Quaternion.identity);
    NewField.transform.SetParent(Drawings);
    try
    {
        NewField.GetComponent<VectorFieldRenderer>()
                .SetField(fx, fy, fz, FieldMin, FieldMax, FieldStride, FieldUnitsPerGraphUnit, 1f);
    }
    catch (InvalidOperationException e)
    {
        // Destroy and rethrow before anything is enqueued or sent. MenuControl catches this and
        // puts the message in the error label; the wire only ever carries validated expressions.
        Destroy(NewField);
        throw e;
    }
    UnpairedLines.Enqueue(NewField);
    NewField.transform.position += center;

    netLineDraw.CreateNetworkVectorField(myNetworkDrawingsObjectId, fx, fy, fz, center);

    // Reused verbatim. scaleZ true + bigScale false resolves to
    // SetAxesAutoScale(-5, 5, -5, 5, -5, 5, 1.2f, 1.2f, 1.2f) -- the same box Draw Grid makes --
    // and parenting to the field is what makes RemoveNetworkLine and Delete All take both away.
    DrawLocalGraphAxes(FieldMin, FieldMax, FieldMin, FieldMax, FieldMin, FieldMax,
                       true, .12f, .12f, .12f, NewField.transform, false);
}
```

**The order of those last three statements is the whole pairing contract**, and it is not obvious
from reading either file on its own. `NetLineControl.Start()` dequeues `UnpairedLines` on the owner
in spawn order (`NetLineControl.cs:15-19`), so the local enqueue order has to match the network
spawn order: **field, then axes**, on both sides. `DrawFunction` already depends on exactly this —
it enqueues the graph at line 358, fires the RPC at 360, and only then calls `DrawLocalGraphAxes`,
which enqueues the axes at line 370. Interleave anything else between them and every drawing that
client owns from then on is paired to the wrong object, silently.

Also add, for §10:

```csharp
// Bounds for the A + joystick gesture, in the same spirit as MinDrawingScale/MaxDrawingScale
// (LineDrawer.cs:37-38): a real room has walls, and there is no reset control.
public float MinVectorScale = 0.05f;
public float MaxVectorScale = 20f;
public float VectorScaleSpeed = 1f;
```

---

## 9. `NetworkLineDrawer` — the RPC pair and the late-join branch

New prefab field beside `NetworkLineDrawer.cs:12-17`:

```csharp
public GameObject NetworkVectorFieldPrefab;
```

The pair, modelled on `CreateNetworkGraph` / `CreateNetworkGraphServerRpc` /
`SetFunctionClientRpc` (`NetworkLineDrawer.cs:177-244`):

```csharp
public void CreateNetworkVectorField(ulong netDrawingsId, string fx, string fy, string fz, Vector3 center)
{
    CreateNetworkVectorFieldServerRpc(netDrawingsId, fx, fy, fz, center);
}

[ServerRpc(RequireOwnership = false)]
private void CreateNetworkVectorFieldServerRpc(ulong netDrawingsId, string fx, string fy, string fz,
                                               Vector3 center, ServerRpcParams rpcParams = default)
{
    GameObject NewField = Instantiate(NetworkVectorFieldPrefab, Vector3.zero, Quaternion.identity);
    NetworkObject netObj = NewField.GetComponent<NetworkObject>();
    netObj.SpawnWithOwnership(rpcParams.Receive.SenderClientId);

    if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netDrawingsId, out var networkDrawings))
    {
        NewField.transform.SetParent(networkDrawings.transform);
        UpdateParentClientRpc(netObj.NetworkObjectId, netDrawingsId);
    }

    netObj.GetComponent<VectorFieldRenderer>().SetField(fx, fy, fz, -5, 5, 2, .12f, 1f);
    NewField.transform.position += center;
    SetVectorFieldClientRpc(netObj.NetworkObjectId, fx, fy, fz, center);

    // Same call CreateNetworkGraphServerRpc makes at NetworkLineDrawer.cs:208, with the field's own
    // net id as the parent -- so the axes become a child of the field, which is what the delete
    // paths and the late-join replay both assume.
    CreateNetworkGraphAxesWithOwnerServerRpc(rpcParams.Receive.SenderClientId, netObj.NetworkObjectId,
                                             center, -5, 5, -5, 5, -5, 5, .12f, .12f, .12f, true, false);
}

[ClientRpc]
private void SetVectorFieldClientRpc(ulong netId, string fx, string fy, string fz, Vector3 center)
{
    if (IsServer)
    {
        return;
    }
    if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkField))
    {
        networkField.GetComponent<VectorFieldRenderer>().SetField(fx, fy, fz, -5, 5, 2, .12f, 1f);
        networkField.transform.position += center;
    }
}
```

The `if (IsServer) return;` guard is not optional and not defensive — the server already ran
`SetField` and already applied `center`, so without it the host's copy is offset twice.
`SetFunctionClientRpc` (`NetworkLineDrawer.cs:226-229`) has the same guard for the same reason.

**`-5, 5, 2, .12f` is hardcoded in both of those methods**, matching `LineDrawer`'s four constants.
Four literals in three places is the debt §12.5 already tracks; `stride` just joined it. If you
would rather not carry it, widen the RPC signatures to take min/max/stride/units from the caller —
the late-join RPC below already does exactly that, because it has to.

**The late-join branch.** This is the part that is easy to skip and expensive to skip. Insert into
`LateSyncLinePointsServerRpc` **before** the final `else` at `NetworkLineDrawer.cs:102`:

```csharp
else if (nextDrawing.tag == "VectorField")
{
    VectorFieldRenderer field = nextDrawing.GetComponent<VectorFieldRenderer>();
    LateSyncVectorFieldClientRpc(
        nextDrawing.GetComponent<NetworkObject>().NetworkObjectId,
        field.fx, field.fy, field.fz, field.min, field.max, field.stride,
        field.unitsPerGraphUnit, field.lengthScale,
        new ClientRpcParams
        {
            Send = new ClientRpcSendParams { TargetClientIds = new[] { rpcParams.Receive.SenderClientId } }
        });

    // The field's axes, exactly as the "Graph" branch replays a graph's axes at lines 64-80.
    GraphAxisControl axes = nextDrawing.transform.GetChild(0).GetComponent<GraphAxisControl>();
    LateSyncAxesClientRpc(
        nextDrawing.transform.GetChild(0).GetComponent<NetworkObject>().NetworkObjectId,
        axes.axesXMin, axes.axesXMax, axes.axesYMin, axes.axesYMax, axes.axesZMin, axes.axesZMax,
        axes.xIncrement, axes.yIncrement, axes.zIncrement, true, false,
        new ClientRpcParams
        {
            Send = new ClientRpcSendParams { TargetClientIds = new[] { rpcParams.Receive.SenderClientId } }
        });
}
```

```csharp
[ClientRpc]
private void LateSyncVectorFieldClientRpc(ulong netId, string fx, string fy, string fz,
                                          int min, int max, int stride,
                                          float units, float lengthScale,
                                          ClientRpcParams rpcParams)
{
    if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkField))
    {
        networkField.GetComponent<VectorFieldRenderer>()
                    .SetField(fx, fy, fz, min, max, stride, units, lengthScale);
    }
}
```

**This one reads `stride` off the live component rather than repeating the literal**, and so should
anything else that replays a field. It is the only path whose input is an object someone else drew,
possibly by a code path with different constants; hardcoding `2` here would silently re-sample a
stride-1 field onto the wrong lattice and hand the late joiner a field nobody else can see the same
way. Same argument as `min` and `max`, which the branch already reads off the component.

`lengthScale` travels in this RPC even though `NetVectorFieldControl` also carries it as a
`NetworkVariable`, and that is deliberate: at spawn the late joiner's field has no geometry yet, so
its `OnNetworkSpawn` can only cache the value. Passing it here makes the one call that gives the
field its geometry also give it the right scale, with no ordering race between the two.

Nothing needs to change in the delete paths. `RemoveNetworkLineServerRpc`
(`NetworkLineDrawer.cs:496-499`) and `DeleteAllLinesServerRpc` (`NetworkLineDrawer.cs:519-525`)
already despawn `GetChild(0)` when it is tagged `Axes`, and the field's axes are.

---

## 10. Scaling with A + joystick

### 10.1 `A` is already Re-align — resolve that first

`ClassroomAnchor.ReadReAlignInput()` (`ClassroomAnchor.cs:680-697`) fires `ReAlign()` on
`inputs.ButtonADown`, gated on `LineDrawer.currentAction == "listening"`. Its comment even says
*"ButtonA is otherwise unbound in this project"* — which stops being true here.

The gate does not save you. On the frame A goes down the user has not touched the joystick yet, so
`currentAction` is still `"listening"` and re-align fires. A co-located student starting a scale
gesture would get a cloud re-localization every time.

The fix is to make the two gestures distinguishable by *when* they resolve rather than by state:
**tap A = re-align; hold A and push the stick = scale.**

```csharp
// ClassroomAnchor, new field
private bool aHeldConsumed;

private void ReadReAlignInput()
{
    if (inputs == null)
    {
        GameObject go = GameObject.Find("Input Reader");
        if (go != null) inputs = go.GetComponent<InputReader>();
        if (inputs == null) return;
    }

    if (drawing == null) drawing = FindFirstObjectByType<LineDrawer>();

    // A is now two gestures: a tap re-aligns, a hold plus the left joystick scales vector fields
    // (LineDrawer's "scalingVectorField" state). Re-align therefore has to resolve on the RELEASE,
    // and it has to latch the fact that a scale happened -- by the frame A comes up, LineDrawer may
    // already have dropped back to "listening", so reading the state on the release frame is too
    // late. This class runs at [DefaultExecutionOrder(10)], after LineDrawer, so the state it reads
    // is this frame's.
    if (inputs.ButtonADown) aHeldConsumed = false;
    if (drawing != null && drawing.currentAction == "scalingVectorField") aHeldConsumed = true;

    if (!inputs.ButtonAUp) return;

    if (aHeldConsumed)
    {
        aHeldConsumed = false;
        return;
    }

    if (drawing != null && drawing.currentAction != "listening") return;

    ReAlign();
}
```

The `Re-align` key on both menus (`MenuControl.cs:590-598`) is untouched, so a student who cannot
find the tap still has a button.

### 10.2 The state-machine branch

`LineDrawer.Update()`'s `listening` block (`LineDrawer.cs:59-89`). Insert **immediately before** the
existing `leftJoystick[1] != 0` test at line 73 — order is the entire mechanism, since it is what
lets A claim the stick without taking line width away:

```csharp
else if (inputs.ButtonA && inputs.leftJoystick[1] != 0)
{
    currentAction = "scalingVectorField";
}
else if (inputs.leftJoystick[1] != 0)
{
    currentAction = "changingLineWidth";
}
```

And a new state, alongside `changingLineWidth` (`LineDrawer.cs:176-190`):

```csharp
else if (currentAction == "scalingVectorField")
{
    if (!inputs.ButtonA || inputs.leftJoystick[1] == 0)
    {
        currentAction = "listening";
    }
    else
    {
        // Multiplicative, so a push feels the same whether the arrows are currently tiny or huge --
        // the same reason the two-handed resize works on a ratio (LineDrawer.cs:267) rather than a
        // delta. At VectorScaleSpeed 1 a full deflection is about e per second; tune on device.
        ScaleVectorFields(1f + inputs.leftJoystick[1] * VectorScaleSpeed * Time.deltaTime);
    }
}
```

While this state is active, `MenuControl.Update()` early-returns (`MenuControl.cs:98-101`) and
`ClassroomAnchor` cannot re-align — both already gate on `currentAction == "listening"`. That is the
behaviour you want and it comes for free.

### 10.3 Replicating the scale

```csharp
// LineDrawer
public void ScaleVectorFields(float factor)
{
    for (int i = 0; i < Drawings.childCount; i++)
    {
        VectorFieldRenderer field = Drawings.GetChild(i).GetComponent<VectorFieldRenderer>();
        if (field == null) continue;

        float target = Mathf.Clamp(field.lengthScale * factor, MinVectorScale, MaxVectorScale);
        field.SetLengthScale(target);

        // Local copy first, networked twin second -- the dual-copy rule. pairedNetLineId is
        // stamped by NetLineControl.Start(); MoveNetworkLines resolves the twin the same way.
        netLineDraw.SetVectorFieldScale(
            Drawings.GetChild(i).GetComponent<LineControl>().pairedNetLineId, target);
    }
}
```

```csharp
// NetworkLineDrawer -- same shape as MoveNetworkLines (NetworkLineDrawer.cs:465-474)
public void SetVectorFieldScale(ulong netId, float scale)
{
    if (NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkField))
    {
        NetVectorFieldControl control = networkField.GetComponent<NetVectorFieldControl>();
        if (control != null) control.SetLengthScale(scale);
    }
}
```

`Assets/Scripts/NetVectorFieldControl.cs`:

```csharp
using Unity.Netcode;
using UnityEngine;

// The one thing about a vector field that changes after it is drawn: how long the arrows are.
//
// A NetworkVariable rather than the ServerRpc -> ClientRpc pair the rest of NetworkLineDrawer uses,
// because this value is driven by a joystick held down for seconds at a time. An RPC per frame is
// 72 messages a second per person scaling; a NetworkVariable is coalesced to the network tick. It
// is also the only shape that reaches somebody who joins mid-gesture, since Netcode ships the
// current value as part of initial synchronization.
public class NetVectorFieldControl : NetworkBehaviour
{
    // Owner-writable, like PlayerControls' head and hand positions: the person holding the joystick
    // owns the field they drew.
    private NetworkVariable<float> lengthScale = new NetworkVariable<float>(
        1f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    private NetworkVariable<float>.OnValueChangedDelegate lengthScaleHandler;
    private VectorFieldRenderer field;

    public override void OnNetworkSpawn()
    {
        field = GetComponent<VectorFieldRenderer>();

        // Read once AND subscribe. OnValueChanged does not fire for the value a late joiner
        // receives during initial synchronization -- seatControl.OnNetworkSpawn
        // (seatControl.cs:54-61) has the same comment for the same reason.
        //
        // Assigning the field rather than calling SetLengthScale: at spawn there is no geometry to
        // rebuild yet, and LateSyncVectorFieldClientRpc carries the scale alongside the functions.
        field.lengthScale = lengthScale.Value;

        lengthScaleHandler = (oldVal, newVal) => field.SetLengthScale(newVal);
        lengthScale.OnValueChanged += lengthScaleHandler;
    }

    public override void OnNetworkDespawn()
    {
        // NetworkReconnectHandler restarts the client on any dropped connection, which despawns and
        // respawns everything. Without this the handler list grows by one per reconnect.
        if (lengthScaleHandler != null)
        {
            lengthScale.OnValueChanged -= lengthScaleHandler;
            lengthScaleHandler = null;
        }
    }

    public void SetLengthScale(float newScale)
    {
        if (!IsOwner) return;
        lengthScale.Value = newScale;
    }
}
```

---

## 11. Performance — the even lattice bought most of the headroom back

The multiples-of-2 lattice cuts 1331 arrows to 125, a **90.6% reduction**, and it takes this section
from "the number that decides whether this ships" to "comfortable, with a caveat about class size".
The arithmetic is still worth running, because two of the conclusions changed.

| | per arrow | × 125 (±5, stride 2) | × 2 copies on the author's headset | *was, at stride 1* |
| --- | --- | --- | --- | --- |
| GameObjects | 5 | 625 | 1,250 | *13,310* |
| MeshRenderers | 3 | 375 | 750 | *7,986* |
| CapsuleColliders (as authored) | 3 | 375 | 750 | *7,986* |

**The author still renders the field twice.** That is the dual-copy architecture, not a bug: the
local copy and the networked twin occupy the same world position, and both `Drawings.prefab` and
`Network Drawings.prefab` serialize `m_IsActive: 1`. Every drawing in this project already costs its
author double — it is simply no longer alarming here.

**The real budget is the classroom, not the field.** A single field is cheap; a room where everyone
has drawn one is not, and nothing caps the number of fields. Relay is allocated for 12, and each
student's field replicates to every headset:

Count copies, not fields: the teacher's own field is on their headset twice, everyone else's once.

| fields drawn | copies on the teacher's headset | arrows | MeshRenderers |
| --- | --- | --- | --- |
| the teacher's alone | 2 | 250 | 750 |
| 6 students + the teacher | 8 | 1,000 | 3,000 |
| 12 students + the teacher | 14 | 1,750 | 5,250 |

So a full class of vector fields costs roughly **two-thirds** of what a *single* field cost at the
old density (2,662 arrows, 7,986 renderers). That is the number to keep in mind, and it is the
reason to do the free work below even though one field would survive without it.

Do these regardless — they are free and they are in §3:

1. **Strip the colliders** (§3.2 step 1). −750 physics bodies per field.
2. **GPU instancing on one shared arrow material** (§3.2 step 3). Collapses the draw calls; the
   per-renderer culling cost stays. This matters more, not less, once a room holds a dozen fields
   that all share the material.
3. **Shadows off** (§3.2 step 5).
4. **Combine the two head cylinders into one mesh** at author time — now optional. 3 renderers → 2
   per arrow, −250 renderers per field on the author's headset. Costs nothing at runtime because the
   head is rigid by design, so still worth doing if you are in the prefab anyway.

Then **measure on device before calling it done**, with two clients so the twin is real, and with
more than one field in the room. If it does not hold 72 Hz:

- **`stride` is no longer the knob it was.** It is now a design decision that everyone in the room
  shares (§2, §12.9), and over ±5 the next step up is coarse: stride 3 or 4 both collapse to
  `{-3, 0, 3}` / `{-4, 0, 4}` — 27 arrows, three per axis, which no longer reads as a field. Shrink
  the box before you coarsen the lattice.
- **Hide the networked twin on the owner.** Halves the author's cost. Left out of this pass because
  `NetLineControl.SyncLinePointsServerRpc` (`NetLineControl.cs:51`) and
  `SyncTransformsClientRpc` (`NetLineControl.cs:89`) both re-enable the parent, and untangling that
  is its own change.
- **The escape hatch: bake the whole field into one mesh.** This is what `PipeRenderer` and
  `FunctionRenderer` already do, and it is what this codebase would do if the arrow were not a
  prefab. An 8-sided shaft plus head is roughly 40 vertices, so 125 arrows is about **5k vertices** —
  nowhere near the 65,535 16-bit index limit, where 1331 arrows was at 53k and uncomfortably close.
  One renderer, one draw call, per field. `ArrowControl`, `MenuControl`, `LineDrawer`, the RPCs and
  the scaling all stay exactly as written; only `VectorFieldRenderer.Build()` changes. **At 125
  arrows this is almost certainly unnecessary** — but keep the arrow-placement maths separable from
  the arrow-instantiation maths while writing `Build()` anyway, because the classroom table above is
  the case that would send you back here.

---

## 12. Landmines

### 12.1 A new tag with no branch breaks late-join for the entire room

`LateSyncLinePointsServerRpc` walks every child of every `Drawings`-tagged container and dispatches
on tag: `"Graph"`, `"Axes"`, and then an **unguarded `else`** that does
`GetChild(i).GetComponent<PipeRenderer>()` and immediately reads `.positionCount`
(`NetworkLineDrawer.cs:102-115`). A `Network Vector Field` with no branch lands there, gets `null`,
and throws inside the ServerRpc — **before** the loop has replayed the drawings that come after it.
The new joiner ends up with a partial room and the log line is a `NullReferenceException` in a
network callback, which is nowhere near the code you changed.

This is the single most expensive mistake available in this task. Write §9's branch in the same
commit as §3.1's tag.

### 12.2 Every direct child of `Drawings` must have a `LineControl`

`LineDrawer.cs:171` (B-button delete) and `LineDrawer.cs:293` (two-handed resize) both do
`GetComponent<LineControl>().pairedNetLineId` with no null check. `Graph.prefab` and
`Graph Axis.prefab` both carry one with an empty `materials` array purely to satisfy this. So must
`Vector Field.prefab` (§3.3). The symptom is a `NullReferenceException` the first time anybody grips
both controllers after drawing a field — which is nowhere near the field.

### 12.3 Arrows must not be tagged `Line`

`GrabControl.OnTriggerEnter` (`GrabControl.cs:14-18`) walks `currentObject.parent` upward until the
parent is named `Drawings`, `Right Grabber` or `Left Grabber`, with no null guard. Tagging arrows
`Line` also means 125 grabbable objects and 375 colliders per field. Leave them untagged and
colliderless;
a vector field is moved and resized as part of the whole `Drawings` tree, which the two-handed
resize already does uniformly.

### 12.4 The axis flip is in two places and both must agree

`ToLocalPoint` and `ToLocalDirection` both map math `(x, y, z)` to Unity `(x, z, y)`. Flip only the
points and the arrows sit on the right grid pointing the wrong way; flip only the directions and
they point correctly from the wrong places. Neither produces an error, and both look plausible
until you check a field you know — `F = (1, 0, 0)` must give arrows all pointing along the labelled
`x` axis, `F = (0, 0, 1)` must give arrows all pointing at the ceiling.

### 12.5 The bounds are symmetric today, and two separate things are hidden by it

`GraphAxisControl.SetAxesAutoScale` centres its geometry with a shift of `-(max+min)/2` per axis
(`GraphAxisControl.cs:273`), which is `0` for ±5. `ToLocalPoint` applies the same shift so it stays
correct if the vector page ever grows a bounds row. If you add that row, add it to
`DrawVectorField`, `CreateNetworkVectorFieldServerRpc`, `SetVectorFieldClientRpc` and the
`DrawLocalGraphAxes` / `CreateNetworkGraphAxesWithOwnerServerRpc` calls **together** — five call
sites, all currently hardcoded to `-5, 5` (and now `2` for the stride in the three that take one).
And keep the box a cube: `unitsPerGraphUnit` is one number, and a non-cube box would need three,
which would shear every vector.

**The even lattice adds a second thing that symmetry is hiding.** The box is centred on
`(max+min)/2`; the lattice is anchored on the **origin** (§6, §12.9). For ±5 those coincide. For,
say, `0 … 7` they do not: the box centre is 3.5, and the arrows land on `0, 2, 4, 6` — correct, but
visibly bunched toward the low end with a two-unit gap at the top. That is inherent to "plot at
multiples of 2" and is not a bug to fix; it is a thing to have decided about before the bounds row
exists, because the alternative (anchor the lattice on `min`) throws away the property that an
arrow always sits at the origin.

### 12.6 `UnpairedLines` order

Covered in §8, repeated because it is silent: local enqueue order must equal network spawn order,
field then axes, and nothing may enqueue between them.

### 12.7 `keyInfo.KeepOn()` position

`alwaysOn: 1` makes `ChangeToOnMaterial()` a no-op (`keyInfo.cs:48-55`) and `keyInfo.Start()` sets
`currentMaterial` without assigning it to the renderer (`keyInfo.cs:19-27`). The `KeepOn()` calls in
`OpenVectorFieldMenu` work because they run between `Instantiate` and the clone's `Start()`. Adding
`ZFunctionKey.TurnOff()` there is safe; moving any of them later is not.
`vectorFieldUpdates.md` §11.2 has the full explanation.

### 12.8 A `MonoBehaviour` on both a local and a networked prefab is fine; a `NetworkBehaviour` is not

`VectorFieldRenderer` is a plain `MonoBehaviour` for the same reason `FunctionRenderer` is — it goes
on both prefabs. Keep every Netcode concern in `NetVectorFieldControl`, which exists only on the
networked prefab. Putting the `NetworkVariable` on the renderer would make the local copy a
`NetworkBehaviour` with no `NetworkObject`, which logs a warning per instance and never syncs.

### 12.9 `stride` is on two prefabs, and the Inspector must never be the one that decides

This is §12.8's problem wearing different clothes. `VectorFieldRenderer` sits on **two separate
prefab assets** — `Vector Field.prefab` and `Network Vector Field.prefab` — so a serialized field is
serialized *twice*, and the two values are edited by hand in two Inspectors. Everything else on the
component is overwritten by `SetField` on every path that produces geometry, which is why nothing
else has this problem. `stride` must be too.

If the two ever disagree, the failure is quiet and it is not just cosmetic:

- The author's local copy samples one lattice and everyone else's copy samples another, so the same
  field is drawn at two different densities in the same room and the author is the only person who
  cannot see it.
- Worse, `autoScale` is computed from the **mean magnitude over the sampled points** (§6), so a
  different lattice gives a different mean and therefore a different *length* for every arrow — not
  just extra arrows. The two copies overlap in space and disagree about magnitude, which is the one
  thing a vector field is for.

The fix is structural, not vigilance: `stride` is a `SetField` parameter, sourced from
`LineDrawer.FieldStride` (§8), carried by the RPCs (§9) and read off the component by the late-join
replay. The serialized default is documentation. If you find yourself typing a stride into an
Inspector, you are about to reintroduce this.

### 12.10 The origin is now always a sample point

An even lattice always contains `(0, 0, 0)`; the odd one it replaced never did. Fields with a
singularity at the origin — `1/r²`, `(x,y,z)/r³`, anything with `x`, `y` or `z` in a denominator —
are therefore now guaranteed to be evaluated exactly where they blow up. `Clean` already handles it
(`float.IsNaN` catches `0/0`, the ±10000 cutoff catches `1/0` → `Infinity`), and `minVisibleLength`
hides the resulting zero-length arrow, so there is nothing to write. Two things to know anyway: the
zeroed sample is included in the mean, pulling `autoScale` down by well under 1% at 125 samples; and
the missing arrow at the dead centre of the box is **correct output**, not the symptom §13 tells you
to look for. Use a constant field to check the lattice.

---

## 13. Test plan

**13.1 Before you start — clear the existing debt.** Run `vectorFieldUpdates.md` §12 steps 1–9. The
Vector Fields page compiles but has never been run; you do not want to be diagnosing its bugs and
yours at the same time.

**In the Editor** (host from `OpeningScene` with an empty room code — `SecondScene` cannot be played
standalone, `Network Manager` reaches it through `PersistentObject`):

1. `Menu Manager`, `Scene Two Manager` and `Network Line Draw` all show their new slots filled.
2. `Draw Function` → `Vector Fields`. Tap `Fx(x,y,z)=`, `Fy(x,y,z)=`, `Fz(x,y,z)=` in turn — the
   highlight moves to the tapped key and to that key only. This is §0.1's regression check and it
   fails loudly if the `keyName` fix was missed. **It is the one item in §3.6 still outstanding, so
   expect this to fail on the first run.**
3. **The `z` key types.** With `Fx` selected, press `z` — `Row3`, immediately right of `x`. A `z`
   appears in the `Fx` box, and `Back` removes it. Nothing dispatches on this key; it falls through
   `MenuControl.cs:234-246` and appends its `keyName` verbatim, so what this actually checks is that
   the key carries `keyName: z` and not a leftover from whatever it was duplicated from.
4. **Count the lattice.** `Fx = 1`, `Fy` and `Fz` blank, `Enter`. Expect **125 arrows**, all
   pointing along the labelled `x` axis, all the same length. Then check where they are, because
   this is the check nothing else makes:
   - **5 arrows along each axis** — not 6, not 11.
   - **one arrow at the dead centre** of the box.
   - **none on the outer edge**: the outermost arrows sit one grid square inside the ends of the
     axes.
   - arrows land on **every second grid line** (the grid is one line per graph unit,
     `GraphAxisControl.cs:38-48`).

   Six per axis, arrows sitting exactly on the ends of the axes, and a hole at the centre means
   `Sample()` anchored the lattice on `min` instead of on the origin (§6, §12.9). From across the
   room the two are indistinguishable. Use a constant field for this — anything that vanishes at the
   origin hides the centre check (§12.10). Constant `Fx` pointing along labelled `x` is also §12.4's
   first half.
5. `Fz = 1` only → all arrows point at the ceiling. Second half of §12.4.
6. **Mean length.** Still on `Fx = 1`, where every arrow *is* the mean: each arrow should span
   exactly one lattice step — tail on its own grid intersection, apex on the next arrow's. If they
   reach only halfway, `autoScale` is still `1f / mean` instead of `stride / mean` (§2, §6).
7. `Fx = 0-y`, `Fy = x`, `Fz = 0` → a swirl about the vertical axis, arrows growing outward, nothing
   drawn at the centre column (`minVisibleLength`).
8. **`z` is threaded.** `Fx = z`, `Fy` and `Fz` blank → the field changes with height, and is
   invisible on the whole `z = 0` plane. This is the check that §5 landed, and it is the one that
   fails if you missed one of the four recursive calls: try `Fx = (z)` too, which routes through
   `FunctionEvaluator.cs:28`, and `Fx = sin(z)`, which routes through line 45. Missing a call is not
   an error — those two would silently evaluate `z` as `0` and draw nothing at all while `Fx = z`
   worked perfectly.
   *Before §5 lands, all four of these produce `Fx: Function couldn't find the first number.  …` in
   the error label* — which is §0.2's symptom, and confirms in passing that §6's `Probe` names the
   right box.
9. `Fx = 2**3` → the error label reads `Fx: ...`, the menu stays open, no field is drawn and nothing
   is left in the scene. Then fix the typo and `Enter` — it draws. This is §7's draw-then-close
   check.
10. Reopen the page after a successful draw — all three strings are still there.

**On a headset, single user:**

11. Frame time with one field visible, then two, then as many as you have patience to draw. §11's
    **classroom** table is the case that decides this, not the single-field row — and `stride` is no
    longer the escape hatch it was, so if the number is bad, find out now.
12. Tap `A`. Re-align fires (or reports no anchor). Nothing scales.
13. Hold `A`, push the left stick up. The arrows grow and keep growing while you hold. Release. **No
    re-align fires.** §10.1.
14. Push the left stick with `A` **not** held — line width still changes. §10.2's ordering check.
15. Hold `A` and push down until the arrows stop shrinking — `MinVectorScale`. Then up until they
    stop growing — `MaxVectorScale`.
16. Grip both controllers and resize. The whole field scales with everything else, arrowheads
    included, and nothing throws — §12.2.
17. `B` deletes the field and its axes together. `Delete All` on the teacher's menu does too.

**Two clients** (host in the Editor, join from a device build — there is no ParrelSync in this repo):

18. Draw a field on the client. It appears on the host, same world position, **same number of arrows
    and same arrow lengths** — count them. Unequal counts or uniformly different lengths is §12.9,
    and it is the only test that catches a stride that did not travel.
19. Scale it on the client. The host's copy follows live.
20. Scale it on the host. Nothing happens to the client's copy, and no error — write permission is
    `Owner`. If you want the teacher to be able to rescale a student's field, that is a real feature
    and it is in §14.
21. **Join a third client after a field exists**, and again *during* a scale gesture. They see the
    field, its axes, the right number of arrows and the current scale. This is §12.1's check, and it
    is the one that fails catastrophically — watch the new client's log for a
    `NullReferenceException`, and check that the *other* drawings in the room replayed too.
22. Pull the host's network cable for three seconds so `NetworkReconnectHandler` restarts the
    client. The field survives, the scale survives, and `OnNetworkDespawn` unsubscribed
    (do it twice and watch for double-applied scale changes).

---

## 14. Not in this pass

- **Bounds for the field.** Hardcoded ±5 in five places (§12.5). The vector keyboard has no bounds
  section; the graph keyboard's is a whole sub-tree at `Background`/`Bounds`. Read §12.5's second
  half first — asymmetric bounds interact with the origin-anchored lattice.
- **A density control.** `stride` is a constant in `LineDrawer` (§8). Exposing it to the user means
  a keyboard widget *and* keeping it on the wire (§12.9) — the plumbing for the second half is
  already written, so this is a UI job, not a networking one. Worth doing only alongside the bounds
  row; the two are the same conversation.
- **Colour.** Every arrow is one material. Colour-by-magnitude is the obvious next thing and
  `FunctionRenderer` already shows the pattern — it feeds `_TopHeight` / `_BottomHeight` to an
  instanced material (`FunctionRenderer.cs:151-152`). Per-arrow colour needs a
  `MaterialPropertyBlock` or vertex colours, not 125 materials.
- **Teacher override of a student's field scale.** Needs write permission `Server` plus a ServerRpc,
  or a second server-owned multiplier. Decide whether it should be a teacher control at all first.
- **Field lines / streamlines.** `PipeRenderer` already draws swept tubes from a point list, so an
  integrator would be a small amount of new code and a large amount of new UI.
- **Hiding the networked twin on the owner** — §11.
- **`CLAUDE.md`.** When this lands, the *Graphing* section needs four edits: `FunctionEvaluator`'s
  description says it handles "the variables `x` and `y`" and will handle `z`; the vector keyboard's
  "two equation boxes" are now three; the `Enter`-is-a-placeholder sentence goes away; and the field
  itself — 125 arrows on an even lattice — needs describing. *Conventions that break silently* needs
  the `VectorField` tag and the "every child of `Drawings` needs a `LineControl`" rule. The
  *Colocation* section's "`Re-align` … on `ButtonA`" line becomes "on a **tap** of `ButtonA`".

---

## 15. Checklist

Prefabs and settings

- [x] `Function z`'s `keyName` changed to `Function Name z` (§0.1)
- [x] `z` key added; `Fx`/`Fy`/`Fz` labels changed to `(x,y,z)` — key is the last child of `Row3` (§3.6)
- [x] `VectorField` tag added to `TagManager.asset` (§3.1)
- [x] `Arrow.prefab`: colliders removed, `ArrowControl` added and wired, material reassigned to `white.mat` + instancing enabled on it, shadows off — head left as authored (§3.2)
- [x] `Vector Field.prefab` created — tag `Line`, `VectorFieldRenderer` + `LineControl` with empty `materials` (§3.3)
- [x] `Network Vector Field.prefab` created — tag `VectorField`, `VectorFieldRenderer` + `NetworkObject` + `NetLineControl` + `NetVectorFieldControl` (§3.4)
- [x] Registered in `DefaultNetworkPrefabs.asset`; both new slots filled in `SecondScene` (§3.5)
- [ ] **Open the project once in the Editor** so Unity regenerates `GlobalObjectIdHash` on `Network Vector Field.prefab` — both new prefabs and their `.meta` files were hand-authored, and the hash in the file is a placeholder

Code

- [x] `ArrowControl.cs` (§4) — *deviation*: roll reference is `Cross(up, dir)`, see the status header
- [x] **`FunctionEvaluator`: 3-arg overload, `z` branch, all four recursive calls threaded (§5)**
- [x] `VectorFieldRenderer.cs` (§6), with the lattice **anchored on the origin** and `stride` as a `SetField` parameter
- [x] `MenuControl`: third box, `changingFieldComponent`, `SelectFieldComponent`, `Enter` (§7)
- [x] `LineDrawer.DrawVectorField` — `FieldStride = 2`, enqueue order field-then-axes (§8)
- [x] `NetworkLineDrawer`: prefab field, RPC pair **carrying `min`/`max`/`stride`/`units`**, **`"VectorField"` late-join branch**, `FindAxesChild` (§9)
- [x] `ClassroomAnchor.ReadReAlignInput` moved to `ButtonAUp` with the `aHeldConsumed` latch (§10.1)
- [x] `LineDrawer`: `scalingVectorField` state inserted *before* `changingLineWidth` (§10.2)
- [x] `NetVectorFieldControl.cs` + `LineDrawer.ScaleVectorFields` + `NetworkLineDrawer.SetVectorFieldScale` (§10.3)

Verification — **none of this has been done**

- [ ] `vectorFieldUpdates.md` §12 run first (§13.1)
- [ ] Editor: steps 1–10, **including the lattice count (step 4)** and both axis-flip and `z`-threading probes
- [ ] Device, one user: steps 11–17, with a frame-time number written down against §11's *classroom* row
- [ ] Device, two users: steps 18–22, **including the arrow count on step 18**, the late joiner and the reconnect
- [x] `CLAUDE.md` updated (§14)

Note for §13 step 2: it says to expect the `Fx`/`Fy`/`Fz` highlight test to fail on the first run
because §0.1 was outstanding. It is fixed now, so that step should **pass**.
