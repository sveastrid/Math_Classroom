# classroomAnchorUpdate.md

Shared spatial anchors for the VR math classroom: a teacher and the students who are physically in
the room with them see every drawing and graph in the same real place, and see each other's avatars
on top of their real bodies. Students joining from elsewhere are unaffected.

**Audience:** the developer doing the work. Every claim below references a real file, a real line, or
a real serialized value in this repo as of 2026-08-01, branch `mr-passthrough`, Unity 6000.5.4f1,
Meta XR Core SDK 205.0.0. Read `MRUpdate.md` first — this builds directly on the passthrough, floor
tracking origin and recenter work described there, and §11 of that document (landmines) still
applies in full.

This is the sibling of `anchorUpdate.md`, which describes the same feature in a different project.
The Meta API calls are identical; the integration is not, and the differences are called out where
they matter. **Do not copy that document's `PlayerControls` plumbing verbatim** — §3.1 explains why
it does not fit here.

---

## 0. What is being asked for

| # | Requirement | One-line answer |
|---|---|---|
| 1 | Two people in the same real room see the same drawing in the same real place | The teacher drops a spatial anchor at the world origin and shares it to a group UUID; everyone else loads it and moves **their own rig** so the anchor lands back on the world origin — §3.3 |
| 2 | Their avatars appear where their real bodies are | Falls out of requirement 1 for free. Once two rigs are aligned to the same anchor, the two clients share one world coordinate frame, and every existing `NetworkVariable` in `PlayerControls` is suddenly physically correct with no change to the sync code — §1.3 |
| 3 | Students who are somewhere else are unaffected | **You do not need to detect this.** A shared anchor can only be localized by a headset that has actually mapped that physical space. Localization failure *is* the "different room" signal — §3.4 |

Requirement 3 is the one that usually turns into a research project, and it is the one that costs
nothing here. There is no proximity test to write, no GPS, no "are you in the same room?" prompt. You
call `LocalizeAsync` with a timeout; if it comes back `false`, that client is somewhere else, and you
leave them on their seat exactly as they are today.

**Why this is worth more in this app than in a shared-whiteboard app.** Everything in this project is
authored *where the user's hands are* and networked in world space — a stroke is a list of controller
positions (`LineDrawer.cs:107`, `:124`), a graph is placed 1 m in front of whoever summoned it
(`LineDrawer.cs:337`, `:360`). Today a student standing next to the teacher watches the teacher wave
their arms in mid-air while a curve appears somewhere unrelated. After alignment, the curve is
exactly where the teacher drew it, at arm's length, in the room. That is the entire feature, and the
code to get it is about 250 lines.

**Estimated effort:** one 30-minute spike (§2, do this first and do not skip it), then two new
scripts (~250 lines), edits to three existing scripts, three project-config toggles and a manifest
regen. One to two days, dominated by two-headset testing — this is a feature you cannot verify in the
Editor.

---

## 1. Where the code stands today

### 1.1 The shared frame is the world origin, and it is already load-bearing

`Assets/Scenes/SecondScene.unity`:

| Object | Line | Transform | Note |
|---|---|---|---|
| `Drawings` | 2826 | position `(0, 0, 0)`, scale `1` | root of every local drawing |
| `XRRig` | 1317 | position `(0, 0, -10)`, `m_TrackingOriginMode: 2` (floor/stage) | moved on the first recenter, never authoritative |
| `Seating Manager` | 878 | position `(0, 0, 0)`, carries a `NetworkObject` (`:884-903`) | see §3.1 |
| `Middle` | 1018 | root object, driven to the hand midpoint each frame by `MiddleControl.cs:20` | local only |

`seatControl.makeSeats()` (`:21-43`) lays three concentric floor arcs of radius 2.0 / 2.9 / 3.8
around `(0, 0, 0)`, and `CameraController2.RecenterToSeat()` (`:121-123`) points every seat back at
the origin. The teacher's seat is hardcoded to `(0, 0, -1)` (`PlayerControls.cs:136`).

**So the pose every client has to agree on is the world origin, at floor level, one metre in front of
the teacher.** There is nothing to re-parent and no offset to bookkeep: the anchor goes at `(0,0,0)`
with identity rotation, and "aligned" means "the anchor is back at `(0,0,0)`."

The floor tracking origin matters too. `Assets/XR/Settings/OculusSettings.asset` has
`EnableTrackingOriginStageMode: 1` and the rig has `m_TrackingOriginMode: 2`, so y = 0 is the real
floor on every headset. The vertical component of the alignment is already solved and should be left
alone rather than taken from the anchor (§3.3).

### 1.2 Every client already moves its own rig, and only its own rig

`CameraController2.cs:108-113` states the invariant deliberately:

> *"Move the rig so that the user's CURRENT real-world standing position maps onto their assigned seat
> in the shared classroom … The shared virtual world never moves — only this client's rig does — so
> every networked value in the project stays in world space and needs no conversion."*

Colocation is the same operation with a different target pose. `RecenterToSeat()` (`:114-142`)
already does exactly the arithmetic you need — cancel out where the user's head is in their real room
(`:139-141`), then place the rig so that a chosen point lands under their feet. Alignment adds one
more source for that pose. **This design does not need to be fought; it needs one more case.**

### 1.3 What is networked, and why alignment fixes avatars and drawings for free

