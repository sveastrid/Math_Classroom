# fix2.md — inconsistent colocation alignment, and switching off the head and body

Follow-up to `fix1.md`, which has been fully applied (verified against the working tree: the
nametag is driven from `facePos`, `AlignRigToAnchor` takes the anchor's height, the 0.2 m hand
lever arm is gone and both cones sit at `m_LocalPosition.z: -0.22`).

Two things reported from the classroom since:

1. The hand cones and the nametag over a remote user's head are **inconsistently** placed.
   Sometimes they land exactly right; other times they are off. The reporter is explicit that
   **when they are right they are exactly right** — so this is not a residual offset to be tuned
   out, it is the *frame* being right sometimes and wrong other times.
2. The head and body objects **sometimes appear when they should not**.

And two things asked for:

3. Every headset must align from **the same anchor point in the room**.
4. For now, the head and body objects should be **always inactive** — never shown at all.

**Audience:** the developer doing the work. Every claim cites a real file, line, or serialized
value in this repo as of 2026-08-14, branch `mr-passthrough`, Unity 6000.5.x, Meta XR Core SDK
205.0.0 (`Library/PackageCache/com.meta.xr.sdk.core@4ea2676097b9`), Netcode for GameObjects 2.13.0.
Read `fix1.md` first — it is the immediately preceding round on the same two objects.

---

## 0. Summary

| # | Symptom | Cause | Certainty | Fix | Where |
|---|---|---|---|---|---|
| 1 | Cones and nametag intermittently in the wrong place, correct at other times | **Alignment is a one-shot snapshot.** `ClassroomAnchor.Align()` runs once, bakes the rig pose, and nothing ever re-derives it. The tracking frame it was computed in keeps moving afterwards — every system recenter, every re-localization, every tracking recovery slides that client's whole world relative to everyone else's. | **Certain that the defect exists.** The recenter path is live and unguarded: `OVRManager.AllowRecenter` defaults to `true`, the scene does not override it, and `OVRDisplay.Update` polls `OVRPlugin.GetLocalTrackingSpaceRecenterCount()` every frame on every Quest. Nothing in this project subscribes to it. | Re-align **every frame** while bound to an anchor, which is exactly what Meta's own `AlignCameraToAnchor` does. | §1, §2 |
| 2 | "Aligned" reported when the client is not actually aligned | `OVRSpatialAnchor.UpdateTransform()` only writes the transform `if (hasPose)`. On a frame where the space cannot be located, the transform holds a stale pose — or, for a freshly created `GameObject`, identity at the world origin. `AlignRigToAnchor` accepts it, moves nothing, and still sets `isAligned = true` and `colocated = true`. | **Certain.** Read `OVRSpatialAnchor.cs:801-809`; `ClassroomAnchor` and `CameraController2` never check `Localized` or `IsTracked`. | Gate alignment on `boundAnchor.IsTracked`; never claim alignment from a pose you did not validate. | §3 |
| 3 | Two headsets end up on different anchors | `ClassroomAnchor.LoadAndAlign` **silently drops** a request when `busy` (`:273`), with no latch — unlike the `!AnchorsAvailable()` path right below it, which does latch. And `LoadAndAlignAsync` takes `unbound[0]` without checking how many came back or which one it is. | **Certain that both holes exist.** How often they are hit needs the instrumentation in §5. | Latch the dropped request; publish and match the anchor **UUID**, not just the group. | §4 |
| 4 | Head and body appear when they should not | `ApplyAvatarVisibility` hides them only when `colocated.Value && CameraController2.LocalIsAligned`. Both halves are false during the seconds before a client aligns, and stay false forever for a client whose alignment silently failed (#2, #3). | **Certain**, and largely a downstream symptom of 1-3. | Requested behaviour: always inactive. Do it in one place, behind a switch, and in the prefab so there is no first-frame flash. | §6 |

Do §2 first. It is the single change that addresses the reported symptom, and §3 and §4 are much
easier to reason about once alignment is continuous rather than a one-time event.

**Estimated effort:** §2 is 2-3 hours including the restructuring it forces on the height guard.
§3 is 30 minutes. §4 is 2 hours. §5 (instrumentation) is an hour and should be done *first* so you
can see the fix work. §6 is 20 minutes. All of §1-§4 needs two headsets in one room; §6 does not.

---

## 1. Why the alignment is inconsistent

### 1.1 What `OVRSpatialAnchor.transform` actually holds

This is the fact the current design is built on top of without stating, and it is the key to
everything below.

`OVRSpatialAnchor.UpdateTransform()` (`OVRSpatialAnchor.cs:801-809`):

```csharp
private void UpdateTransform()
{
    bool hasPose = TryGetPose(_anchor.Handle, out var pose, out var flags);
    IsTracked = hasPose && flags.IsOrientationTracked() && flags.IsPositionTracked();
    if (hasPose)
    {
        transform.SetPositionAndRotation(pose.position, pose.orientation);
    }
}
```

and `TryGetPose` (`:779-796`):

```csharp
var tryLocateSpace = OVRPlugin.TryLocateSpace(space, OVRPlugin.GetTrackingOriginType(), out var posef, out locationFlags);
if (!tryLocateSpace || !locationFlags.IsOrientationValid() || !locationFlags.IsPositionValid())
{
    pose = OVRPose.identity;
    return false;
}
pose = posef.ToOVRPose();
var mainCamera = Camera.main;
if (mainCamera)
{
    pose = pose.ToWorldSpacePose(mainCamera);      // ← tracking space → world space
}
```

So the runtime reports the anchor in **tracking space**, and the SDK converts it to world space
**through `Camera.main`'s current transform** (`OVRCommon.cs:119-134`: `camera.localToWorldMatrix`
composed with the pose expressed relative to the OVRPlugin head pose).

