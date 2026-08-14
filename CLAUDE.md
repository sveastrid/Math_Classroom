# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project

Multiplayer **mixed-reality** math classroom for Meta Quest. Students and a teacher share a room where they draw 3D shapes in the air with controllers and plot 3D function surfaces, with live voice chat. The drawings hang in the users' **real** room: the app renders on a transparent background and the Meta runtime composites passthrough underneath. People who are physically together can additionally be aligned to a shared spatial anchor, so they see the same curve in the same real place at arm's length.

- **Unity 6000.5.4f1** (exact version — `ProjectSettings/ProjectVersion.txt`), URP 17.5
- **Target**: Android / Quest, **ARM64 only** (`AndroidTargetArchitectures: 2`), IL2CPP, minSdk/targetSdk 34, HorizonOS SDK 60 → 205. Quest 2 / Pro / 3 / 3S; Quest 1 is dropped (no useful passthrough).
- **XR**: Meta XR Core SDK 205.0.0 (Meta scoped registry `https://npm.developer.oculus.com`) for passthrough and spatial anchors, running on the **Oculus XR Plugin 4.5.4** loader. There is no XR Interaction Toolkit — the rig, the input reading and the hand poses are all hand-rolled, which is why the Meta SDK could be added without re-platforming anything.
- **Networking**: Netcode for GameObjects 2.13.0 over Unity Relay (host/client, DTLS — no dedicated server) + Vivox 16.10.0 for voice.

## Build and test

All builds go through the Unity Editor (File > Build Settings, Android platform). There is no CLI tooling, package manifest script, or CI in this repo.

Three things must be right or the project will not open, compile, or build:

1. **Patch the Meta SDK**: `powershell -File Tools/MetaSdkPatch/Apply-MetaSdkPatch.ps1`. Meta XR Core SDK 205.0.0 does not compile on Unity 6000.5 — `SceneListenerNGO.cs` hits CS0619 on an obsolete `instanceId` — and the project drops into Safe Mode on open. The patch lands in the gitignored `Library/PackageCache`, so **re-run it after any fresh clone, deleted `Library/`, or package re-resolve**. It is idempotent. If Unity offers Safe Mode, take it: opening with unloadable scripts and then re-saving a scene strips the MR components off `XRRig`. See `Tools/MetaSdkPatch/README.md`, including when to delete it.
2. **Active Input Handling must stay "Input Manager (Old)"** (`Player > Other Settings`). The Meta SDK depends on `com.unity.xr.hands` → `com.unity.inputsystem`, and Unity flips the setting to "Both", which makes the Oculus XR Plugin refuse to build for Android. Unity then prompts to enable the new input backends on *every* Editor launch — **always answer No**; there is no "don't ask again". Nothing here uses the Input System: controllers arrive through `UnityEngine.XR.InputDevices` (an XR subsystem API, unaffected by the setting) and the keyboard fallback through the legacy `Input` class.
3. **Build scene order** (`ProjectSettings/EditorBuildSettings.asset`) must stay `Assets/Scenes/OpeningScene.unity` (index 0, the lobby) then `Assets/Scenes/SecondScene.unity`. `GameController` hard-codes `SceneManager.LoadScene("SecondScene")`.

Other notes:

- **No automated tests exist.** `com.unity.test-framework` is in `Packages/manifest.json`, but there are no test assemblies, no `Tests/` folders, and no `.asmdef` files anywhere in `Assets/`. All runtime code compiles into the default `Assembly-CSharp`. Adding a test suite means creating the assembly definitions first.
- **Testing without a headset**: `InputReader` falls back to keyboard input whenever no XR controller is detected, so the whole app is playable in the Editor. The mapping is documented at the top of `Assets/Scripts/InputReader.cs` — triggers are `.` (right) / `,` (left), grips are `P` / `Q`, face buttons are `A`/`B`/`X`/`Y`, joysticks are the arrow keys (right) and `UHJK` (left), joystick clicks are `I` (right — recenter) and `E` (left — clear the debug box), and `M`/`N` tilt the camera. Multiplayer paths still need two running clients.
- **Passthrough and colocation are inert in the Editor.** `ClassroomAnchor.AnchorsAvailable()` and `PlayerControls.ResolveGripCalibration()` both gate on `OVRManager.isHmdPresent`, so anchors, alignment, and colocated avatar visibility can only be exercised on device — and the interesting failures need *two* headsets standing in one physical room.
- `git` is not on `PATH` in the default PowerShell session on this machine; invoke it by full path or use a shell where it resolves.