Every replicated value in this project is world space:

| Where | What | Line |
|---|---|---|
| `PlayerControls` | `facePos`, `faceRot`, `lHPos`, `lHRot`, `rHPos`, `rHRot` — owner-written each frame from the camera and hand transforms | `:24-29`, written `:115-121` |
| `NetworkLineDrawer` | `CreateNetworkLine(…, Vector3[] positions, …)` — the raw controller path | `:418`, `:424` |
| `NetworkLineDrawer` | `CreateNetworkGraph(…, Vector3 center, …)` — the graph's placement, computed from the author's camera | `:177`, `LineDrawer.cs:337` |
| `NetworkLineDrawer` | `MoveNetworkLines` / `MoveNetworkDrawingsObject` — positions, rotations and scales after a grab or resize | `:465`, `:476` |

World-space sync only produces correct-looking results if the clients agree on what world space
means. Today they deliberately do not — every player's rig is parked so that a *different* seat lands
under their feet, so each client's tracking space maps to a different part of the virtual classroom.
That is fine, and in fact desirable, when everyone is in a different physical place: there is no
ground truth to violate.

The moment two people share a room, world-space agreement becomes the entire requirement. Aligning
both rigs to a common anchor makes their world spaces coincide, and every existing `NetworkVariable`
and RPC payload becomes physically correct with **no change to the sync code**. Do not be tempted to
send anchor-relative poses instead; that is a much larger change, it touches `PlayerControls`,
`NetworkLineDrawer` *and* the late-join replay path (`LateSyncLinePointsServerRpc`, `:33-119`), and it
is not needed.

### 1.4 Why you must move the rig and not the world — this repo makes it non-negotiable

In a project where content is authored in local space, "align by moving a world root" is a legitimate
alternative. **It is not available here.**

`LineDrawer.makeNewLine()` (`:308-311`) instantiates a line, parents it to `Drawings`, and then sets
its transform to the origin. The points fed to `PipeRenderer.SetPositions()` (`:38`) are raw
**world-space** controller positions, and `PipeRenderer.GenerateCylinder()` (`:60-198`) writes them
straight into the mesh vertex array with no transform conversion (`:81`, `:96`, `:111`). Drawn
geometry is world coordinates baked into a mesh sitting on an identity transform, with a
`MeshCollider` generated from the same vertices (`SyncCollisionMesh()`, `:200`).

Moving the world would mean rebuilding every stroke mesh and every collider in the scene. Moving the
rig costs one `SetPositionAndRotation`. This is settled; §3.3 is the only alignment mechanism.

### 1.5 What is not in the project yet

`Assets/Oculus/OculusProjectConfig.asset` — all three relevant features are off:

```yaml
  anchorSupport: 0             # line 19
  sharedAnchorSupport: 0       # line 20
  colocationSessionSupport: 0  # line 26
```

`Assets/Plugins/Android/AndroidManifest.xml` has the passthrough feature tag (`:11`), internet
(`:14-15`) and mic (`:19-20`) entries but **none** of the three anchor permissions. The SDK's manifest
tool adds them from the toggles above (`OVRManifestPreprocessor.cs:769`, `:781`, `:795`):

| Toggle | Permission added |
|---|---|
| `anchorSupport` | `com.oculus.permission.USE_ANCHOR_API` |
| `sharedAnchorSupport` | `com.oculus.permission.IMPORT_EXPORT_IOT_MAP_DATA` |
| `colocationSessionSupport` | `com.oculus.permission.USE_COLOCATION_DISCOVERY_API` |

**None of these need a runtime request.** They are install-time permissions — they do not appear in
`OVRPermissionsRequester.Permission` (`:45-106`, which covers face, eye, body, scene, mic and
passthrough camera only). Nothing analogous to `MicPermissions.cs` is required.

There is also no Meta Platform SDK (`com.meta.xr.sdk.platform` is not in `Packages/manifest.json`)
and no App ID asset (`Assets/Resources/OculusPlatformSettings.asset` does not exist).

**Good news:** the group-sharing path does not need Platform SDK user IDs. `ShareAsync(Guid)` takes
any UUID you like — `OVRSpatialAnchor.cs:338`: *"You may arbitrarily generate your own UUIDs (e.g.
with `System.Guid.NewGuid`), or you may use UUIDs provided by colocation APIs."* The Platform SDK is
used for Oculus user IDs, friend matchmaking and name tags — none of which this feature needs, and
this app already has its own identity (`RelayVivox.myUserDisplayName`, `:18`) and its own
matchmaking (the Relay room code).

`OVRManager` is already present and provisioned on `XRRig` (`SecondScene.unity:1397-1409`, and
defensively re-added by `PassthroughController.EnsureOvrComponents()`, `:38-45`). `OVRSpatialAnchor`
needs it and it is there.

**Caveat, and the reason for §2:** shared anchors still round-trip through Meta's cloud, and what a
given app ID is permitted to do there is a developer-dashboard question, not a Unity question. Do not
assume it works. Prove it works before building on it.

---

## 2. Do this first — the 30-minute spike

Everything in §3 and §4 is wasted work if sharing does not function for this app in the first place.
Before writing a line of production code:

1. In `OculusProjectConfig`, set **Anchor Support** and **Shared Spatial Anchor Support** to
   `Required` (or `Supported`). Run `Meta > Tools > Update AndroidManifest.xml` and confirm
   `USE_ANCHOR_API` and `IMPORT_EXPORT_IOT_MAP_DATA` appear in
   `Assets/Plugins/Android/AndroidManifest.xml`.
2. Throwaway scene, two buttons, ~40 lines: one creates an `OVRSpatialAnchor`, saves it and shares it
   to a hardcoded `Guid`; the other loads that group and localizes. Or import Meta's *Shared Spatial
   Anchors* sample from the Core SDK package.
3. **Positive test:** two headsets, same room, both signed into accounts you control. An anchor shared
   on A must load *and localize* on B.
4. **Negative test, equally important:** take headset B to a different room, or a different building,
   and run the same load. It must **fail or time out** — not hang forever, and not return a localized
   anchor at a garbage pose. §3.4 depends entirely on this behaviour, so measure how long the failure
   actually takes and use that to pick the timeout.

If step 3 fails: the problem is account, app ID, dashboard configuration, or the headset's
spatial-data sharing setting — shared anchors upload map data, and a headset with that disabled will
save an anchor happily and then share nothing. Fix it there. No amount of Unity code will route
around it, and the rest of this document assumes it passes.

Both users must also have run Space Setup on the room. An unmapped space cannot host a localizable
anchor.

---

## 3. The design

### 3.1 The group UUID lives on `seatControl`, not `PlayerControls`

Anchors are shared to a *group UUID*, and everyone who wants to load them needs the same UUID. The app
already has a shared secret per room — the Relay join code in `RelayVivox.relayRoomCode` (`:17`) — and
it is tempting to hash it into a Guid.

**Don't.** Relay join codes are short and get recycled. Deriving the group UUID from one means a room
that happens to draw a previously-used code will fetch a stale anchor from an unrelated session in
someone else's building, and you will spend a day debugging a classroom that localizes to the wrong
place. Generate a fresh one on the server:

```csharp
Guid group = Guid.NewGuid();   // server, once per room
```

and distribute it the way the project distributes everything else — over Netcode.

**The natural home is `seatControl` ("Seating Manager"), and this is where this document diverges from
`anchorUpdate.md`.** That project put the UUID on the player object. Here that would be the wrong
call, for two concrete reasons:

- **`PlayerControls` has no cross-player lookup.** Its `Update()` (`:85-123`) only ever touches `this`.
  A client wanting the teacher's UUID would have to enumerate every `PlayerControls` in the scene and
  find the one with `roomOwner.Value == true`.
- **That lookup is racy.** `roomOwner` defaults to `false` and is only set through
  `SetRoomOwnerServerRpc` *after* spawn (`:31`, `:58`). There is a real window in which the host's
  player object exists on a remote client and reports `roomOwner == false`. Code that polls for "the
  owner's player" during that window silently finds nobody.

`Seating Manager` has none of that. It is a scene-placed `NetworkObject` (`SecondScene.unity:884-903`),
there is exactly one, every script already resolves it by name (`PlayerControls.cs:52`,
`CameraController2.theSeats`), and it already carries a server-written `NetworkVariable` that works
today (`assignedSeats`, `seatControl.cs:13`). It is also, semantically, the thing that owns where
people are in space.

```csharp
// seatControl.cs, alongside assignedSeats (:13)
public NetworkVariable<FixedString64Bytes> anchorGroup =
    new NetworkVariable<FixedString64Bytes>("",
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);
```

`Unity.Collections` is not currently imported by `seatControl.cs` — add it. A `Guid` round-trips as a
36-character string, which fits `FixedString64Bytes`.

**Read it at spawn *and* subscribe.** `OnValueChanged` does not fire for the value a late joiner
receives during initial synchronization. `PlayerControls` already gets this right and is the pattern
to copy — it reads `playerName.Value` once at `:68` and only then subscribes at `:78-81`. Do the same:

```csharp
ApplyAnchorGroup(anchorGroup.Value);              // late joiners: value already present
anchorGroup.OnValueChanged += (_, v) => ApplyAnchorGroup(v);   // and re-placements (§3.6)
```

**Who writes it.** The server, in `seatControl.OnNetworkSpawn()`. Use `IsServer`, not
`PlayerControls.GetIsRoomOwner()` — `IsServer` is true immediately with no RPC round trip, and the
host is by construction the room owner (`RelayVivox.CreateRelay()` sets `roomOwner = true` at `:50`
and calls `StartHost()` at `:66`).

### 3.2 Creating and sharing the anchor (teacher only)

**Timing is the part to get right, and it is specific to this project.** The world origin has no fixed
relationship to the teacher's real room until the teacher recenters. That happens automatically:
`PlayerControls.OnNetworkSpawn()` registers a handler on `mySeat` (`:35-41`) which fires when the
server assigns the seat (`:64`, `:132-148`) and calls `CameraController2.InitializePosition()`
(`:102-106`) → `RecenterToSeat()`.

So the anchor must be dropped **after** that first recenter. Drop it before, and it records where the
world origin was at `(0, 0, -10)` in a room the teacher had not yet been placed in.

Add a `ClassroomAnchor` script on a new `Anchor Manager` object in `SecondScene`, and have
`CameraController2.InitializePosition()` call into it once, on the server, after `RecenterToSeat()`.

