# Spawn graphs and axes where the user is standing now

**Goal:** every object a menu drops into the room — a function surface, its axes, a bare grid, the
spherical axes, a plane, a vector field — appears a metre in front of **where the user is at that
moment**, facing the way they are facing. Today they all appear a metre in front of **where that
user's rig was put down when they joined**, which in a walk-around MR classroom is wherever they were
standing when they first recentered, however far away that now is.

**Audience:** the developer doing the work. Every file, line number and serialized value below was
read out of the working tree on **2026-08-14** (branch `mr-passthrough`, commit `1ba4249`). Where a
number is quoted, it is the number in the file right now.

**Prerequisites:** the *Mixed reality*, *Colocation*, *Seating and the rig* and *Dual-copy drawing
replication* sections of `CLAUDE.md`. You do not need to understand the replication in depth — §6
explains why this change does not touch it — but you do need to know that the rig moves and the
world does not.

**Size:** §5 is six one-line edits plus one new 25-line method in one file. No RPC signature changes,
no prefab changes, and — if you take §5.1 as written — **no scene edit at all**, which in this repo
is worth going out of your way for (`CLAUDE.md` *Build and test* §1: re-saving a scene with
unloadable scripts strips the MR components off `XRRig`).

**Status:** **§5 applied on 2026-08-14**, including §5.5, which the document marks as recommended
rather than required — `DrawLocalGraphAxes` no longer computes a centre of its own and reads
`parent.position` instead. All six call sites are converted, `Assets/Scripts/LineDrawer.cs` is the
only file touched, and there was **no scene edit** (§5.1's `[FormerlySerializedAs("myCam")]` carries
the existing binding onto `rig`). `Assembly-CSharp` compiles: 0 errors and exactly the 30 baseline
`CS0618` warnings §8.1 predicts, with no other diagnostic.

One deviation, cosmetic: §5.2's doc comment cites `CameraController2.cs:242-252` for the
degenerate-direction ladder; the comment as written names `CameraController2.AlignRigToAnchor`
instead, because line numbers in that file will drift and the method name will not.

**§8 has not been run — not in the Editor, not on a headset.** Nothing here has been seen working;
in particular §8.2's step 2 (drag `Main Camera` in the Scene view mid-Play and spawn again) is the
cheapest proof the fix does what it claims, and §8.3's step 4 (two colocated headsets, each seeing
the other's graph next to the other *person*) is the reading that could not be taken before this
change.

---

## 0. The answer in one line

`LineDrawer.myCam` is not the camera. It is wired to **`XRRig`**, and `XRRig` does not move when the
user walks.

`Assets/Scenes/SecondScene.unity`:

| line | component | field | fileID | is really |
| --- | --- | --- | --- | --- |
| 2399 | `LineDrawer` (`Scene Two Manager`) | `myCam` | `1056799358` | **`XRRig`**'s Transform (object at line 1406, GameObject `1056799354`, `m_Name: XRRig`) |
| 625 | `MenuControl` (`Menu Manager`) | `myCam` | `1497335991` | `Main Camera`'s Transform (object at line 2220, GameObject `1497335990`, `m_Name: Main Camera`, `m_TagString: MainCamera`) |

Two fields with the same name, on two components, pointing at two different objects three levels
apart in the hierarchy. Nothing in either script says which one it wants — both just call
`myCam.position` — so the Inspector is the only place the difference exists, and neither script
would notice being handed the other object.

That is also why the symptom is confusing to look at: **menus follow you correctly and graphs do
not**, in the same room, from the same button press, a frame apart.

---

## 1. Why the rig used to be the right answer

The relevant part of the `SecondScene` hierarchy:

```
XRRig                       ← XROrigin, CameraController2, PassthroughController, ClassroomAnchor's
│                             probe … and LineDrawer.myCam
├── Camera Offset           ← local y 1.36144 in the file; XROrigin zeroes it at runtime (§2.2)
│   ├── Main Camera         ← TrackedPoseDriver, Center Eye … and MenuControl.myCam
│   ├── Left Hand           ← TrackedPoseDriver, Left Pose
│   └── Right Hand          ← TrackedPoseDriver, Right Pose
└── Debugger
```