## Architecture

### Session flow

`OpeningScene` is a lobby with a VR keyboard. `GameController.Update()` reads which key the pointer is touching and commits it on trigger press: first a room code, then a username. On the final Enter:

- **empty room code** → `RelayVivox.CreateRelay()` allocates a Relay slot for 12, gets a join code, `StartHost()`. This client becomes the **room owner** (teacher).
- **non-empty code** → `RelayVivox.JoinRelay()` → `StartClient()`. A bad code throws `RelayServiceException`, caught in `GameController.TryToJoinRelayVivox()` to re-prompt.

Vivox then joins a group audio channel named after the room code. The NetworkManager/RelayVivox object survives the scene load via `PersistentObject` (`DontDestroyOnLoad`). Everything else happens in `SecondScene`.

Room-owner status gates most UI: `MenuControl` opens `Menu1` for the owner and `Menu2` for students, and only the owner can assign seats, place the classroom anchor, or delete everyone's drawings.

### Mixed reality

Passthrough on Quest is a **compositor layer owned by the Meta runtime**, not a render feature. The app draws a genuinely transparent background and the runtime composites the camera feed *underneath* it — deleting the skybox on its own gives you a black background, not passthrough.

`PassthroughController` (on `XRRig` in **both** scenes) owns all of it:

- `EnsureOvrComponents()` provisions `OVRManager` and an underlay `OVRPassthroughLayer` **at runtime**. Neither is serialized into either scene today, so this method is not a fallback — it is what makes passthrough work at all.
- `SetPassthrough(on)` flips `OVRManager.isInsightPassthroughEnabled`, the layer's `enabled`, the camera between `SolidColor` (alpha 0) and `Skybox`, and `RenderSettings.skybox` between null and `Assets/Materials/Space.mat`.
- It also drives **boundaryless** mode (`OVRManager.shouldBoundaryVisibilityBeSuppressed`) so students can walk around the real classroom without the Guardian grid. This tracks the passthrough state deliberately: with the grid hidden, passthrough is the only thing warning a student about a wall, so the two must go off together.
- The on/off state is `static`, so a choice made in the lobby survives the scene load into `SecondScene`.

Several settings each silently destroy the alpha channel and must stay as they are: `Main Camera` clear flags `SolidColor` with `a: 0` in both scenes, no skybox material in either scene's lighting settings, and HDR off in the URP assets (`m_SupportsHDR: 0`). The active quality level is **High Fidelity** (`Assets/Settings/URP-HighFidelity.asset`).

The tracking origin is **floor/stage** (`OculusSettings.asset` `EnableTrackingOriginStageMode: 1`, `XRRig` `m_TrackingOriginMode: 2`), so `y = 0` is the real floor on every headset. Much of the seating and avatar arithmetic depends on that.

`MenuControl` has a working `Passthrough` key handler, but **no menu prefab actually contains that key** — run `Math Classroom > MR > Add Passthrough Key To Menus` to add it. Until then the app is passthrough-only (`startInPassthrough: 1`) with no in-app route back to VR.

### Colocation (shared spatial anchors)

Two people in the same real room should see the same drawing in the same real place, and each other's hands where their real hands are. People elsewhere are unaffected — and **nothing has to detect which is which**, because a shared anchor can only be localized by a headset that has actually mapped that physical space. `LocalizeAsync` returning false *is* the "this student is somewhere else" signal; that client silently keeps the old seated behaviour.