```csharp
var go = new GameObject("Classroom Anchor");       // (0,0,0), identity — the classroom origin
var anchor = go.AddComponent<OVRSpatialAnchor>();

if (!await anchor.WhenLocalizedAsync())            // OVRSpatialAnchor.cs:206
{
    Debug.LogWarning("Classroom anchor could not be created; colocation is off for this room.");
    return;
}

var save = await OVRSpatialAnchor.SaveAnchorsAsync(new[] { anchor });   // :579
if (!save.Success) { /* log the result code, bail */ }

var share = await OVRSpatialAnchor.ShareAsync(new[] { anchor }, group); // :446
if (!share.Success) { /* log the result code, bail */ }
```

Anchors must exist, be localized **and be saved** before sharing — `OVRSpatialAnchor.cs:419-421`.
Skipping the save is the most common reason a share silently produces nothing loadable.

Publish the UUID (§3.1) **only after `ShareAsync` succeeds**. Publishing early means every client
starts polling for an anchor that does not exist yet and burns their retry budget before it lands.

**No `PersistentObject` needed.** `anchorUpdate.md` puts the anchor under `DontDestroyOnLoad` because
that project switches game scenes mid-session. This one does not: the only two `SceneManager.LoadScene`
calls in the codebase are both `OpeningScene → SecondScene` (`GameController.cs:136`, `:168`), and
nothing reloads `SecondScene`. A plain scene object is correct here. See §3.7 for the one case that
still needs handling.

**The teacher also has to align.** As soon as the anchor exists, the teacher is in the same position as
everyone else: if they recenter again, their rig moves and the world origin slides away from the
anchor they just published. From this point on, recenter means *align to the anchor* for everybody,
including the teacher — §3.5. The teacher's own anchor is already bound and localized locally, so
their re-align is instant and free.

### 3.3 Aligning a client

```csharp
var unbound = new List<OVRSpatialAnchor.UnboundAnchor>();
var result  = await OVRSpatialAnchor.LoadUnboundSharedAnchorsAsync(group, unbound);  // :1257

if (!result.Success || unbound.Count == 0)
    return false;                       // not shared yet, or no network — try again later

// The co-location test. Timeout in seconds; pick it from what §2 step 4 measured.
if (!await unbound[0].LocalizeAsync(timeout: 8))                                     // :1034
    return false;                       // ← this client is in a different physical place

var go = new GameObject("Classroom Anchor");
var anchor = go.AddComponent<OVRSpatialAnchor>();
unbound[0].BindTo(anchor);                                                           // :1068
```

Then the alignment itself. The goal is: **the anchor's world pose becomes the world origin.**

The subtlety worth slowing down for: the anchor's `transform` is driven by the tracking system
*through* the rig, so the moment you move the rig the anchor's world pose moves with it. Chasing it
frame by frame does not converge cleanly. Measure the anchor in the rig's own space first — that is
tracking space, and it does not move when the rig does — then invert it:

```csharp
Transform rig = transform;   // ClassroomAnchor caches GameObject.Find("XRRig").transform,
                             // or put this method on CameraController2 itself

// Pose of the anchor in tracking space (the rig's local space).
Vector3    aPos = rig.InverseTransformPoint(anchor.transform.position);
Quaternion aRot = Quaternion.Inverse(rig.rotation) * anchor.transform.rotation;

// Rig := inverse(anchor-in-tracking-space), yaw only: taking pitch or roll from the anchor
// would tip the whole classroom off the real floor.
Quaternion newRot = Quaternion.Euler(0f, -aRot.eulerAngles.y, 0f);
Vector3    newPos = -(newRot * aPos);
newPos.y = 0f;                    // floor tracking origin already solves height — §1.1

rig.SetPositionAndRotation(newPos, newRot);
```

Because the measurement happens in rig-local space this is correct regardless of where the rig
happened to be beforehand, and it is idempotent — safe to re-run any number of times.

Forcing `newPos.y = 0f` also fixes a known gap on the way past: `CameraController2` translates along
`RightHand.forward`, which has a Y component, so joystick locomotion can lift the rig off the floor
(`MRUpdate.md` §14, "Joystick locomotion still flies"). Aligning puts it back on `y = 0`.

`PlayerControls.Update()` derives the avatar root from `rig.position.y` every frame (`:115`), so the
networked avatar follows the new rig pose with no extra work.

### 3.4 The failure path is the feature

| Outcome | Meaning | Action |
|---|---|---|
| `anchorGroup` still empty | Teacher has not shared yet | Wait on `OnValueChanged`; stay on the seat meanwhile |
| `LoadUnboundSharedAnchorsAsync` returns empty | Share not visible yet, or no network | Retry with backoff; stay on the seat meanwhile |
| `LocalizeAsync` returns `false` / times out | **This headset has never mapped that physical space** | Do nothing. Leave the student on their assigned seat. This is requirement 3, satisfied |
| Localized and bound | Same physical room | Align (§3.3), and apply the guards in §3.5 |

No proximity detection, no user prompt, no extra matchmaking. The room either localizes or it does
not.

Worth stating plainly for the product side: a **false negative is possible and survivable**. A poorly
mapped room, bad lighting, or a headset that has not seen that space recently can fail to localize
even when the two people are standing next to each other. The result is that one student gets the old
seated behaviour — the app still works, it is just not colocated for them. A retry control
("Re-align to the room") is worth the ten minutes it costs; §4 Phase 7.