Two consequences, and Meta states both in their own colocation sample
(`…/Colocation/ColocationPackage/Runtime/AlignCameraToAnchor.cs:48-49`):

> Get the anchor's raw tracking space pose to align the camera.
> Note that **the anchor's world space pose is dependent on the camera position**, in order to
> maintain consistent world-locked rendering.

- The anchor's *world* pose is not an independent fact about the room. It is recomputed every
  frame from the rig, and it moves when the rig moves.
- The anchor's *tracking-space* pose is the real datum — and **it is not constant either.**

### 1.2 The one-shot maths is right. That is not the problem.

Worth stating plainly so nobody spends a day rederiving it: `AlignRigToAnchor`
(`CameraController2.cs:229-293`) is correct at the instant it runs.

Write the rig-to-world map as `W = XRRig ∘ E`, where `E` is everything between `XRRig` and the
tracking origin (`Camera Offset`, the camera's driven local pose, the OVRPlugin head pose the SDK
divides back out). The anchor's tracking-space position is `x`, so its reported world pose is
`A = XRRig ∘ E · x`. The code builds `D`, the yaw-only inverse of `A`, and assigns
`XRRig' = D ∘ XRRig`. Then:

```
new anchor world pose = XRRig' ∘ E · x = D ∘ XRRig ∘ E · x = D · A = 0
```

The anchor lands exactly on the world origin, in all three axes, yaw-only, regardless of where the
rig was beforehand and regardless of what sits in `E`. It is also a fixed point, so re-running it
is harmless — which is the property §2 depends on.

**The defect is not in the arithmetic. It is that `x` changes afterwards and nothing recomputes.**

### 1.3 Four things that move the frame after you have aligned

`ClassroomAnchor.Align()` (`:428-441`) is reached from exactly three places — `AdoptAnchor`
(`:421-426`), the reconnect fast path in `OnAnchorGroupReceived` (`:257-266`), and `ReAlign`
(`:370-392`, i.e. the user pressing A). After that the rig pose is frozen until one of those runs
again. Meanwhile:

**a. System recenter — the big one.** `OVRManager.Update()` (`OVRManager.cs:2748-2751`):

```csharp
if (AllowRecenter && OVRPlugin.shouldRecenter)
{
    OVRManager.display.RecenterPose();
}
```

`AllowRecenter` is `public bool AllowRecenter = true` (`:1933`). The `OVRManager` component on
`XRRig` in `SecondScene.unity` (line 1407) serializes **only** `isInsightPassthroughEnabled: 1` —
every other field falls back to its initializer, so `AllowRecenter` is `true` in the shipped build.

And `OVRDisplay.Update()` (`OVRDisplay.cs:131-162`) fires `RecenteredPose` not just for
app-requested recenters but for **any** change in
`OVRPlugin.GetLocalTrackingSpaceRecenterCount()`, polled every frame on all Quest standalone
headsets. A recenter is a rigid transform applied to the tracking origin: it changes `x` for every
anchor at once. After it, an unrefreshed rig leaves that client's entire classroom — every remote
cone, every nametag, every stroke — translated and yawed as a block, while everybody else is
unaffected.

That is precisely the reported signature: correct or wrong, never slightly wrong, and different
between the two headsets at the same moment.

Recenters are not rare in a classroom. They are user- and system-initiated: the Meta button, the
system menu, re-donning the headset, a Space Setup change, a tracking recovery. **Confirm which
ones actually fire on your hardware with the §5 probe rather than trusting this list** — but the
count is there to be read, which is the point.

**b. Anchor re-localization.** A shared anchor's tracking-space pose is refined as the headset
improves its map — loop closure, revisiting a corner of the room, waking from sleep. That is the
anchor doing its job. A one-shot alignment turns each refinement into permanent drift.

**c. Tracking loss and recovery.** `OVRManager.TrackingLost` / `TrackingAcquired` (`:345`, `:350`)
exist and nothing in this project subscribes to either. A recovery can land the session on a
noticeably different origin.

**d. `Camera Offset`.** `SecondScene.unity:559` serializes `m_LocalPosition: {x: 0, y: 1.36144,
z: 0}` on the `Camera Offset` object, and `XROrigin` (`:1356-1360`, `m_TrackingOriginMode: 2`)
zeroes it at runtime *once the input subsystem reports floor mode*. Any alignment computed before
that lands is off by 1.36 m. This is a startup-race variant of the same family and the §5 probe
will show it immediately (a standing adult reading `head.y ≈ 2.7` or `≈ 1.36`).

### 1.4 What Meta ships, and why it looks like this

`AlignCameraToAnchor.cs` in the SDK you already have installed, in full:

```csharp
[DefaultExecutionOrder(10)]
internal class AlignCameraToAnchor : MonoBehaviour
{
    public OVRSpatialAnchor CameraAlignmentAnchor { get; set; }

    private void Update()
    {
        RealignToAnchor();          // ← every frame
    }

    private void Align(Transform anchorTransform)
    {
        var previousAnchorScale = anchorTransform.localScale;
        anchorTransform.localScale = Vector3.one;

        // Position the anchor in tracking space
        var trackingSpacePose = anchorTransform.ToTrackingSpacePose(Camera.main);
        anchorTransform.SetPositionAndRotation(trackingSpacePose.position, trackingSpacePose.orientation);

        // Transform the camera to the inverse of the anchor pose to align the scene
        transform.position = anchorTransform.InverseTransformPoint(Vector3.zero);
        transform.eulerAngles = new Vector3(0, -anchorTransform.eulerAngles.y, 0);

        // Update the world space position of the anchor so it renders in a consistent world-locked position.
        var worldSpacePose = trackingSpacePose.ToWorldSpacePose(Camera.main);
        anchorTransform.SetPositionAndRotation(worldSpacePose.position, worldSpacePose.orientation);

        anchorTransform.localScale = previousAnchorScale;
    }
}
```