The design trick: **the shared virtual world never moves, only the local rig does.** Every stroke is world-space vertices baked into a mesh on an identity transform with a `MeshCollider` built from the same vertices, so moving the world would mean rebuilding every mesh and collider in the scene. Moving the rig costs one `SetPositionAndRotation` and leaves every existing world-space `NetworkVariable` and RPC payload physically correct with no change to the sync code.

1. The teacher's first recenter (`CameraController2.InitializePosition`, server only) triggers `ClassroomAnchor.PlaceClassroomAnchorOnce()`. Not any earlier: the world origin has no fixed relationship to the teacher's real room until they have been recentered onto their seat.
2. `ClassroomAnchor` creates an `OVRSpatialAnchor` at `(0,0,0)` on an **inactive** GameObject (so `OVRSpatialAnchor.Start()` cannot capture a pose before the transform is final), **saves** it — a share without a save silently produces nothing loadable — shares it to a fresh group `Guid`, and publishes both the group and the anchor UUID via `seatControl.PublishAnchorGroup`.
3. Clients get them as `NetworkVariable<FixedString64Bytes>` on `seatControl`, load the group, pick the anchor **by the published UUID** (never `unbound[0]` — being on the wrong anchor looks like working software and is worse than being unaligned), and `LocalizeAsync` with an 8 s timeout, retrying up to 5 times with `4s × n` backoff.
4. On success, `CameraController2.AlignRigToAnchor` moves the rig so the anchor lands back on the world origin. Yaw only — pitch or roll would tip the classroom off the real floor — plus the anchor's height, which replaces each headset's private estimate of where the floor is (a Quest 3 derives it from the depth sensor, a Quest 2 from boundary setup, and the difference used to go straight into every remote avatar and stroke). A disagreement beyond `MaxAnchorHeightDisagreement` (0.25 m) is treated as a tracking failure: hold the previous frame's pose rather than half-applying a correction.
5. **Alignment is re-derived every frame** (`ClassroomAnchor.HoldAlignment`), never snapshotted. The anchor's tracking-space pose is not a constant — the runtime recenters the tracking origin on its own and refines anchor poses as the room map improves, and each of those slides a one-shot alignment permanently out of the shared frame. That was the "sometimes the cones are right and sometimes they are not" bug (`fix2.md`). Alignment is also gated on `boundAnchor.IsTracked`, because `OVRSpatialAnchor` leaves a *stale* transform in place on a frame it cannot locate the space.

Consequences elsewhere:

- An aligned player loses joystick locomotion and the `M`/`N` tilt: moving the rig is precisely what alignment forbids. You walk instead, which is normal for colocated MR. Recenter (right joystick click) becomes "re-align".
- `PlayerControls.colocated` is an owner-written `NetworkVariable<bool>`, so `FindMySeatServerRpc` returns early for that player — they keep standing where their real body is, and their arc seat stays free for a remote student.
- `ApplyAvatarVisibility()` is the single place that decides whether a remote head and body render. **`ShowRemoteHeadAndBody` is currently `false`**, so they never render for anyone; the prefab also has them inactive so there is no first-frame flash. The colocation logic behind the switch is intact — it hides head and body only when `colocated.Value && CameraController2.LocalIsAligned`, i.e. only when the other person's *real* head is already visible through passthrough. The nametag always stays, and is driven from the networked `facePos`, not from a fixed height above the avatar root (under a floor-level origin the root is the user's feet and says nothing about how tall they are).
- Controls: `Re-align` on both menus and on a **tap** of `ButtonA` (`ClassroomAnchor.ReadReAlignInput`, resolved on `ButtonAUp` and gated on `LineDrawer.currentAction == "listening"`; a *hold* of `A` plus the left joystick is vector-field scaling instead, latched by `aHeldConsumed`), and `Place Room` on the teacher's menu only — it recenters and drops a brand new anchor under a brand new group UUID.
- `ColocationProbe` on `XRRig` is a **live diagnostic**, currently enabled in `SecondScene`. Once a second it logs rig/head/hand heights, the alignment flags, the bound anchor's UUID prefix, and a system-recenter count into the in-headset debug box. Untick it when you are done measuring — it logs forever and the box holds ten lines.