In the VR version of this app the user did not walk anywhere. They stood still and **flew**:
`CameraController2.Update()` translates and rotates the rig from the right joystick
(`CameraController2.cs:104-133`). Under that control scheme the rig *is* the user's position — it is
the thing the locomotion moves — and reading the spawn point off the rig was not merely acceptable,
it was arguably more correct than reading it off the head, because it ignored the small drift of a
head inside a stationary play area.

MR deleted that. In the current app:

- A **colocated** user (`CameraController2.IsAligned`) has **no locomotion at all** — the joystick
  branch is skipped entirely (`CameraController2.cs:88-99`), because moving the rig is exactly what
  alignment forbids. They walk. Their rig is pinned to the classroom anchor and never follows them,
  so for these users the bug is total and permanent: **every graph they make for the rest of the
  lesson lands at the same spot**, no matter where in the room they are standing.
- A **remote** user still has locomotion, so their rig does move — which is why this may have looked
  intermittent rather than broken. It is not intermittent. It is "the rig happens to be near you
  because you flew there".
- **Everyone's** rig is placed once at `InitializePosition` → `RecenterToSeat`
  (`CameraController2.cs:155-171`) and then holds still. That is the "where the user first joined
  the room" the symptom describes.

`MenuControl` was already wired to the head, so menus were never affected, and the two behaviours
have been sitting next to each other since the conversion.

---

## 2. What each transform actually gives you, on device and in the Editor

You are about to choose which transform supplies the horizontal part of the spawn point and which
supplies the vertical part. Both answers matter, and they are not the same transform.

### 2.1 The head is the only thing that tracks a walking user

`Main Camera` carries a `TrackedPoseDriver` (`SecondScene.unity:2235`): `m_Device: 0`
(GenericXRDevice), `m_PoseSource: 2` (Center Eye), `m_TrackingType: 0` (Rotation And Position),
`m_UpdateType: 0` (Update And Before Render). It writes the HMD pose into the camera's **local**
transform every frame, so `Main Camera.position` is the live world-space head pose — where the
user's eyes physically are, in the shared classroom frame. `Left Hand` and `Right Hand` have the
same component with `m_PoseSource` 4 and 5 (`SecondScene.unity:397`).

This is the transform `PlayerControls` already broadcasts as the avatar head
(`PlayerControls.cs:96` `myCam = Camera.main.transform;`, used at `:262-264`), the one
`CameraController2.RecenterToSeat` cancels out to put a seat under the user's real feet
(`CameraController2.cs:213-215`), and the one `ColocationProbe` prints as `head.y`
(`ColocationProbe.cs:104`). Reading the head is the house pattern; `LineDrawer` is the outlier.

### 2.2 The rig is the floor