### 3.5 What must be switched off for an aligned player

This is the sharpest integration point in the job, and skipping any of it produces a classroom that
drifts out of place minutes into a session. Every one of these paths moves the rig.

| Location | What it does | Why it breaks alignment |
|---|---|---|
| `CameraController2.Update()` `:36-46` | One-shot recenter when the teacher turns on assigned seats | **Fires with no action by the local user, triggered remotely.** This is the one that will bite you in a live class — the teacher presses "On" and every co-located student is teleported off the shared frame at once. Must return early when aligned |
| `CameraController2.RecenterToSeat()` `:114` | Re-places the rig on the assigned seat | Instantly destroys alignment. For an aligned player it must become "re-align to the anchor" (§3.3) rather than a no-op — the user pressed a button and needs to see something happen |
| `CameraController2.InitializePosition()` `:102` | Called from `PlayerControls`' `mySeat.OnValueChanged` `:35-41` | Correct on first spawn (it is what defines the teacher's origin, §3.2) but also fires on reconnect — §3.7 |
| `CameraController2.Update()` `:73` translate, `:56` / `:66` rotate | Joystick locomotion | Moves the rig, so drawings slide relative to the real room. Must be gated |
| `CameraController2.Update()` `:83-90` | `M` / `N` keyboard pitch | Rotates the rig about X, tipping the whole classroom off the real floor. Editor-only debug, but it will confuse you during testing — gate it too |
| `PlayerControls.FindMySeatServerRpc()` `:131-148` | Assigns a seat by index into `NetworkManager.ConnectedClients` | An aligned player stands where their body is and should not consume a seat, or a remote student gets placed inside a co-located student — §3.6 |

The cleanest shape is a single `bool IsAligned` on `CameraController2` that the first five paths
check, set when §3.3 succeeds and cleared when alignment is lost. The sixth needs the flag on the
server, so it has to be a `NetworkVariable<bool>` on `PlayerControls` (owner-write, everyone-read)
that `FindMySeatServerRpc` consults — the same shape as `roomOwner` but written by the client that
knows.

### 3.6 Four consequences you should decide on, not discover

**Aligned players lose joystick locomotion.** You cannot have both — moving the rig is precisely what
alignment forbids. This is normal for colocated MR (you walk instead of gliding), but it is a real
behaviour change and it should be a deliberate call rather than something a tester reports as a bug.

**Assigned seating stops meaning anything for co-located students, and that is correct.** Students
sitting in real chairs in a real room are already seated; snapping them onto an arc of radius 2.9
would drag them out of their own bodies. The teacher's control still needs to work for remote
students. The honest product statement is: *"Assigned seats moves the students who aren't in the room
with you."* Say that in the teacher's UI, or a teacher will press it, watch nothing happen to the
students in front of them, and file a bug.

**A remote student's seat can land on top of a co-located student's real body.** Remote students are
still placed on the arcs; co-located students stand where they physically are. Nothing stops seat 4
from being exactly where somebody in the room is standing. Options, cheapest first: accept it (avatars
pass through each other, which they already do); have `FindMySeatServerRpc` skip the seats nearest the
co-located group; or push remote students to the outer arcs first by reversing the radius order in
`makeSeats()` (`:26`). Recommend accepting it for the first version and revisiting after you have
watched three people use it.

**Grabs and two-handed resize acquire physical consequences.** `LineDrawer`'s `resizingDrawings` state
(`:252-303`) reparents the whole local `Drawings` tree under `Middle` (`:257`), scales it by the ratio
of hand distance, and on release networks the new world pose of every child *and* of the networked
container (`:299-300`). It only ever touches the user's *own* drawings, so this is not a free-for-all
— but after alignment, a student idly shrinking their own work makes it visibly fly across the real
room for everyone watching. Same for `GrabControl`. Nothing here is broken; it is a classroom-management
question, and the cheap mitigation if it becomes one is to gate `resizingDrawings` on the room owner
when anyone is aligned.

Related: big-mode graphs. `MRUpdate.md` §6.4 flagged that big mode used to span 12 m; that cap has
already been applied on this branch — `FunctionRenderer.cs:142-155` now maps the surface into
3 m × 3 m × 1.5 m and `LineDrawer.cs:375` passes the matching axes box. Three metres fits in a
classroom, so nothing is broken. Two things to keep in mind anyway:

- Once everybody agrees on a fixed real-world origin, a 3 m surface centred one metre in front of the
  teacher occupies real floor that people are standing on. Watch for it on device before deciding
  whether 3 m is still too big for a colocated session specifically.
- `FunctionRenderer.cs:147-149` warns that **all four** `SetAxesAutoScale` big-mode call sites must
  stay in step with those numbers or a local graph and its networked twin render at different sizes.
  That mismatch is invisible today. After alignment it becomes a visible disagreement between two
  people standing next to each other, which is how you will find out about it.

### 3.7 Reconnect will silently un-align you

`NetworkReconnectHandler.Update()` calls `NetworkManager.Shutdown()` then `StartClient()` on any
dropped connection, retrying every five seconds. That respawns the player object, which re-runs
`PlayerControls.OnNetworkSpawn()`, which re-registers the `mySeat` handler (`:35-41`) and calls
`FindMySeatServerRpc()` (`:64`) — so `mySeat` changes, `InitializePosition()` fires, and the rig is
recentered onto a seat. **A two-second Relay hiccup silently throws a co-located student out of the
shared frame**, and nothing in the logs says so.