### Dual-copy drawing replication

This is the least obvious part of the codebase and the easiest to break. Every drawing exists **twice**: a local copy the author draws against with zero latency, and a networked twin that everyone else sees.

1. On join, `NetworkLineDrawer.OnNetworkSpawn()` calls `SpawnDrawingsObjectServerRpc` — the server spawns a per-client "Network Drawings" container owned by that client. All of that client's networked drawings are parented to it.
2. Finishing a stroke calls `CreateNetworkLine` → ServerRpc → server instantiates the prefab, `SpawnWithOwnership(sender)`, parents it, then ClientRpcs the point array and material index out.
3. **Local↔network pairing** is positional, not by ID: `LineDrawer` enqueues each new local line into `Queue<GameObject> UnpairedLines`, and the networked twin's `NetLineControl.Start()` dequeues on the owner and stamps `pairedNetLineId`. **This depends on network spawn order matching local enqueue order.** Every later move/delete resolves through `pairedNetLineId`, so anything that enqueues out of order silently mispairs drawings.
4. **Late joiners** are caught up by `LateSyncLinePointsServerRpc`, which walks every `"Drawings"`-tagged object and replays it to that one client via a targeted `ClientRpcParams`. Graphs replay as *function string + bounds*, not vertices — cheaper, and it re-derives the mesh client-side.

### Line geometry

`PipeRenderer` replaces Unity's `LineRenderer` with a procedural tube mesh — a 12-sided cylinder (`numSides`) swept along the point list with rounded caps, rotated segment-to-segment via `Quaternion.FromToRotation`. This exists so lines carry real `MeshCollider`s and can be physically grabbed. Colliders are only synced on demand via `SyncCollisionMesh()` (drawing sets `autoCreateCollider = false` and syncs once on release) — regenerating them every frame is a performance cliff.

`LineDrawer.Update()` is a state machine on the `currentAction` string: `listening`, `drawingRH`/`drawingLH`, `deletingLines`, `changingLineWidth`, `scalingVectorField`, `grabbingRH`/`grabbingLH`, `resizingDrawings`. `MenuControl.Update()` early-returns unless `currentAction == "listening"`, so menus and drawing are mutually exclusive, and `ClassroomAnchor` gates the re-align button the same way. Two-handed resize reparents the whole `Drawings` tree under `Middle` (the midpoint of both hands, maintained by `MiddleControl`) and scales by the ratio of hand distance, clamped to `MinDrawingScale`/`MaxDrawingScale` (0.05–5) — a real room has walls, and there is no "reset scale" control to get back from an unbounded scale.

### Graphing