`XRRig` carries `XROrigin` (`SecondScene.unity:1399-1405`) with `m_TrackingOriginMode: 2` (Floor) and
`m_CameraFloorOffsetObject` pointing at `Camera Offset`. In Floor mode `XROrigin.MoveOffsetHeight()`
sets that offset's local y to **0** at runtime (`Library/PackageCache/com.unity.xr.core-utils@…/
Runtime/XROrigin.cs:223-257`), so the serialized `1.36144` is inert on device and the camera's local
y is the user's real head height above the real floor.

Therefore **`XRRig.position.y` is this client's floor**, and it stays the floor through both of the
things that move the rig:

- `RecenterToSeat` sets it to literal `0` (`CameraController2.cs:207, 215`).
- `AlignRigToAnchor` shifts it by `-anchor.position.y` (`CameraController2.cs:255-278`), which
  *replaces* this headset's private estimate of the floor with the teacher's. That is the entire
  point of the height term in that method.

The one exception is joystick locomotion, which translates along `RightHand.forward` and can
therefore accumulate y (`CameraController2.cs:126`, and the comment at `:270-274` that says so). A
non-aligned user who flies upward drags the spawn height with them. That is today's behaviour and
§5 keeps it; do not "fix" it here.

### 2.3 In the Editor, with no headset, the head does not move

No XR subsystem means `XROrigin.CurrentTrackingOriginMode` never leaves `Unknown`, so
`MoveOffsetHeight()` hits its `default: return` and `Camera Offset` keeps its serialized
**y = 1.36144**; and `TrackedPoseDriver` has no device to read, so `Main Camera.localPosition` stays
`(0, 0, 0)`. The head therefore sits exactly 1.36 m above the rig, dead centre, and moves only when
the rig moves.

Two consequences, both of which shape §8's test plan:

1. **The Editor cannot reproduce the bug.** Keyboard locomotion moves the rig, and the head goes with
   it, so head and rig always agree about x and z.
2. The Editor *can* be made to reproduce it by hand — see §8.2 — precisely because nothing is
   driving that transform.

---

## 3. The six call sites

All in `Assets/Scripts/LineDrawer.cs`, all byte-identical:

```csharp
Vector3 center = myCam.position + myCam.forward.normalized * 1f + myCam.up.normalized * .5f;
```

| line | method | reached from |
| --- | --- | --- |
| 364 | `DrawFunction` | `Enter` on the Functions page (`MenuControl.cs:561`) |
| 407 | `DrawVectorField` | `Enter` on the Vector Fields page (`MenuControl.cs:523`) |
| 465 | `DrawLocalGraphAxes` | called by `DrawFunction` (`:389`) and `DrawVectorField` (`:439`) |
| 490 | `DrawGraphAxes` | `Draw Grid` (`MenuControl.cs:624`) |
| 502 | `DrawSpherical` | `Spherical` (`MenuControl.cs:629`) |
| 525 | `MakePlane` | `Plane` (`MenuControl.cs:635`) |

`myCam` appears in `LineDrawer.cs` seven times: the declaration at line 26 and those six lines.
Nothing else in the project reads `LineDrawer.myCam`, and `LineDrawer` exists in exactly one scene
(`OpeningScene.unity` contains neither `LineDrawer` nor `MenuControl`). The blast radius is this
file.

In each case `center` is used twice: once to place the local copy, and once as an argument to a
`netLineDraw.*` call that carries it to everybody else. §6 covers the second one.

---

## 4. Option A — the two-minute scene fix, and why it is not the recommendation

Open `SecondScene`, select `Scene Two Manager`, and drag `Main Camera` onto `LineDrawer`'s `My Cam`
field. No code changes. Everything then spawns relative to the head.

Do this only as a diagnostic, because as a fix it is wrong in three ways:

1. **It moves every spawn up by the user's height.** `center.y` goes from `0.5` to about `2.1`, and
   the box is 1.2 m across (§5.4), so the graph goes from straddling the user's knees to floating
   between 1.5 m and 2.7 m — over their head and, in a real classroom, through the ceiling light.
2. **It makes gaze pitch travel into the spawn point.** `myCam.forward` and `myCam.up` become the
   *head's* forward and up. Press `Enter` while looking down at the keyboard — which is the natural
   posture for pressing `Enter` — and the graph is pitched into the floor.
3. **It leaves the trap in place.** The field is still called `myCam` on both components and still
   means two different objects, and the next person to wire this scene has a 50 % chance.

It is still worth doing for ten minutes before you write any code: it proves the diagnosis in §0 on
a headset, which is the only place the diagnosis can be proved.

---

## 5. Option B — the fix

One new method, six one-line edits, one field pair. All in `Assets/Scripts/LineDrawer.cs`.

### 5.1 The fields

Replace the declaration at line 26:

```csharp
    public Transform myCam;