This is `anchorUpdate.md`'s Phase 6 (scene switching) in a different costume, with the same cheap fix:
the anchor object is not networked and is not destroyed, so it is still bound and still localized.
Re-run only the final block of §3.3 against it — no reload, no re-localize, no cloud round trip. Just
re-derive the rig pose.

Guard `InitializePosition()` with `IsAligned` and re-align instead. Test it by turning wifi off and on
mid-session; this is the single easiest scenario to reproduce in this whole document, so there is no
excuse for shipping it broken.

---

## 4. Implementation order

**Phase 0 — the spike (§2).** Do not proceed until the positive *and* negative tests pass.

**Phase 1 — project config.** `OculusProjectConfig`: `anchorSupport` and `sharedAnchorSupport` to
`Required`. Extend `Assets/Editor/MRPassthroughSetup.cs` rather than clicking through the inspector —
it already loads `OVRProjectConfig.CachedProjectConfig` (`:39`) and commits it (`:90`), it is
re-runnable from `Math Classroom > MR > Configure Meta Passthrough Project Config`, and it is the
reason the passthrough config survives a fresh clone. Then run
`Meta > Tools > Update AndroidManifest.xml`. Verify the two new permissions landed **and that the
passthrough feature tag (`:11`), the mic and internet permissions (`:14-20`) and the
`com.oculus.ossplash.background` meta-data (`:43`) survived** — the manifest tool regenerates the file
from scratch. Commit the manifest diff and read it before you do.

> If anything in this phase causes UPM to re-resolve `com.meta.xr.sdk.core`, re-run
> `powershell -File Tools/MetaSdkPatch/Apply-MetaSdkPatch.ps1` before reopening. The patch that makes
> the SDK compile on Unity 6000.5 lands in the gitignored `Library/PackageCache` and does not survive
> a re-resolve; without it the project drops into Safe Mode. See `Tools/MetaSdkPatch/README.md` and
> `MRUpdate.md` §14.1 — including the warning that re-saving a scene from a Safe-Mode-refused open can
> strip components off `XRRig`.

**Phase 2 — group UUID plumbing (§3.1).** `anchorGroup` on `seatControl`, written by the server.
Verify over the wire with two clients before touching anchors — log the Guid on both ends and confirm
they match, and confirm a *late* joiner gets it (that is the case `OnValueChanged` alone would miss).

**Phase 3 — teacher's anchor (§3.2).** New `ClassroomAnchor` script on an `Anchor Manager` object in
`SecondScene`. Server creates, saves, shares, then publishes the UUID. Log every result code; these
APIs fail with information and you want it.

**Phase 4 — client align (§3.3, §3.4).** The load / localize / bind / align path, plus the retry and
the "not co-located, do nothing" branch.

**Phase 5 — guards (§3.5).** The `IsAligned` gate through `CameraController2`, and the networked flag
`FindMySeatServerRpc` consults.

**Phase 6 — reconnect (§3.7).** Re-align rather than recenter. Reproduce by dropping wifi.

**Phase 7 — UX.** Something visible for "aligning…", "aligned", and "you're not in the teacher's room."
Silence here reads as a bug. Two controls are worth adding:

- **Student, "Re-align to the room"** — re-runs §3.3 from an already-loaded anchor. Instant. `ButtonA`
  is unbound in this project (`InputReader.cs:20-22`; nothing outside `InputReader` reads it) and is
  the obvious home. Alternatively add a key to `Menu2`.
- **Teacher, "Place classroom here"** — recenter, then create + save + share a *new* anchor under a
  **new** group UUID, and publish that UUID. A new UUID rather than a reshare to the old one, because
  `LoadUnboundSharedAnchorsAsync(group, …)` would otherwise return both anchors with no way to tell
  which is current. Clients already re-align on `anchorGroup.OnValueChanged` (§3.1), so this costs
  nothing extra on the receiving side. It is a several-second cloud round trip, so keep it off the
  joystick click and on a deliberate menu key.

For the menu keys, use `Assets/Editor/AddPassthroughMenuKey.cs` as the template — it clones an
existing key and appends it with `SetAsLastSibling` specifically so no hardcoded child index shifts
(`MRUpdate.md` §11.2). The handler goes next to the `"Passthrough"` case in `MenuControl.cs:519-528`.

---

## 5. Test matrix

You cannot test this in the Editor. Budget headset time. Note that `InputReader` still falls back to
keyboard when no controller is present, so app *logic* remains Editor-testable — everything spatial
does not.