Three details are load-bearing and all three are absent here:

- **`Update()`, not once.** There is no "aligned" state to go stale.
- **`[DefaultExecutionOrder(10)]`.** It must run *after* `OVRSpatialAnchor.Update()` (default order)
  has refreshed the anchor's world pose for this frame. `ClassroomAnchor` has no execution order
  attribute, so today it can and does read a pose computed against the *previous* frame's rig — and
  a one-shot has no next frame to correct it.
- **Yaw-only, taken from a pose it re-derived itself.** Same intent as
  `AlignRigToAnchor`'s flattened forward; keep ours, it handles the near-vertical degenerate case
  that `eulerAngles.y` does not.

Their `transform.position = anchorTransform.InverseTransformPoint(Vector3.zero)` is the same
operation as our `deltaRot * transform.position + deltaPos` for a rig whose camera is a direct
child. Ours is more general and already handles the `Camera Offset` in between. **Keep our maths;
adopt their cadence.**

---

## 2. Fix — align continuously

### 2.1 Split `Align()` into "start aligning" and "keep aligned"

In `ClassroomAnchor`, add the execution order and a per-frame path. The existing `Align()` keeps
its job of announcing the transition; the new one runs silently.

```csharp
// Must run after OVRSpatialAnchor.Update() (default order), which is what refreshes
// boundAnchor.transform's world pose for this frame from the runtime's tracking-space pose.
// Reading it at default order gets last frame's rig baked in. Same value and same reason as
// Meta's AlignCameraToAnchor.
[DefaultExecutionOrder(10)]
public class ClassroomAnchor : MonoBehaviour
```

Then add the per-frame call to the existing `Update()`, before the input read, so the rig is
settled before the re-align press is handled:

```csharp
void Update()
{
    // ... existing latched-request block, unchanged ...

    HoldAlignment();
    ReadReAlignInput();
    TickStatus();
}

/// <summary>
/// Re-derive the rig pose from the anchor. Every frame while bound, not once at adoption: the
/// anchor's tracking-space pose is not a constant. The runtime recenters the tracking origin on
/// its own (OVRManager.AllowRecenter is true and OVRDisplay polls
/// OVRPlugin.GetLocalTrackingSpaceRecenterCount every frame), and it refines anchor poses as the
/// room map improves. Each of those slides a one-shot alignment permanently out of the shared
/// frame — which is what "sometimes the cones are right and sometimes they are not" was.
///
/// Cheap: the TryLocateSpace is already being made by OVRSpatialAnchor.Update() whether we read
/// it or not, so this costs one SetPositionAndRotation. Idempotent by construction —
/// AlignRigToAnchor drives the anchor onto the world origin, which is a fixed point, so a frame
/// in which nothing moved writes back the pose that is already there.
/// </summary>
private void HoldAlignment()
{
    if (boundAnchor == null) return;

    // Do not align to an anchor the runtime cannot currently locate. UpdateTransform only writes
    // the transform when it got a pose (OVRSpatialAnchor.cs:805), so an untracked anchor leaves
    // a stale one in place — and for a freshly created GameObject that stale pose is the world
    // origin with identity rotation, which AlignRigToAnchor happily accepts as "already aligned".
    // Holding the last good rig pose is right: the user has not moved, only the tracker has
    // stopped reporting.
    if (!boundAnchor.IsTracked) { NoteUntracked(); return; }

    ClearUntracked();

    CameraController2 r = Rig;
    if (r != null) r.AlignRigToAnchor(boundAnchor.transform);
}
```

and make `Align()` — the announced, transition-time entry point — delegate to it:

```csharp
private void Align()
{
    if (boundAnchor == null) return;

    CameraController2 r = Rig;
    if (r == null)
    {
        Debug.LogWarning("ClassroomAnchor: no XRRig with a CameraController2 to align.");
        return;
    }

    HoldAlignment();

    // Only here, not in HoldAlignment: this fires once per adoption or per re-align press.
    // ShowStatus from a per-frame path would pin the label on screen forever.
    ShowStatus("Aligned to the room.");
}
```

`NoteUntracked` / `ClearUntracked` are a small hysteresis so a one-frame dropout is silent and a
sustained one is not:

```csharp
// Seconds of continuously untracked anchor before telling the user. Short enough to explain a
// frozen classroom, long enough that ordinary one-frame dropouts never surface.
public float UntrackedWarningSeconds = 2f;

private float untrackedSince = -1f;
private bool untrackedReported;

private void NoteUntracked()
{
    if (untrackedSince < 0f) untrackedSince = Time.realtimeSinceStartup;
    if (untrackedReported) return;
    if (Time.realtimeSinceStartup - untrackedSince < UntrackedWarningSeconds) return;

    untrackedReported = true;
    ShowStatus("Lost track of the room.\nLook around the classroom.");
}

private void ClearUntracked()
{
    untrackedSince = -1f;
    untrackedReported = false;
}
```

### 2.2 `AlignRigToAnchor` has to stop shouting and stop snapping