```

with:

```csharp
    // XRRig, not the camera -- despite what this field used to be called. Two things come from
    // here and only from here: the floor (XROrigin is in floor tracking mode, so rig.y IS this
    // client's floor, and AlignRigToAnchor replaces it with the teacher's floor for a colocated
    // user) and a last-resort forward. See SpawnCenter().
    [FormerlySerializedAs("myCam")]
    public Transform rig;

    // Main Camera. The live head pose -- the only transform in the rig that tracks a user who
    // walks rather than flies. Left empty in the Inspector and resolved from Camera.main in
    // Start(), the same way CameraController2, PlayerControls, PassthroughController and
    // ColocationProbe all resolve it.
    public Transform head;
```

with `using UnityEngine.Serialization;` at the top of the file.

`[FormerlySerializedAs("myCam")]` is what makes this a code-only change: the scene's existing
`myCam: {fileID: 1056799358}` keeps binding, now to `rig`, which is the object it always held.
**Without that attribute the rename silently nulls the reference** and the first menu press throws a
`NullReferenceException` from inside a menu callback — no compile error, and the menu stays open
looking fine. If you would rather not rely on it, keep the field named `myCam` and add `head`
alongside; everything below still applies, only the identifier changes.

Resolve `head` in the existing `Start()` (`LineDrawer.cs:57-61`), next to the two list allocations:

```csharp
        if (head == null && Camera.main != null)
        {
            head = Camera.main.transform;
        }
```

That is `CameraController2.cs:59-62` verbatim, and it works because `Main Camera` carries the
`MainCamera` tag (`SecondScene.unity:2215`).

### 5.2 The method

Add to `LineDrawer`, next to the other spawn helpers:

```csharp
    // Where a menu-spawned object lands: this far in front of the user, this far above the floor.
    // Both numbers were literals repeated at six call sites and are unchanged (1f and .5f); they
    // are up here so there is one place to tune them and one place to read them.
    public float SpawnDistance = 1f;
    public float SpawnHeightAboveFloor = .5f;

    /// <summary>
    /// The point a menu-spawned object -- graph, axes, spherical axes, plane, vector field -- is
    /// centred on: SpawnDistance metres in front of where the user is standing RIGHT NOW, and
    /// SpawnHeightAboveFloor above the floor.
    ///
    /// The horizontal part comes from the head and the vertical part from the rig, and that split
    /// is the whole reason this method exists:
    ///
    ///   * head.position is the only transform here that tracks a user who WALKS. XRRig is placed
    ///     once, by RecenterToSeat or AlignRigToAnchor, and then holds still while its owner
    ///     crosses the room -- which is why this used to drop everything back at the user's seat.
    ///     A colocated user has no locomotion at all, so for them the rig NEVER follows.
    ///
    ///   * rig.position.y is this client's floor (XROrigin floor tracking mode; AlignRigToAnchor
    ///     swaps in the teacher's floor for a colocated user), so taking y from the rig keeps
    ///     every graph at exactly the height it has always had. Taking y from the head instead
    ///     would put a 1.2 m box between 1.5 m and 2.7 m -- above the user and into the ceiling.
    ///
    /// The direction is the head's forward, FLATTENED. Gaze pitch must not travel: pressing Enter
    /// while looking down at the keyboard is the normal posture, and an unflattened forward buries
    /// the graph in the floor. Flattening also drops any pitch the M/N debug tilt has put on the
    /// rig, which the old code passed straight through.
    ///
    /// The degenerate-direction ladder is the one AlignRigToAnchor already uses for the same
    /// reason (CameraController2.cs:242-252): a vector that is straight up or straight down has no
    /// yaw to read.
    /// </summary>
    private Vector3 SpawnCenter()
    {
        Transform from = head != null ? head : rig;

        Vector3 flat = from.forward;
        flat.y = 0f;
        if (flat.sqrMagnitude < 0.0001f)
        {
            // Looking straight up or straight down -- the head's own up vector is horizontal there.
            flat = from.up;
            flat.y = 0f;
        }
        if (flat.sqrMagnitude < 0.0001f)
        {
            flat = Vector3.forward;
        }

        Vector3 feet = new Vector3(from.position.x, rig.position.y, from.position.z);
        return feet + flat.normalized * SpawnDistance + Vector3.up * SpawnHeightAboveFloor;
    }