| Scenario | Expected |
|---|---|
| 2 headsets, same room, teacher first | Both see drawings in the same physical spot; each avatar appears on the other's real body |
| 2 headsets, different rooms | Both work exactly as they do today, on assigned seats. No visible difference |
| 3 players: teacher + 1 co-located student + 1 remote | The two in the room agree physically; the remote student appears on a seat |
| Teacher draws a stroke, co-located student reaches for it | The student's hand meets the stroke where the teacher's hand was |
| Teacher opens a graph (`MenuControl` → Graph) | The surface appears 1 m in front of the teacher's real head, for everyone in the room |
| Late joiner walks into the room mid-class | Localizes, snaps into alignment, and `LateSyncLinePointsServerRpc` replays existing drawings into the right real places |
| Teacher turns assigned seats **on** | Remote students snap to seats; co-located students do not move at all (validates §3.5 row 1) |
| Co-located student presses recenter | Re-aligns to the anchor; does not jump to a seat |
| Wifi dropped and restored mid-session | `NetworkReconnectHandler` reconnects and alignment survives (validates §3.7) |
| Two-handed resize by a co-located student | Only their own drawings move; everyone sees them move to the same new real place |
| Same room, one headset with no Space Setup | Fails to localize, falls back to seating, app keeps working |
| Deliberately bad case: cover the cameras during localize | Times out cleanly, does not hang |
| Teacher leaves and a new host takes over | Decide the policy — see §6.3 |
| Voice chat | Still works; confirm `RECORD_AUDIO` survived the manifest regeneration in Phase 1 |

---

## 6. Risks and open questions

1. **Dashboard / entitlement (highest risk).** §2 answers it. Everything else is downstream.
2. **Localization timeout tuning.** Too short and co-located students get false negatives; too long
   and remote students stare at "aligning…". Measure both, pick from data.
3. **Host handover.** The group UUID lives on `seatControl`, which is a scene object, so it survives a
   player leaving — but the anchor was created by the teacher's headset and Relay has no host
   migration in this project anyway (`NetworkReconnectHandler` just retries `StartClient` against a
   dead host). If the teacher leaves, the room is over. Do not build handover for this feature; note
   it as a pre-existing limitation.
4. **Anchor lifetime.** Cloud-shared anchors are not permanent. A room reopened days later should
   create a fresh anchor rather than assume the old group still resolves — which the design already
   does, since the UUID is generated per room in `OnNetworkSpawn`.
5. **Both users need Space Setup** on the room, and the space should be reasonably well mapped. Worth
   a one-line note in whatever instructions ship to teachers, alongside the existing MR requirements.
6. **Same room, different Relay rooms.** Two groups physically together but in separate Relay sessions
   will not share anything. Out of scope as specified, and the room code already handles it socially.
7. **The Oculus XR Plugin is deprecated.** `Assets/XR/Loaders/OculusLoader.asset` is what this project
   loads, and Meta XR Core SDK 205 still supports it fully, so everything above works today. Meta now
   points new work at `com.unity.xr.openxr` + Unity OpenXR: Meta (`MRUpdate.md` §14). Anchors go
   through `OVRPlugin` either way, so a migration should not invalidate this design — but it *would*
   require re-running the whole of §5 on device, because anchor localization behaviour is exactly the
   kind of thing that shifts under a runtime change. Do not mix the two changes.
8. **`OVRColocationSession` as an alternative to §3.1.** The SDK ships nearby-session discovery over
   Bluetooth + shared wifi (`OVRColocationSession.cs:178` advertise, `:259` discover, `:58` discovered
   event), and the advertisement UUID is designed to be used directly as the anchor group UUID
   (`:83`). It would let a headset detect a nearby class with no room code at all. It is **not needed
   for the requirement as stated** — this app already has a room code that people in the same room
   will read out loud — and it adds a second matchmaking layer to reconcile with Relay, a third
   permission (`USE_COLOCATION_DISCOVERY_API`), and two failure modes the SDK calls out explicitly:
   `NoDiscoveryMethodAvailable` (Bluetooth off) and `NetworkFailed` (`:120-123`), plus a documented
   requirement that users be on the same wifi (`:32-33`). Revisit only if "join the class in this room
   without typing a code" becomes a product goal — which, for a classroom of thirty students, it
   plausibly might.

---

## 7. What was applied

Phases 1–7 are in the tree. **Phase 0 is not** — it needs two headsets, and nothing below has been
run on device. Treat all of it as untested until the spike in §2 passes.

| Phase | File | What landed |
|---|---|---|
| 1 | `Assets/Oculus/OculusProjectConfig.asset` | `anchorSupport: 1`, `sharedAnchorSupport: 2` |
| 1 | `Assets/Editor/MRPassthroughSetup.cs` | Writes both toggles, so the config survives a fresh clone. `AppliedKey` bumped to `.v2` |
| 1 | `Assets/Plugins/Android/AndroidManifest.xml` | `USE_ANCHOR_API`, `IMPORT_EXPORT_IOT_MAP_DATA` |
| 2 | `Assets/Scripts/seatControl.cs` | `anchorGroup` `NetworkVariable<FixedString64Bytes>`, `OnNetworkSpawn` reads **and** subscribes, `OnNetworkDespawn` unsubscribes, `PublishAnchorGroup` / `TryGetAnchorGroup` |
| 3,4,7 | `Assets/Scripts/ClassroomAnchor.cs` | New, ~430 lines: create/save/share on the server, load/localize/bind/align on clients, retry with backoff, the not-co-located branch, `ButtonA` re-align, and the status label |
| 5,6 | `Assets/Scripts/CameraController2.cs` | `IsAligned`, `AlignRigToAnchor`, `ClearAlignment`; all five rig-moving paths gated; `RecenterToSeat` re-aligns for an aligned player; `InitializePosition` places the anchor on the server |
| 5 | `Assets/Scripts/PlayerControls.cs` | `colocated` owner-write `NetworkVariable<bool>`, `SetColocated`, consulted by `FindMySeatServerRpc` |
| 7 | `Assets/Scripts/MenuControl.cs` | `"Re-align"` and `"Place Room"` handlers next to `"Passthrough"` |
| 7 | `Assets/Editor/AddAnchorMenuKeys.cs` | New. `Math Classroom > MR > Add Colocation Keys To Menus` |