Two things in `CameraController2.AlignRigToAnchor` (`:229-293`) are fine once per alignment and
wrong sixty times a second.

**The height guard (`:272-283`).** Today a disagreement past `MaxAnchorHeightDisagreement` forces
`newPos.y = 0f` and logs a warning. Run per-frame, that turns a transient bad localization into
the classroom snapping to this headset's own floor and back — visible, nauseating, and the log
fills at frame rate. Change it to **reject the frame** and keep the last good pose:

```csharp
float anchorAboveMyFloor = anchor.position.y - transform.position.y;
if (Mathf.Abs(anchorAboveMyFloor) > MaxAnchorHeightDisagreement)
{
    // Not a floor calibration difference — a re-localization jump or a badly mapped room. Under
    // per-frame alignment the right response is to leave the rig where it is rather than to
    // half-apply the correction: the previous frame's pose was good, and a stale-by-one-frame
    // classroom is invisible where a classroom snapping to the floor and back is not.
    //
    // Rate-limited, because at frame rate this is a log flood, and because the interesting event
    // is "it started" and "it stopped", not the sixty in between.
    WarnHeightDisagreement(anchorAboveMyFloor);
    return;
}
```

with

```csharp
// Seconds between repeats of the anchor-height warning.
public float HeightWarningIntervalSeconds = 5f;
private float nextHeightWarningAt;

private void WarnHeightDisagreement(float anchorAboveMyFloor)
{
    if (Time.realtimeSinceStartup < nextHeightWarningAt) return;
    nextHeightWarningAt = Time.realtimeSinceStartup + HeightWarningIntervalSeconds;

    Debug.LogWarning("AlignRigToAnchor: the classroom anchor localized " +
                     anchorAboveMyFloor.ToString("F2") + " m from this headset's floor, which is " +
                     "past MaxAnchorHeightDisagreement. Holding the previous alignment. Re-run " +
                     "Space Setup on this headset if it keeps happening.");
}
```

Note this is a **behaviour change with the sign flipped from fix1.md §4.2**: that version fell back
to `y = 0` because it had one chance to produce a pose. With a per-frame loop the previous frame's
pose is strictly better than a fallback, so declining to update wins.

**`SetAligned` / `SetColocated` / `recentered` (`:287-292`).** All three are already idempotent —
`SetAligned` early-outs on the static before raising `LocalAlignmentChanged` (`:309`),
`PlayerControls.SetColocated` early-outs on an unchanged value (`:325`). Leave them; they cost a
comparison per frame and they mean a client that recovers from the untracked path re-announces
itself correctly.

### 2.3 What continuous alignment fixes for free

- **A system recenter becomes invisible.** The next frame re-derives the rig from the anchor's new
  tracking-space pose and the classroom does not move relative to the room. Today it is a permanent
  offset for that one client.
- **Anchor refinement becomes a feature.** The classroom gets *more* accurate as the room map
  improves, instead of drifting away from a snapshot.
- **The reconnect fast path stops being special.** `OnAnchorGroupReceived`'s `Align()` at `:264`
  and `ReAlign`'s at `:372` become "announce", not "the only chance to be correct".
- **Execution order stops mattering** for correctness. A frame read against a stale rig is
  corrected on the next frame instead of being baked in forever.
- **The `RecenterToSeat` interaction gets simpler.** `CameraController2.Update`'s aligned branch
  (`:82-93`) already refuses locomotion and the M/N tilt for an aligned player. With per-frame
  alignment, anything that *did* slip through and move the rig is undone within a frame instead of
  silently persisting.

### 2.4 The one thing it does not fix, and the cheap way to close it

`PlayerControls.Update` (`:189`) samples `myCam` and the hands at default execution order — which
is now *before* the aligner at order 10. On the frame a recenter lands, the head and hand positions
this client broadcasts are computed against the pre-recenter rig: one frame of wrong, for one frame.

That is acceptable, and you should not chase it by juggling execution orders. The correct fix is
the one `fix1.md` §5.5 already recommends for an unrelated reason: move the owner's
`facePos`/`lHPos`/`rHPos` writes into `Application.onBeforeRender`, which runs after every `Update`
*and* after the `TrackedPoseDriver`'s before-render pass (`SecondScene.unity`, `m_UpdateType: 0`).
That single move picks up the current frame's alignment **and** the current frame's tracked poses,
closing both the alignment lag and the ~1.4 cm motion lag fix1.md measured. Do it as a separate
commit after §2 has shipped and been confirmed.

---

## 3. Never report alignment you did not verify

Independent of §2, and 30 minutes.