```

The `head != null ? head : rig` fallback is not decoration. If `Camera.main` ever comes back null,
this degrades to today's behaviour — objects at the rig — instead of throwing inside a menu
callback, where an exception would leave the menu open, the drawing half-made and nothing in the
user's face to explain it.

### 5.3 The six edits

Each of the six lines in §3 becomes:

```csharp
        Vector3 center = SpawnCenter();
```

Do not change anything else in those methods. In particular leave `Instantiate(..., Vector3.zero,
Quaternion.identity)` and `transform.position += center` alone — §6.

### 5.4 The vertical, stated plainly

`GraphAxisControl.SetAxesAutoScale` computes `xIncrement = boxXSize / (myxmax - myxmin)`
(`GraphAxisControl.cs:179-181`), so the standard `1.2f` box over a ±5 range is 0.12 m per graph unit
and the axes run from **−0.6 m to +0.6 m about the object's own origin**. `LineDrawer`'s
`FieldUnitsPerGraphUnit = .12f` (`:397`) is the same number, and its comment says so.

That makes the vertical choice concrete:

| where `center.y` comes from | value on device | the 1.2 m box spans | verdict |
| --- | --- | --- | --- |
| rig + 0.5 — **today, and §5.2** | `0.5` | −0.1 m … 1.1 m | knee-to-waist, straddling the floor by 10 cm |
| head + 0.5 — the naive swap (§4) | ≈ `2.1` | 1.5 m … 2.7 m | over the user's head, into the ceiling |
| head − 1.1 | ≈ `0.5` | −0.1 m … 1.1 m | same result, but now it depends on how tall the user is |

§5.2 takes row 1 deliberately: this document's job is to change **where in the room** things land,
and changing the height at the same time would make a device regression impossible to attribute.

If, having tested it, you want the box to clear the floor instead of sinking 10 cm into it, that is
now one number: `SpawnHeightAboveFloor = .65f`. It is a design change, it is visible to every user
in the room, and it is out of scope here.

### 5.5 Compute it once (recommended, not required)

`DrawFunction` places the graph at `center` (`:386`) and then calls `DrawLocalGraphAxes`
(`:389`), which computes `center` a **second** time (`:465`) and applies it to the axes.
`DrawVectorField` does the same at `:423` and `:439`. The two computations agree today only because
the head cannot move between two statements in one frame.

That is a lit fuse — it is exactly the shape of bug where axes end up a centimetre off their own
graph and nobody can find it by reading the code — and it costs one line to defuse. In
`DrawLocalGraphAxes`, delete the local `center` (`:465`) and replace the placement at `:485` with:

```csharp
        // The axes sit exactly on their parent, which DrawFunction and DrawVectorField have both
        // already moved to the spawn centre. Read it back off the parent rather than calling
        // SpawnCenter() a second time: two calls in the same frame agree only by luck.
        NewAxes.transform.position = parent.position;