### Deviations from the design above, and why

**`ClassroomAnchor` provisions its own `Anchor Manager` object at runtime** (`EnsureInstance`,
called from `seatControl.OnNetworkSpawn`) instead of being placed in `SecondScene` by hand. §3.2
asked for a scene object, but it has no inspector wiring — like the rest of this project it resolves
everything by name — so the only thing a scene edit would buy is visibility in the hierarchy, and
`MRUpdate.md` §14.1 makes re-saving a scene the single riskiest step in this codebase (a save from a
Safe-Mode-refused open can strip components off `XRRig`). `PassthroughController.EnsureOvrComponents`
is the precedent. If you do want it in the hierarchy, add an empty GameObject named `Anchor Manager`
with the component: `EnsureInstance` finds and adopts it rather than making a second one.

**Alignment is expressed as a world-space delta, not as a measurement in rig-local space.** §3.3's
version is correct *if* tracking space and `XRRig` space coincide, which they do in this scene — but
that is a property of XROrigin's `Camera Offset` child sitting at local identity in floor mode, and
Meta derives the anchor's world pose from `Camera.main`'s transform, not from `XRRig`
(`OVRSpatialAnchor.TryGetPose` → `OVRCommon.ToWorldSpacePose`, `:119`). Computing the move that
would take the anchor to the origin and applying that same move to the rig gives the same answer
without depending on the offset object. Still yaw-only, still `newPos.y = 0f`, still idempotent.

**§3.6's "gate `resizingDrawings` on the room owner" was not done.** The document calls it a
mitigation for if it becomes a problem, not part of the design.

**The teacher loses joystick locomotion too**, from the moment their anchor is placed. That follows
from §3.2 ("recenter means align to the anchor for everybody, including the teacher") and §3.6, and
it is the right call — a teacher who glides away puts everything they draw next in the wrong real
place for the students in front of them. It is still a behaviour change worth knowing about before
the first test.

### Corrections found while applying

- **§2 step 1 and §4 Phase 1 say to set Anchor Support to `Required` (or `Supported`).** There is no
  such value. `anchorSupport` is a two-state enum — `OVRProjectConfig.AnchorSupport { Disabled = 0,
  Enabled = 1 }` (`OVRProjectConfig.cs:95-99`) — and only `sharedAnchorSupport` is the tri-state
  `FeatureSupport { None, Supported, Required }` (`:134-139`). Applied as `Enabled` and `Required`
  respectively, which is what the permission table in §1.5 actually depends on.
- **§4 Phase 1 says the manifest tool "regenerates the file from scratch".** It does not.
  `Meta > Tools > Update AndroidManifest.xml` calls
  `PatchAndroidManifest(BuildManifestFilePathAbsolute, skipExistingAttributes: false)`
  (`OVRManifestPreprocessor.cs:279`), which edits the existing file in place. The separate
  *Create store-compatible AndroidManifest.xml* command is the one that starts from a template. The
  two permissions have been written into the manifest by hand anyway, so it is correct whether or
  not the tool is ever run — but still read the diff if you run it, because it rewrites every
  Oculus-specific tag and does not preserve comments.
- **Every Meta API line reference in §3 checks out** against Core SDK 205.0.0 in
  `Library/PackageCache/com.meta.xr.sdk.core@4ea2676097b9`: `WhenLocalizedAsync` `:206`,
  `SaveAnchorsAsync` `:579`, `ShareAsync(anchors, Guid)` `:446`, `LoadUnboundSharedAnchorsAsync`
  `:1257`, `LocalizeAsync(double)` `:1034`, `BindTo` `:1068`.
- **`BindTo` throws if the component it is given is already creating an anchor**
  (`OVRSpatialAnchor.cs:1076-1084`). `OVRSpatialAnchor` starts that in its own `Start()`, so the
  `AddComponent` → `BindTo` pair must not have an `await` between them. It does not.
- **§3.5's sixth row works, with a caveat.** `FindMySeatServerRpc` does consult the new `colocated`
  flag, but that flag can only ever be `false` the first time it runs — nobody is aligned until
  after the teacher has shared. It earns its keep on reconnect and on any later re-assignment, not
  on the initial seat.

### What is left

1. **The §2 spike.** Positive *and* negative test, two headsets. Nothing above is trustworthy until
   it passes, and the negative test is what sets `ClassroomAnchor.LocalizeTimeoutSeconds`
   (currently 8 s, a guess).
2. **Open the Editor once** so the new scripts compile and Unity generates their `.meta` files.
   `Math Classroom > MR > Configure Meta Passthrough Project Config` runs itself on load; the
   `OculusProjectConfig` asset has already been edited directly, so it should report no change.
3. **`Math Classroom > MR > Add Colocation Keys To Menus`**, then look at where the three keys
   landed and drag them onto the grid. Placement is a guess, exactly as it was for the passthrough
   key. Until this is run, re-align is still reachable on `ButtonA` and "Place Room" is not
   reachable at all.
4. **The whole of §5.** None of it has been run.