`OVRSpatialAnchor` exposes both `Localized` (the anchor's `Locatable` component is enabled) and
`IsTracked` (`public bool IsTracked { get; private set; }`, set in `UpdateTransform` from
`flags.IsOrientationTracked() && flags.IsPositionTracked()`). Neither is read anywhere in
`ClassroomAnchor` or `CameraController2`.

The failure this permits is specific and silent:

1. `LoadAndAlignAsync` succeeds, `unbound[0].LocalizeAsync` returns true, `BindTo` is called
   (`:343`).
2. `BindTo` → `InitializeUnchecked` → `UpdateTransform()` (`OVRSpatialAnchor.cs:682`). If
   `TryLocateSpace` does not return valid flags on that frame, `hasPose` is false and **the
   transform is not written** — it stays at `new GameObject("Classroom Anchor")`'s default, which
   is the world origin with identity rotation.
3. `AdoptAnchor` → `Align()` → `AlignRigToAnchor(anchorAtOrigin)` computes `deltaRot = identity`,
   `deltaPos = 0`, and moves the rig **nowhere**.
4. `SetAligned(true)` and `SetColocated(true)` run anyway. This client now reports itself
   co-located, loses locomotion, is skipped by `FindMySeatServerRpc` (`:287-293`), has its head and
   body hidden on every other client — and is sitting in a completely arbitrary frame.

§2's `IsTracked` gate in `HoldAlignment` closes the steady-state case. Close the adoption case too,
in `AdoptAnchor`:

```csharp
private void AdoptAnchor(OVRSpatialAnchor anchor, Guid group)
{
    boundAnchor = anchor;
    currentGroup = group;

    // Do not announce alignment from a pose the runtime has not actually given us yet. The
    // per-frame HoldAlignment will pick it up as soon as it is tracked, and until then this
    // client correctly stays a remote student on its assigned seat.
    if (!anchor.IsTracked)
    {
        Debug.Log("ClassroomAnchor: bound anchor " + anchor.Uuid + " is not tracked yet; " +
                  "alignment will start when it is.");
        return;
    }

    Align();
}
```

That is safe precisely *because* §2 exists — without a per-frame loop, declining to align at
adoption would mean never aligning. Land §2 first.

---

## 4. One anchor for the whole room

Two concrete holes between "the teacher shared an anchor" and "every headset is on that anchor".

### 4.1 `LoadAndAlign` drops requests

`ClassroomAnchor.cs:271-279`:

```csharp
public async void LoadAndAlign(Guid group)
{
    if (busy) return;                      // ← dropped, with no latch

    if (!AnchorsAvailable())
    {
        pendingGroup = group;              // ← latched, correctly
        return;
    }
    ...
```

The `!AnchorsAvailable()` path latches into `pendingGroup` and `Update` (`:105-118`) retries it.
The `busy` path does neither. `LoadAndAlignAsync` can be in flight for a long time —
`MaxLoadAttempts = 5` with `RetrySeconds * n` backoff is up to 60 seconds of waiting, plus up to
`LocalizeTimeoutSeconds = 8` per attempt. Anything that arrives in that window is gone:

- the teacher pressing "Place Room" while a student is mid-load — the student finishes loading the
  **old** group and never hears about the new one;
- a reconnect delivering `anchorGroup` again;
- the student pressing A to re-align.

The result is exactly "different headsets on different anchor points", and it is permanent for that
client until something else happens to fire.

Fix — reuse the mechanism that is already there:

```csharp
public async void LoadAndAlign(Guid group)
{
    // Latch rather than drop. A group change that lands mid-load used to vanish, leaving that
    // client bound to the previous room's anchor with nothing to tell it otherwise — one headset
    // in the class silently aligned to a different point than everyone else.
    if (busy || !AnchorsAvailable())
    {
        pendingGroup = group;
        return;
    }
    ...
```

and in `Update`, let the latched group win over an in-flight load rather than waiting for it:

```csharp
if (!busy && seats != null && AnchorsAvailable())
{
    if (placementRequested && !anchorPlaced) { ... }
    else if (pendingGroup != Guid.Empty && pendingGroup != currentGroup)
    {
        Guid group = pendingGroup;
        pendingGroup = Guid.Empty;
        LoadAndAlign(group);
    }
    else
    {
        // Same group we are already on and already bound — nothing to load.
        pendingGroup = Guid.Empty;
    }
}
```

The `pendingGroup != currentGroup` test is what stops a re-align press during a successful load
from restarting it.

### 4.2 Publish the anchor UUID, not just the group

`LoadAndAlignAsync:308` takes `unbound[0]` with no check on `unbound.Count`. Today the teacher
mints a fresh `Guid.NewGuid()` per placement (`:217`) so a group should contain exactly one anchor
— but "should" is doing real work there, the ordering of that list is not documented as stable, and
`PlaceClassroomHere` (`:398-419`) exists specifically so the teacher can place the room again.

Since the requirement is literally "all headsets align from the same anchor point", make it
checkable rather than assumed:

- Add a second server-written `NetworkVariable<FixedString64Bytes> anchorUuid` next to
  `anchorGroup` on `seatControl`, published in the same call as the group.
- In `LoadAndAlignAsync`, select by UUID and say so when you cannot:

```csharp
if (result.Success && unbound.Count > 0)
{
    if (unbound.Count > 1)
    {
        Debug.LogWarning("ClassroomAnchor: group " + group + " returned " + unbound.Count +
                         " anchors. Selecting by the published UUID; anything else risks two " +
                         "headsets aligning to different points in the room.");
    }

    int index = IndexOfPublishedUuid(unbound);   // -1 if the UUID is not in the list
    if (index < 0)
    {
        // Do NOT fall back to unbound[0]. Being on the wrong anchor looks like working software
        // and is worse than being unaligned, which at least puts the student on a seat and
        // leaves everyone's heads visible.
        Debug.LogWarning("ClassroomAnchor: the published anchor UUID is not in group " + group +
                         "; not aligning.");
        ShowStatus("Could not find the classroom anchor.\nUsing your assigned seat.");
        currentGroup = group;
        return;
    }
    ...
```

with

```csharp
/// <summary>
/// Which of the loaded anchors is the one the teacher actually published. Returns -1 rather than
/// guessing: a group with an unexpected anchor in it is the failure mode where two headsets end
/// up on different points in the room, so it has to be visible, not smoothed over.
/// </summary>
private int IndexOfPublishedUuid(List<OVRSpatialAnchor.UnboundAnchor> unbound)
{
    Guid wanted;
    if (seats == null || !seats.TryGetAnchorUuid(out wanted)) return -1;

    for (int i = 0; i < unbound.Count; i++)
    {
        if (unbound[i].Uuid == wanted) return i;
    }
    return -1;
}
```

`seatControl.TryGetAnchorUuid` mirrors the existing `TryGetAnchorGroup` (`seatControl.cs:80-83`)
exactly, against the new `anchorUuid` variable.

- Log the bound UUID on every client at adoption and surface it in the probe (§5). Then "are these
  two headsets on the same anchor?" is a question you can answer by reading two debug boxes,
  instead of inferring it from whether the cones look right.

### 4.3 Where the anchor is placed, while you are here

`CreateSaveAndShareAsync` (`:183-239`) creates the `GameObject` at world `(0,0,0)` and adds
`OVRSpatialAnchor`. The component captures its pose in `Start()` — the *next* frame —
via `GetTrackingSpacePose()` (`OVRSpatialAnchor.cs:745-755`, `CreateSpatialAnchor` at `:757-777`).
If the rig moves between the `AddComponent` and that `Start()`, the anchor is created at a
different physical point than intended.

The window is one frame and the teacher is standing still at recenter time, so this is unlikely to
be what anyone has seen. But it is free to remove and it removes a whole category of question:
create the `GameObject` **disabled**, set the pose, then enable it, so `Start()` cannot run before
the pose is final.

---

## 5. Instrument it first

You cannot tell any of §2-§4 working from lucky. The existing `ColocationProbe` (attached to
`XRRig`, `SecondScene.unity:1452`) already prints through the in-headset debug box; extend it with
the three numbers that make this round's story visible.

```csharp
// Add to ColocationProbe.

private int recenterCount;
private int lastRecenterCount;

void OnEnable()
{
    // Every system-initiated recenter of the tracking origin. OVRDisplay polls
    // OVRPlugin.GetLocalTrackingSpaceRecenterCount() every frame on Quest and raises this
    // (OVRDisplay.cs:147-161), so it catches the ones the app never asked for — which are exactly
    // the ones that used to slide a one-shot alignment out of the shared frame.
    if (OVRManager.display != null) OVRManager.display.RecenteredPose += OnRecentered;
}

void OnDisable()
{
    if (OVRManager.display != null) OVRManager.display.RecenteredPose -= OnRecentered;
}

private void OnRecentered()
{
    recenterCount++;
    Debug.Log("probe RECENTER #" + recenterCount + " — the tracking origin just moved.");
}
```

and in the existing per-second line, append the anchor's own state:

```csharp
ClassroomAnchor anchors = ClassroomAnchor.Instance;
line += string.Format(" | anchored={0} tracked={1} uuid={2} recenters={3}",
    anchors != null && anchors.IsAnchored,
    anchors != null && anchors.IsAnchorTracked,
    anchors != null ? anchors.BoundUuidShort : "-",
    recenterCount);
```

`IsAnchored` already exists (`ClassroomAnchor.cs:67`); the other two are one line each next to it,
and both must tolerate a null `boundAnchor`:

```csharp
public bool IsAnchorTracked { get { return boundAnchor != null && boundAnchor.IsTracked; } }

// First 8 characters. Enough to compare two debug boxes across a room, short enough to fit in one.
public string BoundUuidShort
{
    get { return boundAnchor == null ? "-" : boundAnchor.Uuid.ToString().Substring(0, 8); }
}
```

What the numbers should say:

| Reading | Meaning |
|---|---|
| `recenters` ticks up and the cones go wrong at the same moment | §1.3a confirmed. This is the whole bug. |
| `recenters` ticks up and nothing moves | §2 is working. |
| `tracked=False` for more than a moment | §3's path. That client is not really in the room, or the room is badly mapped. |
| `uuid` differs between two headsets | §4 confirmed — they are on different anchors. |
| `head.y ≈ 1.36` on a standing adult, or `≈ 2.7` | `Camera Offset` never got zeroed (§1.3d). Every other number is meaningless until this is fixed. |

Take a baseline **before** changing anything: both headsets aligned, both users standing still,
then have one user long-press the Meta button to force a recenter and watch what happens to the
other user's view of them. If that reproduces the report, §2 is the whole fix and you can skip
straight to it.

---

## 6. Head and body always inactive

Requested behaviour, and independent of everything above. Three places, so that there is no
first-frame flash and no path that can turn them back on.

### 6.1 What these objects actually are

`Player.prefab`'s five children, in the order `PlayerControls.OnNetworkSpawn` (`:82-93`) indexes
them:

| Index | Object | What it is |
|---|---|---|
| 0 | *(nested prefab instance)* | `Assets/tornado.fbx` — **the body** |
| 1 | `Username` | `RectTransform` + `TextMeshPro`, the nametag |
| 2 | `PlayerLeft` | scale 0.2, contains the `OculusHandPinchArrowBlended` cone at local z −0.22 |
| 3 | `PlayerRight` | same |
| 4 | `mainFace` | plain `GameObject`, contains a nested `Assets/face.obj` instance — **the head** |

Note the asymmetry, because it decides how you edit them: `mainFace` is a plain GameObject defined
in `Player.prefab`, so its `m_IsActive` is a normal field (line 384). The body is a **nested prefab
instance**, so unticking it records an `m_IsActive` override inside the `PrefabInstance` block
(starting line 508). Do that one in the Editor rather than by hand-editing YAML.

### 6.2 The change

Keep the colocation logic — do not delete it. It is correct, it is documented, and the request is
"for now". Put it behind a switch so turning it back on is one tick.

In `PlayerControls`, next to the other tunables:

```csharp
// Master switch for the remote avatar's head and body. Off: they never render, for anybody,
// co-located or not — which is what was asked for while the alignment work in fix2.md §2-§4 is
// in flight, because a head drawn in the wrong place is worse than no head at all.
//
// The colocation logic below is intact and correct; ticking this restores it. What it does NOT
// restore is the reason it was switched off: until alignment is continuous, "co-located" is a
// claim this client cannot always back up (fix2.md §3), so the head was appearing exactly when
// the alignment had silently failed.
public bool ShowRemoteHeadAndBody = false;
```

`ApplyAvatarVisibility` (`:178-186`) becomes:

```csharp
private void ApplyAvatarVisibility()
{
    if (body == null || face == null) return;

    bool visible = false;

    if (ShowRemoteHeadAndBody)
    {
        bool sameRoom = colocated.Value && CameraController2.LocalIsAligned;
        visible = !sameRoom;
    }

    body.gameObject.SetActive(visible);
    face.gameObject.SetActive(visible);
}
```

and it has to be called on the **owner** too, which it currently is not. The owner branch
(`:113-119`) already deactivates all five children, so this is belt and braces rather than a fix —
but it means there is exactly one function that decides, and no second code path that could
disagree:

```csharp
if (IsOwner)
{
    for (int i = 0; i < this.transform.childCount; i++)
    {
        this.transform.GetChild(i).gameObject.SetActive(false);
    }
}
else
{
    ApplyAvatarVisibility();

    colocatedHandler = (oldVal, newVal) => ApplyAvatarVisibility();
    colocated.OnValueChanged += colocatedHandler;

    localAlignmentHandler = ApplyAvatarVisibility;
    CameraController2.LocalAlignmentChanged += localAlignmentHandler;
}
```

— unchanged, in other words. The `!IsOwner` guard is still load-bearing for the reason its comment
gives (`:122-124`). Leave the subscriptions in place even though they now flip nothing: they are
cheap, `OnNetworkDespawn` (`:144-160`) already unsubscribes them correctly, and removing and
restoring them is how the reconnect handler leak came back last time.

### 6.3 And in the prefab

`OnNetworkSpawn` is the earliest this code can run, and it is not the first frame the object
exists. Set both inactive in `Player.prefab` as well:

- `mainFace` → untick, or `m_IsActive: 1` → `0` at line 384.
- the tornado instance (child 0) → untick in the Editor; it writes an `m_IsActive` modification
  into the `PrefabInstance` at line 508.

`PlayerControls.Update` goes on writing `face.position` into a deactivated object every frame
(`:219-223`). That is legal and free — `Transform.GetChild` returns inactive children and assigning
`.position` to one is fine — and it is what makes re-enabling a single `SetActive`. The existing
comment at `:172-176` says so; keep it.

**Do not delete the objects.** Every index in `OnNetworkSpawn:82-93` is hardcoded, so removing
child 0 shifts `Username`, `PlayerLeft`, `PlayerRight` and `mainFace` down one and mis-binds all
four with no compile error. The comment at `:89-92` already warns about this.

### 6.4 The nametag is now the entire avatar

With the head and body off for everyone, a remote player is **two cones and a nametag** — and for
anyone not co-located, that is all the presence there is. Two consequences worth deciding on rather
than discovering:

- The `NameTagAboveEyes = 0.28f` clearance (`:32`) was chosen to clear a *real* head seen through
  passthrough. That is still right for co-located users and now slightly high for remote ones.
  Leave it; one number that is right in the case that matters beats two.
- `usernameTransform.rotation = Quaternion.LookRotation(-lookDirection)` (`:208`) points the tag's
  +Z *away* from the viewer. `fix1.md` §2.4 flagged this and it has evidently been fine in practice
  — but the tag is now carrying more weight, so if anyone reports mirrored text, that minus sign is
  the culprit.

---

## 7. Two smaller things in the same code

Neither is the reported bug. Both are in the lines you will be editing anyway.

**`Quaternion.LookRotation` degenerates.** `PlayerControls.Update:210-218` reconstructs remote hand
rotation from a forward vector:

```csharp
playerLeft.rotation = Quaternion.LookRotation(lHRot.Value);
```

With no explicit up vector this uses world up, so (a) remote hands never roll, and (b) when a
controller points within a degree or so of straight up or straight down the result is
ill-conditioned and the cone flips. A user pointing at the ceiling to gesture at a graph hits this.
`faceRot` at `:222` has the same problem when someone looks straight up.

The fix is the one `fix1.md` §5.4 describes — make `lHRot`/`rHRot`/`faceRot`
`NetworkVariable<Quaternion>` and assign the rotation directly. **This changes the wire format**, so
every headset must be flashed in the same session. Worth bundling with §2 if you are already
reflashing the whole class for that.

**`ClassroomAnchor` is provisioned at runtime.** `EnsureInstance()` (`:71-81`) creates the
`Anchor Manager` GameObject; it is not in `SecondScene` (confirmed — the script GUID appears
nowhere in the scene file). That is deliberate and documented (`:24-28`), and it works. But with
`[DefaultExecutionOrder(10)]` now mattering for correctness, a runtime-created component is one
more thing that is true only because nothing has disturbed it. Consider placing it in the scene on
`XRRig` and leaving `EnsureInstance` as the fallback it was written to be.

---

## 8. Test plan

Two headsets, one room, and they should be a Quest 2 and a Quest 3 — a matched pair hides the floor
disagreement `fix1.md` §4 was about, and you want that still fixed.

**Baseline first,** with the §5 probe, before changing anything. Both aligned, both standing still,
write down `uuid`, `recenters`, and where the other person's cones sit relative to their real
controllers.

1. **Forced recenter.** User A long-presses the Meta button. `recenters` ticks on A's probe.
   *Before §2:* B's view of A jumps and stays wrong. *After §2:* nothing visible moves. This is the
   single test that proves the fix.
2. **Take the headset off and put it back on.** Same expectation. This is the one that happens by
   accident in a real class.
3. **Cones, tip to tip.** Both users touch right controllers. Each sees the other's cone meeting
   their own. Then each rotates their wrist through full range — the cone stays attached.
4. **Nametag.** Each tag floats clear above the other person's real head in passthrough, standing
   and seated, at two noticeably different user heights.
5. **Strokes on a real edge.** A draws along a real table edge; B sees it on the edge. Force a
   recenter on B and check it is *still* on the edge. Swap roles.
6. **Same anchor.** Both probes show the same `uuid`. Then the teacher presses "Place Room" again
   while a student is mid-load (§4.1) — both must end up on the *new* uuid, not one on each.
7. **Untracked anchor.** Cover the headset cameras or walk into an unmapped corridor.
   `tracked=False`, the classroom holds its last pose rather than snapping, and the status label
   appears after `UntrackedWarningSeconds`. Walk back — it re-acquires with no user action.
8. **Reconnect.** Wifi off and on. `NetworkReconnectHandler` respawns the player object, `mySeat`
   changes, `InitializePosition` fires. Alignment, cones and nametag survive; `uuid` is unchanged.
9. **Head and body.** Never visible, on any client, aligned or not, co-located or not, owner or
   remote — including the first frame after a player joins (§6.3). Tick
   `ShowRemoteHeadAndBody` on one client and confirm the old behaviour comes back, then untick it.
10. **Remote student.** One headset in a different room. Still gets a seat, still has locomotion,
    sees two cones and a nametag per person, and `anchored=False` on the probe.
11. **Editor still runs.** `ClassroomAnchor.AnchorsAvailable()` (`:468-471`) no-ops the anchor
    system with no HMD, and `HoldAlignment` early-returns on `boundAnchor == null`. The
    `OVRManager.display` subscription in §5 must be null-guarded — it is null in the Editor without
    a headset.

---

## 9. Files touched

| File | Change | Section |
|---|---|---|
| `Assets/Scripts/ClassroomAnchor.cs` | `[DefaultExecutionOrder(10)]`; `HoldAlignment()` per frame; `IsTracked` gate + hysteresis; `Align()` becomes announce-only | §2.1, §3 |
| `Assets/Scripts/CameraController2.cs` | Height guard rejects the frame instead of forcing `y = 0`; rate-limited warning | §2.2 |
| `Assets/Scripts/ClassroomAnchor.cs` | Latch `busy` requests into `pendingGroup`; select the anchor by published UUID; create the anchor GameObject disabled | §4 |
| `Assets/Scripts/seatControl.cs` | `anchorUuid` NetworkVariable published alongside `anchorGroup` | §4.2 |
| `Assets/Scripts/ColocationProbe.cs` | `RecenteredPose` subscription; anchor uuid / tracked / recenter count in the status line | §5 |
| `Assets/Scripts/PlayerControls.cs` | `ShowRemoteHeadAndBody = false`; `ApplyAvatarVisibility` unconditional | §6.2 |
| `Assets/Prefabs/Player.prefab` | `mainFace` inactive; tornado instance inactive | §6.3 |

Land §2 on its own and confirm it against test 1 before touching anything else — it is the change
that should make the reported symptom disappear, and you want one suspect if it does not. §3 must
not ship before §2 (it declines to align at adoption, which only works if something else keeps
trying). §4 and §6 are independent of both and of each other.

---

## 10. Things not to do

- **Do not add a periodic timer that re-aligns every N seconds.** It is the same one-shot with more
  chances to be wrong, and it makes the classroom lurch on a schedule. Per-frame alignment is
  cheaper than it sounds — the `TryLocateSpace` call is already being made by
  `OVRSpatialAnchor.Update()` regardless.
- **Do not turn off `OVRManager.AllowRecenter` to "stop the recenters".** It suppresses the app
  applying them; it does not stop the runtime moving the tracking origin, and it breaks the user's
  ability to recenter deliberately. §2 makes recenters harmless, which is strictly better than
  making them invisible.
- **Do not fall back to `unbound[0]` when the published UUID is missing.** §4.2. A client on the
  wrong anchor looks like working software; a client that failed to align gets a seat and behaves
  correctly as a remote student.
- **Do not delete the head and body objects from the prefab.** §6.3 — every child index in
  `OnNetworkSpawn` is hardcoded.
- **Do not move the world instead of the rig**, and **do not take pitch or roll from the anchor.**
  Both still hold for the same reasons `fix1.md` §8 and `classroomAnchorUpdate.md` §1.4 give.
- **Do not re-enable the per-frame seat lock.** `CameraController2.cs:62-81` — unchanged from
  `MRUpdate.md` §6.2.
- **Watch out for the two-handed resize.** `LineDrawer.cs:257` reparents the whole `Drawings` tree
  under `Middle` and scales it, locally and unreplicated. For a co-located group that silently
  breaks the shared frame for everyone who did not do it. Out of scope here, but it is the next
  thing that will look like "alignment is inconsistent" once §2 has fixed the real one.