- `FunctionEvaluator` — hand-written recursive expression parser, no library. Handles `+ - * / ^`, nested parens, `sin`/`cos`/`tan`, `p` for pi, `e`, and the variables `x`, `y` and `z`. There are **two overloads**: the three-argument one is the real parser and the two-argument one forwards to it with `z = 0`, so `FunctionRenderer` (which graphs `z = f(x,y)`) needed no edit. That silent zero is only safe because the *graphing* keyboard has no `z` key — if one is ever added, delete the overload and let the compiler find the three call sites. `EvaluateInOrder` applies precedence by repeatedly collapsing the highest-priority operator out of parallel number/operator lists. Its `InvalidOperationException` messages are user-facing — they surface directly into the VR menu's error text, so keep them plain-language.
- `FunctionRenderer` — samples a 101×101 grid (`numPoints = 100`) and builds the `z = f(x,y)` surface mesh. **Axis convention flips here**: this class treats z as vertical, but Unity's y is up, so vertices are written `new Vector3(xi, zi, yi)`. It also feeds `_TopHeight`/`_BottomHeight` to the material for height-gradient shading. NaN and values past a ±10000 cutoff clamp to 0.
- `GraphAxisControl` — axes as `PipeRenderer`s plus an 11×11 grid and TMP labels, handling the case where the origin falls outside the plotted range (axes snap to the nearest edge). `SetAxesAutoScale` fits into a fixed box (1.2 units, or 3 × 3 × 1.25 in "big" mode); `SetAxes` uses literal step sizes.
- `SphericalAxisControl` — the `Spherical` menu key. Three fixed axes with `theta=0` / `phi = 0` labels; `SetAxes()` takes no parameters, so there is nothing to replay but the centre.
- Everything spawned from a menu — graph, axes, spherical axes, plane — lands at the same place: 1 m in front of and 0.5 m above the caller's camera. `Draw Grid` spawns bare axes over ±5; `Plane` spawns `Plane.prefab`.
- **The graphing keyboard is a two-page notebook.** `Functions` opens `Graphing Keyboard.prefab` (one equation, bounds, step sizes); `Vector Fields` opens `Vector Fields Keyboard.prefab` (three equation boxes, `Fx(x,y,z)=` / `Fy(x,y,z)=` / `Fz(x,y,z)=`, an `x`/`y`/`z` variable key each, no bounds section). `MenuControl` now has three page flags — `deleteMenuOpen`, `vectorOpen`, `graphOpen` — dispatched in that order, and `CloseMenu()` owns clearing the last two. `OpenGraphMenu()` / `OpenVectorFieldMenu()` are the two entry points, and each lights its own "you are here" key with an explicit `KeepOn()` (`alwaysOn: 1` pins a key *off* otherwise — `keyInfo.Start()` sets `currentMaterial` without assigning it to the renderer, and `alwaysOn` makes `ChangeToOnMaterial()` a no-op). The vector page resolves its widgets with `Find(name)` rather than child indices, deliberately: it is new and will grow keys. Which of the three boxes the keys type into is `changingFieldComponent` (0/1/2, routed through `SelectFieldComponent`/`CurrentFieldString`/`SetCurrentFieldString`); what the user typed in each is `static`, so it survives page swaps and menu closes. **The three keys' `keyName`s are `Function Name`, `Function Name y` and `Function Name z`** — the first is *not* `Function Name x`, and it collides by name with the graphing keyboard's own function-select key. Nothing breaks because the two are dispatched in different branches, but do not "tidy" one without the other.

### Vector fields

`Enter` on the Vector Fields page calls `LineDrawer.DrawVectorField(fx, fy, fz)`, which is `DrawFunction` with the serial numbers filed off — same dual-copy shape, same `UnpairedLines` ordering contract (**field first, then axes, on both sides**), same shared axis set parented to the drawing so delete takes both away.

`VectorFieldRenderer` samples `F = (Fx, Fy, Fz)` on **every even lattice point** in ±5 — `{-4, -2, 0, 2, 4}` per axis, so **5³ = 125 arrows**, not 11³. The lattice is anchored on the **origin**, not on `min`: `Mathf.CeilToInt(min / (float)stride) * stride`, never integer division. It plants one `Arrow.prefab` per point and normalises the **mean** magnitude to one lattice step (`autoScale = stride / mean`), so the average arrow just reaches its neighbour. `min`/`max`/`stride`/`unitsPerGraphUnit` are all `SetField` parameters sourced from constants in `LineDrawer` and **carried by the RPCs** — the serialized values on the two prefabs are documentation. A stride that failed to travel would give two clients different arrow *counts* and, through the mean, different arrow *lengths*.

**The same axis flip as `FunctionRenderer`, in two places that must agree**: `ToLocalPoint` and `ToLocalDirection` both map math `(x, y, z)` to Unity `(x, z, y)`. Flip only the points and the arrows sit on the right grid pointing the wrong way; flip only the directions and they point correctly from the wrong places. Neither errors. `Fx = 1` must give arrows along the labelled `x` axis; `Fz = 1` must give arrows at the ceiling.