```

This is equivalent to today (`SetParent` keeps the world position at zero, so `+= center` and
`= center` are the same thing) and it is correct whatever `Drawings` has been scaled to, because
both are world-space assignments. `DrawGraphAxes` — the `Draw Grid` path — is a different method and
still needs its own `SpawnCenter()`; it parents to `Drawings`, not to a graph.

---

## 6. What this does not change, and why you do not have to check it

**The networking.** Every spawn path already sends `center` over the wire as an ordinary
`Vector3` world position, and every twin applies it as a world offset:

| local call (`LineDrawer`) | server (`NetworkLineDrawer`) | remote clients |
| --- | --- | --- |
| `CreateNetworkGraph(…, center, …)` `:387` | `:222`, applied `:250` | `SetFunctionClientRpc` `:287` |
| `CreateNetworkVectorField(…, center, …)` `:428` | `:291`, applied `:310` | `SetVectorFieldClientRpc` `:334` |
| `CreateNetworkGraphAxes(…, center, …)` `:497` | `:399`, applied `:423` | `SetAxesClientRpc` `:517` |
| `CreateNetworkSphericalAxes(…, center)` `:509` | `:404`, applied `:442` | `SetSphericalAxesClientRpc` `:531` |
| `MakeNetworkPlane(…, center)` `:531` | `:363`, applied `:381` | `MoveObjectClientRpc` `:395` |
| (graph/field axes, server-side) | `CreateNetworkGraphAxesWithOwnerServerRpc` `:448`, applied `:476` | `SetAxesClientRpc` `:517` |

Nothing on that path re-derives a position from a camera, a rig or a seat. Feed the same call a
better `center` and the twin lands in the better place. **No RPC signature changes.**

**The pairing.** `UnpairedLines` is enqueued in the same order by the same statements; §5 does not
add, remove or reorder an `Enqueue`. The `field, then axes` / `graph, then axes` contract
(`CLAUDE.md`, *Dual-copy drawing replication* §3) is untouched.

**Late joiners.** `LateSyncLinePointsServerRpc` (`NetworkLineDrawer.cs:53`) replays geometry, never
position — a late joiner gets the position in the `NetworkObject` spawn payload. Since the server's
copy is already at the right world point, so is theirs.

**Rotation.** Everything is still instantiated with `Quaternion.identity` and stays axis-aligned to
the world. See §9.

**Scale.** A graph spawned while `Drawings` is scaled by the two-handed resize still inherits that
scale and still lands with its origin at `center`. Unchanged, and unchanged in the annoying way too:
at 5× the box is 6 m across and centred a metre from the user's face.

---

## 7. Things that will break silently if you get them wrong

1. **Renaming `myCam` without `[FormerlySerializedAs]`.** §5.1. Null reference at the first menu
   press, no compile error.
2. **Taking `y` from the head.** §5.4 row 2. Nothing errors; the graphs are simply in the ceiling,
   and on a first device test in a tall room it can read as "it works".
3. **Not flattening the forward.** Nothing errors; graphs are pitched wherever the user happened to
   be looking, which correlates with the menu they were just reading, which makes it look like a
   menu bug.
4. **Editing the scene to fix this.** You do not need to (§5.1). If you open `SecondScene` anyway,
   run `Tools/MetaSdkPatch/Apply-MetaSdkPatch.ps1` first and take Safe Mode if Unity offers it —
   saving that scene with the Meta scripts unloadable strips the MR components off `XRRig`
   (`CLAUDE.md`, *Build and test* §1).
5. **`Camera.main` and the tag.** `Main Camera` is tagged `MainCamera` (`SecondScene.unity:2215`)
   and four other scripts already depend on that. Do not retag it.
6. **One frame of staleness.** `TrackedPoseDriver` is `Update And Before Render`, so a
   `SpawnCenter()` called from `MenuControl.Update()` may read a head pose up to one frame old — a
   centimetre at walking speed, on an object the user is about to look at for a minute. `MenuControl`
   has always spawned menus this way. Ignore it.

---

## 8. Test plan

### 8.1 Compile

`Assembly-CSharp` only. The documented baseline is 30 `CS0618` warnings; anything else is yours.

### 8.2 Editor — regression, plus the one trick that shows the difference

Keyboard fallback per `CLAUDE.md`: `X` opens the menu (`MenuControl.cs:122`), `.` is the right
trigger, `I` is recenter. Host a room by leaving the room code empty at the lobby keyboard.

1. Open the menu, `Functions`, graph something plain — `x*x + y*y` — and confirm it lands about a
   metre in front of you at knee height, i.e. **exactly where it lands today**. Repeat for
   `Draw Grid`, `Spherical`, `Plane`, and an `Enter` on the `Vector Fields` page. This is the
   regression check; the whole point of §5.4 is that these five should be pixel-identical to a build
   made before the change.
2. Now reproduce the bug by hand. Still in Play mode, select `Main Camera` in the Hierarchy and drag
   it 2–3 m sideways in the Scene view. Nothing is driving that transform in the Editor (§2.3), so
   it stays where you put it. Spawn another graph.
   - **Before the fix** it lands at the rig, next to the first one.
   - **After the fix** it lands in front of the moved camera.
   - If the camera snaps back, you have a headset connected over Link and XR is live — skip to §8.3.
3. Point the camera at the ceiling and spawn once more. The graph must stay level and land at the
   same height as the others (this is the flattening in §5.2). Then tilt the rig with `M`/`N` and
   spawn again — same result, which it was not before.
4. Two Editor clients if you can (`Enter` a room code on the second), and confirm the second client
   sees the first client's graphs in the same world places. That exercises §6's table without a
   headset.

### 8.3 Device — the actual test

This needs a headset, and the interesting half needs two in one physical room.

1. One headset, passthrough, standing at your seat. Spawn a graph. Note where it is relative to your
   feet.
2. Walk three metres across the real room, turn 90°, spawn another.
   - **Before:** it appears back at the seat, facing the old direction.
   - **After:** a metre in front of you, at the same knee height, facing the way you now face.
3. Walk to a corner and spawn one more. It should be at your feet, not the seat's. Recenter (right
   joystick click) and spawn again — now the seat and you are the same place, so it should land
   there.
4. Two headsets, colocated (teacher: `Place Room`; student: `Re-align`; confirm `ColocationProbe`
   shows the **same** anchor uuid prefix on both — a different uuid means you are testing two
   different rooms). Stand apart. Each user spawns a graph. **Each must see the other's graph
   physically next to the other person**, not next to their seat. This is the reading that proves
   the world point on the wire is still right, and it is the one that could not be taken before this
   change because both graphs used to pile up at the two rigs.
5. Colocated, walk around a graph someone else made and confirm it does not move. If it does, that
   is an alignment problem, not this change — `ClassroomAnchor.HoldAlignment`, `fix2.md`.
6. Join a third client late. Every graph, field, plane and axis replays at the place it was made.
7. Regressions on device: `B`-button delete, `Delete All`, two-handed resize, `A` + left joystick
   field scaling, and assigned seats on/off.

---

## 9. Explicitly out of scope

- **Rotating the spawned object to face the user.** Everything is instantiated with
  `Quaternion.identity` and stays aligned to the world axes — which is arguably right for a shared
  classroom, where "the x axis" should mean the same direction to everyone. Changing it is not a
  one-liner: no RPC in `NetworkLineDrawer` carries a rotation, so all six creation paths and their
  `ClientRpc`s would need a `Quaternion` added, and `GraphAxisControl`'s label placement assumes
  world-axis directions (`Vector3.right`, `Vector3.up`, `:132-151`).
- **Spawning from the hand instead of the head.** `RightDot`/`LeftDot` are right there and would let
  a user place a graph deliberately rather than approximately. Different feature, and it wants a
  preview.
- **Not spawning inside something else.** Two graphs made from the same spot still occupy the same
  cubic metre; so does a graph made where another student is standing. There is no stacking rule and
  no collision test, and this change makes collisions marginally more likely by putting spawns where
  people actually are.
- **The 10 cm of graph below the floor** (§5.4). One constant, one decision, not this document's.
- **`MenuControl.myCam`.** Already correct. Renaming it to `head` for symmetry is a five-minute
  cleanup with the same `[FormerlySerializedAs]` caveat, and it touches five spawn sites plus
  `moveMenu()`. Do it separately or not at all.