`ArrowControl` writes **only** `Shaft.localScale`, `Shaft.localPosition`, `Tip.localPosition` and the root rotation — never the tip's scale or rotation, so the head keeps its authored size and orientation at any length. Unity's built-in cylinder is 2 units tall, so `localScale.y` is a *half* length, and the shaft has to be pushed up by the same amount or every arrow is half-buried in its own lattice point. The head is **flat** (both cylinders lie in the arrow's local XY plane), so the *roll* decides whether it reads as a chevron or a hairline: the reference vector passed to `LookRotation` is `Cross(up, dir)`, which lands the head's plane in the vertical plane containing the arrow. Passing `Vector3.up` instead — the obvious thing — puts it flat and edge-on to anyone standing up.

Arrows are **untagged and collider-free** deliberately: tagging them `Line` would make 125 grabbable objects per field and send `GrabControl.OnTriggerEnter` walking parents. A field is moved and resized as part of the whole `Drawings` tree.

Because the field fills itself with arrow children *before* its axes are parented in, **the axes are the last child of a field and the first child of a graph**. `NetworkLineDrawer.FindAxesChild` searches by tag for exactly that reason, and the two delete paths and the late-join replay all go through it. Nothing may look the axes up by index.

**Live scaling**: hold `A` and push the left joystick to grow or shrink every field you own, for everyone. That is `LineDrawer`'s `scalingVectorField` state, tested one branch *before* `changingLineWidth` so plain-joystick line width still works. The scale replicates through `NetVectorFieldControl`'s owner-written `NetworkVariable<float>` rather than an RPC, because the gesture writes every frame. `A` therefore became two gestures — **tap** re-aligns, **hold + stick** scales — and `ClassroomAnchor.ReadReAlignInput` resolves on `ButtonAUp` with an `aHeldConsumed` latch, because by the release frame `LineDrawer` has already dropped back to `listening`.

Not done: bounds for the field (hardcoded ±5 in `LineDrawer`'s constants and the RPC call sites), a density control, and colour-by-magnitude. `vectorFieldUpdates2.md` §14 has the list.

### Seating and the rig

`seatControl.makeSeats()` generates three **concentric floor arcs** at radii 2.0 / 2.9 / 3.8, all at `y = 0` — MR has a real floor and a real ceiling, so the old stacked vertical rows are gone. That yields 27 seats (nine per arc) while Relay is allocated for 12; `GetSeat` clamps and wraps rather than throwing, because the arc geometry and the connected-client list can disagree. The room owner always gets `(0, 0, -1)`; everyone else is assigned by their index in `NetworkManager.ConnectedClients` (`PlayerControls.FindMySeatServerRpc`).

`CameraController2.RecenterToSeat()` moves the rig so the user's *current* real-world standing position maps onto their seat, facing the classroom origin — it cancels out where the head is inside their real room so the seat lands under their actual feet. For an aligned player it re-aligns to the anchor instead, which matters on more than a button press: `NetworkReconnectHandler` restarts the client on any dropped connection, which respawns the player object and fires `InitializePosition`, and without that branch a two-second Relay hiccup would throw a co-located student out of the shared frame with nothing in the logs.

Assigned seats is a **one-shot recenter, not a per-frame lock**. Re-setting the rig every frame cancels out real steps and is instantly nauseating in passthrough. Aligned players are skipped entirely: they are already sitting in real chairs, so "assigned seats" only means anything for the students who are not in the room.

`PlayerControls` syncs head and both hands as owner-writable `NetworkVariable<Vector3>` position/forward pairs; the display name is server-writable and set through a ServerRpc. Your own avatar's children are disabled locally so you don't see your own floating head. Hand positions get a per-controller-generation grip correction (`TouchV3GripCalibration` / `TouchPlusGripCalibration`), resolved once at spawn from `OVRPlugin.GetSystemHeadsetType()`. **Both are deliberately zero** — do not fill them in from a blog post or from `fix1.md`; nobody has measured this hardware.

## Conventions that break silently

- **`GameObject.Find` by exact name**, resolved at runtime across many scripts. Renaming any of these in `SecondScene` compiles fine and fails at runtime: `XRRig`, `Network Manager`, `Input Reader`, `Left Hand`, `Right Hand`, `Left Grabber`, `Right Grabber`, `Seating Manager`, `Menu Manager`, `Scene Two Manager`, `Drawings`. **This is why `XRRig` must not be swapped for Meta's `OVRCameraRig` prefab.** The one exception is `Anchor Manager`, which `ClassroomAnchor.EnsureInstance()` creates at runtime and nothing looks up by name — reach it through `ClassroomAnchor.Instance`.
- **Tags** drive replication and grabbing: `Drawings`, `Graph`, `Axes`, `Line`, `VectorField`, `key`. `GrabControl` also walks parents by *name* until it hits `Drawings`/`Right Grabber`/`Left Grabber`. A new **networked** drawing type needs both a tag *and* a branch in `NetworkLineDrawer.LateSyncLinePointsServerRpc`: its final `else` assumes a `PipeRenderer` and reads `.positionCount` off it, so an unhandled tag throws inside a ServerRpc and leaves the *whole* late joiner's room half-replayed — not just the new object.
- **Every direct child of `Drawings` must have a `LineControl`.** `LineDrawer` dereferences `GetComponent<LineControl>().pairedNetLineId` with no null check in the B-button delete and in the two-handed resize, so a child without one throws a `NullReferenceException` the first time anybody grips both controllers. `Graph.prefab`, `Graph Axis.prefab` and `Vector Field.prefab` all carry one with an **empty** `materials` array purely to satisfy this — non-empty makes `LineControl.Awake()` assign to a `Renderer` these roots do not have. The networked twins want `NetLineControl` for the same reason (it is what dequeues `UnpairedLines` and stamps the pairing), and equally must not have `ChangeMaterial` called on them.
- **Menu wiring uses hardcoded child indices** — e.g. `currentMenu.transform.GetChild(0).GetChild(9).GetChild(13)` in `MenuControl`. Reordering children in the menu prefabs breaks the menu with no compile error. New keys must be appended as the **last** sibling; both `Assets/Editor` menu commands do this with `SetAsLastSibling()` for exactly this reason. `Graphing Keyboard.prefab` broke this once — `Vector Field` and `Functions` were inserted at indices 8 and 9, pushing `Error Message` and `Bounds` down two, and `MenuControl` threw on every graph-menu open until they were moved to the end. `vectorFieldUpdates.md` §0 has the before/after index table. Also note the sibling **name** is not the `keyName`: the dispatch switches on `keyName`, so `Vector Field` fires `"Vector Fields"` and `Function x` fires `"Function Name"`.
- **`Player.prefab`'s five children are also indexed by position**: 0 `tornado` (body), 1 `Username`, 2 `PlayerLeft`, 3 `PlayerRight`, 4 `mainFace` (head). Deactivate, never delete — deleting shifts the rest and mis-binds them silently.
- **Netcode `NetworkVariable`s are serialized in declaration order**, and each `OnValueChanged` fires as it is read. `seatControl` declares `anchorUuid` *before* `anchorGroup` on purpose: the group's handler starts an anchor load, and it would run against an empty UUID otherwise.
- **`OnValueChanged` does not fire for the value a late joiner receives during initial synchronization.** Anything written after spawn must be **read once and subscribed** — `seatControl.OnNetworkSpawn` and `PlayerControls.OnNetworkSpawn` both do this, and both unsubscribe in `OnNetworkDespawn` because `NetworkReconnectHandler` respawns everything on any dropped connection.
- **`MenuControl` keeps graph state in `static` fields** (function string, bounds, step sizes, scale flags) so it persists across menu opens — and across scene reloads within a session. `PassthroughController`'s on/off state and `CameraController2.LocalIsAligned` use the same shape for the same reason.
- Material/color selection is an index into `Material[]` arrays on `LineControl`/`NetLineControl`/dot controllers; the default is `4` in several places.

## Working documents

Design documents at the repo root are the deep reference for one piece of work — each cites real files, line numbers and serialized values as of the date in its header, and each is written for the developer doing the work rather than as a summary. **Where one disagrees with the code, the code wins**; several of them record deviations found while applying.

On disk:

- `vectorFieldUpdates.md` — the two-page graphing menu (`Functions` / `Vector Fields`), the vector keyboard's equation boxes, and the sibling-order break that had to be fixed before any of it could be tested. §0–§9 (the prefab reorder, the scene wiring and all the `MenuControl` work) applied on 2026-08-14; §12's test plan has **not been run — not in the Editor, not on a headset**. §13 was superseded by `vectorFieldUpdates2.md`.
- `vectorFieldUpdates2.md` — the 3D field itself: `Fz`, `z` in the parser, `Arrow.prefab`, `VectorFieldRenderer`, the replication pair and the `A` + joystick scaling. **All of §0–§10 applied on 2026-08-14** and the code compiles, but **§13's test plan has not been run — not in the Editor, not on a headset**, so nothing here has been seen working. Two deviations from the document, both deliberate: §4's `reference` vector is `Cross(up, dir)` rather than `Vector3.up` (the document's own prose says the head's plane should be vertical, and its formula makes it horizontal), and §9's RPCs carry `min`/`max`/`stride`/`units` rather than repeating the literals, which is the option §15's checklist asks for. One thing the document did not anticipate: a field has 125 arrow children *before* its axes arrive, so `GetChild(0)` is not the axes — hence `NetworkLineDrawer.FindAxesChild`.

Cited elsewhere in this file but **no longer on disk**:

- `MRUpdate.md` — the VR → MR conversion: SDK route, transparent background, tracking origin, seating rework, and §11's list of repo-specific landmines. Deleted from the working tree but still recoverable with `git show HEAD:MRUpdate.md`. Its status header predates the two rounds of on-device fixes.
- `classroomAnchorUpdate.md` (shared-anchor colocation design), `fix1.md` (misplaced remote hand cones and nametags), `fix2.md` (per-frame alignment, `IsTracked` gating, anchor-UUID matching, head and body switched off) and `updates1.md` (hands-only avatars, boundaryless mode) were **never committed** — they were untracked working files and are not recoverable. What they decided lives in the code and in the *Mixed reality* and *Colocation* sections above.

## Repo layout note

All real code is the 38 files in `Assets/Scripts/` plus three Editor scripts in `Assets/Editor/`:

- `MRPassthroughSetup.cs` — writes `OVRProjectConfig` (passthrough `Required`, anchors `Enabled`, shared anchors `Required`, boundary visibility `Required`, contextual-passthrough splash, Quest 2/Pro/3/3S). Runs once automatically per Editor session and is re-runnable from `Math Classroom > MR`. **This is the only source of the passthrough feature tag and the three `com.oculus.permission.*` lines in the manifest** — with these toggles off, `Meta > Tools > Update AndroidManifest.xml` actively deletes them again from `Assets/Plugins/Android/AndroidManifest.xml`.
- `AddPassthroughMenuKey.cs` / `AddAnchorMenuKeys.cs` — clone an existing key into `Menu1.prefab` / `Menu2.prefab` as the last sibling. `Re-align` and `Place Room` have been added; `Passthrough` has not.

`CameraController.cs` is **not** dead code: `OpeningScene`'s `XRRig` carries it (by GUID, so deleting it breaks lobby locomotion with no compile error); only `SecondScene` uses `CameraController2`. `AxisControl.cs` (the LineRenderer-based axes) has been deleted in favour of `GraphAxisControl.cs`.

`Assets/Oculus/` is hand-trimmed — the Quest 2 controller meshes used by `OculusTouchForQuest2_*.prefab`, plus the generated `OculusProjectConfig.asset`. Install the Meta SDK through UPM only; the `.unitypackage` installs into `Assets/Oculus/` and would rewrite those GUIDs. `Assets/Resources/` holds Meta-generated settings assets alongside `BillingMode.json`. `Assets/TutorialInfo/` is leftover Unity URP template sample content.

Build artifacts still sit at the repo root (six `.apk`s, four `*_BurstDebugInformation_DoNotShip/` folders, `build/`), but `.gitignore` now covers all of them.
