# fix1.md — misplaced hand cones and nametags in colocated MR

Two defects found in a two-headset colocation test (Quest 3 hosting/joining alongside a Quest 2,
both physically in the same room, both re-aligned with the "Re-Align" control):

1. Viewed from the Quest 2, the Quest 3 user's hand cones sat **just below** their real controllers.
   Viewed from the Quest 3, the Quest 2 user's cones looked correct.
2. For **both** users, the nametag rendered **across the face** instead of above the head.

**Audience:** the developer doing the work. Every claim below cites a real file, line, or serialized
value in this repo as of 2026-08-13, branch `mr-passthrough`, Unity 6000.5.x, Meta XR Core SDK
205.0.0, Oculus XR Plugin 4.5.4 (`Packages/manifest.json`), Netcode for GameObjects 2.13.0. Read
`MRUpdate.md` §6.1 (tracking origin: eye level → floor level) and `classroomAnchorUpdate.md` §3.3
(alignment) first — both defects are consequences of that work.

---

## 0. Summary

| # | Symptom | Cause | Certainty | Fix | Where |
|---|---|---|---|---|---|
| 1 | Nametag across the face | The tag is pinned **1.43 m above the avatar root**, and the root moved from "eye height − 1.36 m" to "the real floor" when the tracking origin changed. The floor no longer predicts the head. | **Certain.** Arithmetic, reproducible in the Editor, symmetric across users — which is exactly what was observed. | Drive the tag's world position from the head pose each frame instead of from a fixed height above the floor. ~6 lines. | §2 |
| 2a | Remote hands vertically offset | `CameraController2.AlignRigToAnchor` throws away the anchor's **height** (`newPos.y = 0f`, `:252`). The two headsets share a horizontal frame but each keeps its own idea of where the floor is. | **The defect is certainly present.** Whether it is what you *saw* is a 5-minute measurement. | Delete the y-zeroing; align in all three axes. ~10 lines. | §3, §4 |
| 2b | …and asymmetric between the two headsets | The avatar cone hangs off a hidden **20 cm lever arm** along the grip's forward axis (`PlayerControls.cs:193-194`), authored by eye against Quest 2 Touch v3 controllers. Touch Plus does not put the tracked pose in the same place relative to the plastic. | **Plausible, unmeasured.** Explains the asymmetry that 2a alone does not. | Remove the lever arm, then calibrate one number per controller generation. | §5 |

Do §2 first — it is independent, certain, and cheap. Do §3's measurement before writing any of §4
or §5, because it tells you how to split the observed error between 2a and 2b.

**Estimated effort:** §2 is 30 minutes. §3 is a 30-minute two-headset session. §4 is an hour plus
retesting. §5 is half a day, most of it measurement. All of it needs two headsets in one room; none
of it can be verified in the Editor.

---

## 1. Why these two defects showed up together, and only now

`PlayerControls.ApplyAvatarVisibility` (`:149-157`) hides a co-located player's **head and body** —
their real head is already visible through passthrough, so a virtual copy on top is noise. The
nametag is deliberately kept (`:146-147`: "with the head gone it is the only thing left that says
whose hands those are").

So in a co-located test the only things drawn for a remote player are **two cones and a nametag** —
precisely the two things that are wrong. Everything that was tuned by eye in the seated-VR era, and
that the head and body were previously hiding, is now the entire avatar.

---

## 2. Defect 1 — the nametag (certain, fix this first)

### 2.1 Evidence

`Assets/Prefabs/Player.prefab:53-71` — the `Username` object is a `RectTransform` with

```yaml
m_AnchoredPosition: {x: 0, y: 1.43}
```

With a plain `Transform` as its parent, that anchored position becomes a local position of
`(0, 1.43, 0)`. The tag is **1.43 m above the avatar root**, and nothing in the code ever moves it —
`PlayerControls.Update` sets only its *rotation* (`:164-165`), never its position.

Now follow the root. Before the MR conversion (`git show 82ab61d:Assets/Scripts/PlayerControls.cs`):

```csharp
Vector3 offset = new Vector3(0, 1.36f, 0);
this.transform.position = myCam.position - offset;      // root = eyes − 1.36 m
```

Today (`PlayerControls.cs:190`):

```csharp
this.transform.position = new Vector3(myCam.position.x, rig.position.y, myCam.position.z);
```

The tracking origin used to be eye-level — `Assets/Scenes/SecondScene.unity:1359`,
`m_CameraYOffset: 1.36144` — so `myCam.position.y` was **1.36 for everybody, whatever their real
height**. The root landed at y ≈ 0 and the tag at eyes + 0.07 m: just above the head, for everyone,
because the same 1.36 assumption was baked in twice and cancelled out.

`MRUpdate.md` §6.1 switched the origin to the floor (`OculusSettings.asset`,
`EnableTrackingOriginStageMode: 1`; `SecondScene.unity:1357`, `m_TrackingOriginMode: 2`). That
removed the 1.36 assumption from the head — `myCam.position.y` is now each user's real eye
height — but the 1.43 in the prefab still encodes it. The two no longer cancel:

| Real eye height | Tag world y (floor + 1.43) | Tag relative to eyes | What you see |
|---|---|---|---|
| 1.20 m (seated) | 1.43 | +0.23 m | correct-looking, floating above |
| 1.45 m | 1.43 | −0.02 m | on the brow |
| 1.60 m | 1.43 | −0.17 m | **across the face** |
| 1.75 m | 1.43 | −0.32 m | at the collarbone |

Two standing adults both land in the "across the face" band. That is the reported symptom, and it
explains why it affected both users equally regardless of which headset they wore.

### 2.2 The fix

Anchor the tag to the **head pose**, which is already networked, instead of to the floor.
`facePos` (`PlayerControls.cs:32`) is owner-written every frame at `myCam.position − 0.36 m`
(`:186`, `:191`) — that 0.36 is the offset from the eye point down to the `mainFace` mesh pivot.
Add the same number back to recover the eye point.

In `PlayerControls`, add two fields:

```csharp
// The mainFace mesh pivot sits this far below the eye point. Used by the owner to write
// facePos and by everyone else to recover the eye point from it, so it is one constant
// rather than the same magic number in two places.
private const float FaceBelowEyes = 0.36f;

// Nametag clearance above the eye point. Must clear the top of a real head seen through
// passthrough, not just the top of the virtual one — the virtual head is hidden for
// co-located players (ApplyAvatarVisibility).
public float NameTagAboveEyes = 0.28f;
```

Replace the `!IsOwner` block at `:162-183`:

```csharp
if (!IsOwner)
{
    // Position before rotation: the billboard is derived from where the tag IS, so
    // computing it first also removes a one-frame lag that was there before.
    usernameTransform.position = facePos.Value +
        new Vector3(0f, FaceBelowEyes + NameTagAboveEyes, 0f);

    Vector3 lookDirection = myCam.position - usernameTransform.position;
    usernameTransform.rotation = Quaternion.LookRotation(-lookDirection);

    playerLeft.position = lHPos.Value;
    // ... rest unchanged
```

and in the owner branch at `:186`, use the constant so the two can never drift apart:

```csharp
Vector3 faceOffset = new Vector3(0, FaceBelowEyes, 0);
```

### 2.3 Why this shape of fix, and not just a new number in the prefab

Bumping the prefab's `m_AnchoredPosition.y` from 1.43 to ~1.95 would make it look right for one
person of one height standing up. It would be wrong again for a shorter student, wrong for anyone
sitting down, and wrong the moment a teacher leans over a desk. The height of the tag is a property
of the head, not of the room.

Three further things fall out of driving the position from `facePos`:

- It stops depending on the avatar root's synced position at all. The root is synced by a
  `NetworkTransform` on the prefab (`Player.prefab`, component `5921838794062618373`, position-only,
  world space, interpolated) which is **server-authoritative by default in NGO**; a client writing
  `this.transform.position` locally at `:190` is relying on behaviour worth not relying on.
  `facePos` is an explicitly owner-writable `NetworkVariable` and has no such ambiguity.
- The root's y is about to stop being 0 anyway — see §4.3.
- It is one place, so the seated case and the standing case are the same code path.

After the change the prefab's 1.43 is dead data. Zero `m_AnchoredPosition.y` in `Player.prefab` so
the next person does not spend an afternoon on it.

### 2.4 While you are in there

`usernameTransform.rotation = Quaternion.LookRotation(-lookDirection)` points the tag's **+Z away
from the viewer**. TextMeshPro generates its mesh readable from +Z, so this reads as mirrored text
unless something else compensates. It has evidently been fine in practice — but if you notice
mirrored nametags after this change, the minus sign is the culprit, not the new position.

---

## 3. Do this measurement before touching the hands

There are two independent mechanisms that both produce "the other person's cone is a few centimetres
off", and they need different fixes. Thirty minutes of measurement here saves a day of guessing.

### 3.1 The two mechanisms, and how they differ

Write δ for the amount the two headsets disagree about where the floor is, and ε for the amount the
Quest 3's tracked controller pose differs from the Quest 2's relative to the plastic.

| | Mechanism | Sign as seen from Quest 2 (looking at Q3) | Sign as seen from Quest 3 (looking at Q2) | Also affects |
|---|---|---|---|---|
| δ | Vertical frame mismatch (§4) | +δ | −δ | head, nametag, **and every stroke they draw** |
| ε | Controller geometry (§5) | +ε | 0 (the offsets were authored against these controllers) | hands only |

δ alone is **antisymmetric**: one headset sees the other's hands low, the other sees them high by the
same amount. The report says one direction looked wrong and the other looked fine — which is what
δ + ε looks like when the two add in one direction and δ alone is small enough to pass in the other.
Expect to find both.

### 3.2 Measuring δ — five minutes, no networking, no tape measure

`rig.position.y` is the tracking-space origin, which under floor mode **is** the headset's estimate
of the floor. So: run the app on both headsets and **rest both headsets on the same table**, side by
side, upright. Read each one's reported camera height. Two identical physical heights that read
differently differ by exactly δ.

This is very likely to be nonzero. The Quest 3 derives floor height from its depth sensor during
Space Setup; the Quest 2 has no depth sensor and uses whatever the user pointed the controller at
during boundary setup, which drifts and is commonly a few centimetres out. Nothing in the current
code corrects for that (§4.1).

### 3.3 Measuring the total — ten minutes, two people

Both users hold their right controllers physically touching, tip to tip, and hold still. On each
headset, the local hand's world y and the remote hand's broadcast y should be identical. The
difference is the total error that headset sees.

Then: `total seen from Q2 − δ = ε`.

### 3.4 The probe

Drop this on `XRRig`. It prints through the existing in-headset debug box (`DebugLog.cs:46`, on
`DebugLeft` under `Left Hand`), so you do not need `adb logcat` or a tether.

```csharp
// Assets/Scripts/ColocationProbe.cs
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Diagnostic for fix1.md §3. Prints, once a second, the numbers that separate a vertical
/// frame error from a controller-geometry error. Attach to "XRRig"; the output lands in the
/// in-headset debug box via DebugLog. Delete it, or disable the component, when you are done —
/// it logs forever and the box only holds ten lines.
/// </summary>
public class ColocationProbe : MonoBehaviour
{
    public float IntervalSeconds = 1f;

    private float nextAt;
    private Transform cam;
    private Transform rightHand;

    void Update()
    {
        if (Time.realtimeSinceStartup < nextAt) return;
        nextAt = Time.realtimeSinceStartup + IntervalSeconds;

        if (cam == null && Camera.main != null) cam = Camera.main.transform;
        if (rightHand == null)
        {
            GameObject go = GameObject.Find("Right Hand");
            if (go != null) rightHand = go.transform;
        }
        if (cam == null || rightHand == null) return;

        // rig.y IS this headset's idea of the floor: XROrigin is in floor tracking mode
        // (SecondScene.unity:1357), so the rig transform's origin is the tracking origin.
        string line = string.Format("probe rig.y={0:F3} head.y={1:F3} rH.y={2:F3} aligned={3}",
            transform.position.y, cam.position.y, rightHand.position.y,
            CameraController2.LocalIsAligned);

        PlayerControls[] players = FindObjectsByType<PlayerControls>(FindObjectsSortMode.None);
        for (int i = 0; i < players.Length; i++)
        {
            PlayerControls p = players[i];
            if (p == null || !p.IsSpawned || p.IsOwner) continue;

            line += string.Format(" | {0} head.y={1:F3} rH.y={2:F3} coloc={3}",
                p.playerName.Value.ToString(), p.facePos.Value.y, p.rHPos.Value.y,
                p.GetIsColocated());
        }

        Debug.Log(line);
    }
}
```

### 3.5 Two things to rule out first, because they are free

- **Both headsets are running the same build.** A stale APK on one of them makes every number in
  this document meaningless. Check the install date on both before anything else.
- **Both headsets actually got stage/floor tracking.** If one falls back to device-relative tracking,
  `XROrigin` applies `m_CameraYOffset: 1.36144` and that user is off by (1.36 − their real eye
  height) — 20-30 cm, not 3. The probe's `head.y` catches this instantly: a standing adult reading
  1.36 exactly is in the fallback.

---

## 4. Fix for δ — align vertically as well as horizontally

### 4.1 What the code does now

`CameraController2.AlignRigToAnchor` (`:224-262`) computes an exact rigid transform that puts the
shared anchor on the world origin:

```csharp
Quaternion deltaRot = Quaternion.Inverse(Quaternion.LookRotation(flatForward.normalized, Vector3.up));
Vector3 deltaPos = -(deltaRot * anchor.position);
Vector3 newPos = deltaRot * transform.position + deltaPos;
newPos.y = 0f;                                            // ← line 252
transform.SetPositionAndRotation(newPos, deltaRot * transform.rotation);
```

The math on lines 243-246 is right. Writing the rig as `world = R·x + t`, and `x_a` for the anchor in
tracking space, the new pose satisfies `R'·x_a + t' = D(R·x_a + t) − D·a = D·a − D·a = 0` — the
anchor lands exactly on the origin in **all three axes**.

Line 252 then throws the vertical third of that away. The comment justifying it says the floor
tracking origin "already puts y = 0 on the real floor on every headset". That is true of each
headset **in its own tracking space** and is exactly the assumption that does not survive two
headsets: each one puts y = 0 on *its own estimate* of the floor, and those estimates are not the
same estimate. The shared anchor is the only object in the system that knows the real answer, and
line 252 is where that answer is discarded.

The comment's second reason — that the y-zeroing undoes height accumulated by the joystick translate
along `RightHand.forward` (`:115`) — is satisfied by the correct math anyway. `anchor.position` is a
*world* position, so it already reflects whatever y the rig has drifted to, and the delta cancels it.
Removing line 252 fixes that case rather than breaking it.

### 4.2 The change

```csharp
Vector3 newPos = deltaRot * transform.position + deltaPos;

// Take the anchor's height too, instead of trusting this headset's own floor. The anchor is
// created at the teacher's floor (ClassroomAnchor.CreateSaveAndShareAsync:189-190 places it at
// Vector3.zero, after the teacher has been recentered), so world y = 0 is still the floor —
// what changes is that it is now ONE floor, the teacher's, rather than each headset's private
// estimate of its own. Two headsets in one room routinely disagree by a few centimetres: the
// Quest 3 derives floor height from the depth sensor, the Quest 2 from whatever the user
// pointed at during boundary setup. That disagreement was going straight into every remote
// avatar, every remote nametag and every remote stroke.
//
// deltaRot is yaw-only, so it does not mix y with x/z: this is a pure vertical correction and
// cannot introduce lean.
float anchorAboveMyFloor = anchor.position.y - transform.position.y;
if (Mathf.Abs(anchorAboveMyFloor) > MaxAnchorHeightDisagreement)
{
    // Not a floor calibration difference — a re-localization jump or a badly mapped room.
    // Dropping the whole classroom through the floor is worse than a few centimetres of
    // avatar error, so keep the old behaviour and say so.
    Debug.LogWarning("AlignRigToAnchor: the classroom anchor localized " +
                     anchorAboveMyFloor.ToString("F2") + " m from this headset's floor, which is " +
                     "past MaxAnchorHeightDisagreement. Ignoring the vertical correction. Re-run " +
                     "Space Setup on this headset if it keeps happening.");
    newPos.y = 0f;
}

transform.SetPositionAndRotation(newPos, deltaRot * transform.rotation);
```

with, next to the other tunables at the top of the class:

```csharp
// A shared anchor placed at the teacher's floor should localize within a few centimetres of
// this headset's own floor. Anything past this is a tracking failure, not a calibration
// difference. Generous on purpose — a teacher standing on a step counts as legitimate.
public float MaxAnchorHeightDisagreement = 0.25f;
```

The operation stays idempotent: it still drives the anchor exactly onto the origin, so re-aligning
any number of times is still a no-op. `ClassroomAnchor.ReAlign` (`:370-392`) and the reconnect path
(`:257-269`) need no change.

### 4.3 Knock-on effects — read these before testing

- **`rig.position.y` stops being 0.** After alignment it becomes this user's own floor expressed in
  shared coordinates — a couple of centimetres either side of 0. That is correct and it is what you
  want at `PlayerControls.cs:190`: the avatar root sits at the user's real feet. It is also a second
  reason the nametag must not hang off the root (§2.3).
- **World y = 0 is now the teacher's floor.** Everyone inherits the host's floor calibration. If the
  host's floor is badly set, everyone is consistently wrong together — which is the correct failure
  mode for a shared frame, and much easier to diagnose than everyone being differently wrong.
- **Non-aligned students are untouched.** `RecenterToSeat` (`:171-205`) still pins them to
  `y = 0`, and the `IsAligned` early-out at `:173` means they never reach this code.
- **Drawings move too.** Strokes made by a user whose floor was off by δ will shift by δ for the
  other user after this change. That is the fix working. It is also the best confirmation test:
  draw a line along a real table edge on one headset and look at it from the other (§6).

---

## 5. Fix for ε — the hand marker's hidden lever arm

### 5.1 What is actually being drawn

The cone is not at the controller. It is at the end of a chain of hand-tuned offsets:

| Step | Value | Source |
|---|---|---|
| Tracked pose | grip pose of `XRNode.Left/RightHand` | `SecondScene.unity:410-411` and `:1001-1002` — legacy `TrackedPoseDriver`, `m_Device: 1` (controller), `m_PoseSource: 4/5` |
| Broadcast point | grip **+ 0.20 m along grip forward** | `PlayerControls.cs:193-194` |
| Cone parent | scale 0.2 | `Player.prefab:29`, `:427` |
| Cone offset | local z −1.22 (right) / −1.23 (left) → **−0.244 m / −0.246 m** along forward | `Player.prefab:636-637`, `:753-757` |
| Cone scale | 15, i.e. net 3 | `Player.prefab:611-622`, `:730-742` |
| Mesh extent | `OculusHandPinchArrowBlended`, local z 0.010…0.076 → **0.030…0.227 m** at net scale | `Player.prefab` AABB overrides |

Net: the visible cone runs from about **1 cm behind the tracked grip origin to about 18 cm in front
of it**, along the grip's forward axis. The +0.20 in code and the −0.244 in the prefab very nearly
cancel; what survives is a lever arm. Two symptoms follow:

- Rotate your wrist and the cone body sweeps through a ~18 cm arc. Any difference in where the
  runtime puts the grip pose — position **or** orientation — is amplified along that arm.
- Left and right were tuned separately and disagree by 1 cm of local units. Nobody has ever had a
  reason to notice.

Note also that the app's own drawing point is somewhere else again: `Left Dot` / `Right Dot` sit at
hand-local `(0, 0, 0.12)` (`SecondScene.unity:1078-1079`, `:2334-2335`), and `LineDrawer` draws from
those (`:96-97`, `:134-135`). So the thing a remote user sees as "your hand" and the thing the ink
comes out of are 8 cm apart to begin with.

### 5.2 Step one — delete the lever arm without changing the appearance

Broadcast the tracked pose itself and move the compensation into the prefab, where it is visible in
the Inspector instead of hidden in two files:

```csharp
// PlayerControls.cs:193-196 — was localLeft.position + 0.2f * localLeft.forward.
// The visual offset now lives entirely in Player.prefab, so what goes on the wire is the pose
// the runtime actually reported and the cone geometry is identical to the local hand's.
lHPos.Value = localLeft.position;
rHPos.Value = localRight.position;
```

and in `Player.prefab`, set both cones' `m_LocalPosition.z` from −1.22/−1.23 to **−0.22**
(`0.2 × −0.22 = −0.044 m`, which is what the two offsets net out to today). The cones render exactly
where they render now; there is just one number left to calibrate instead of three.

### 5.3 Step two — calibrate ε, if §3 says there is one

Add an owner-applied, per-device offset in grip-local space:

```csharp
// Touch v3 (Quest 2) and Touch Plus (Quest 3 / 3S) do not put the tracked grip pose in the
// same place relative to the plastic, and every offset in this project was eyeballed against
// Touch v3. The owner applies it, because the owner is the only one who knows what it is
// holding. MEASURE THIS — do not trust the number in fix1.md, or anyone else's blog post.
private Vector3 gripCalibration = Vector3.zero;
```

resolved once in `OnNetworkSpawn` from `OVRPlugin.GetSystemHeadsetType()` (Meta XR Core SDK 205 is
in the project; check the enum member spelling against the installed SDK, it has churned across
versions), applied on the owner:

```csharp
lHPos.Value = localLeft.position + localLeft.rotation * gripCalibration;
rHPos.Value = localRight.position + localRight.rotation * gripCalibration;
```

Keep it a serialized field you can nudge in the Inspector while wearing the headset. This is a
"look at it and adjust until it stops being wrong" number.

### 5.4 The better long-term answer

Render the actual controller model at the tracked pose. `Assets/Prefabs/OculusTouchForQuest2_Left.prefab`
and `_Right.prefab` already exist in this repo, unused. A controller model makes any residual offset
immediately legible — a user can see the virtual controller is 2 cm below the real one and say so —
whereas an abstract cone leaves everyone guessing which part of it is supposed to be where. You would
need Touch Plus models for the Quest 3 users, which ships with the Meta SDK.

That also requires fixing the rotation channel:

```csharp
// PlayerControls.cs:29, :31 — lHRot/rHRot are Vector3 forward vectors, reconstructed on the
// receiving side with Quaternion.LookRotation (:169, :174). That locks the up vector to world
// up, so remote hands never roll, and it degenerates when a controller points straight up.
```

Make them `NetworkVariable<Quaternion>` and assign `localRight.rotation` directly. **This changes the
wire format** — every client must run the same build across the change, which for a classroom
deployment means flashing every headset in the same session.

### 5.5 One more thing worth a line

`PlayerControls.Update` samples the hands during `Update`, while the `TrackedPoseDriver` is set to
`m_UpdateType: 0` — *UpdateAndBeforeRender* (`SecondScene.unity:414`, `:1005`). The owner therefore
broadcasts the older of the two samples and sees the newer one locally. At 72 Hz with a hand moving
1 m/s that is about 1.4 cm of extra, **motion-dependent** offset, on top of an uninterpolated
`NetworkVariable` read on the receiving side. It is not your reported bug — the reported offset is
static — but it is why remote hands will still look slightly behind the real ones while someone is
drawing. Moving the writes to `Application.onBeforeRender` closes it.

---

## 6. Test plan

Everything here needs two headsets in one room, and the two headsets should be a Quest 2 and a
Quest 3 specifically — a matched pair will hide δ.

**Before you change anything,** record the baseline with the §3.4 probe: both headsets on the same
table, then both controllers tip to tip. Write the numbers down. Without them you cannot tell a fix
from a coincidence.

Acceptance:

1. **Nametag, standing.** Both users standing, aligned. Each tag floats clear above the other
   person's real head, in passthrough, with no overlap onto the face. Repeat with the two users at
   noticeably different heights if you can — that is the case the old code could not represent.
2. **Nametag, seated.** Both users sitting. Tags still above heads, not floating a foot too high.
   This is the case that used to look right and would break under a fixed prefab offset (§2.3).
3. **Floor agreement.** Re-run the §3.2 measurement after §4. The two headsets' reported camera
   heights on the same table should now differ by tracking noise, not by δ.
4. **Hands.** Both users touch controllers tip to tip. Each sees the other's cone meeting their own,
   from both viewpoints. Then each user rotates their wrist through a full range — the cone must
   stay attached, not swing.
5. **Strokes.** One user draws a line along a real table edge. The other sees it on the table edge,
   not floating above or sunk into it. Swap roles. This is the test that proves §4 rather than
   masking it.
6. **Reconnect.** Turn one headset's wifi off and on. `NetworkReconnectHandler` respawns the player,
   `mySeat` changes, `InitializePosition` fires and `ClassroomAnchor.OnAnchorGroupReceived` takes the
   fast path at `:257-269`. Alignment, hands and nametag must all survive unchanged. This is the path
   that historically silently reseats a co-located student.
7. **Remote student unaffected.** One headset in a different room, not aligned. They still get a
   seat, still see both other avatars with heads and bodies visible (`ApplyAvatarVisibility`), and
   the nametags are still above the heads.
8. **Editor still runs.** `MaxAnchorHeightDisagreement` and the probe must not break the
   keyboard-only Editor path — `ClassroomAnchor.AnchorsAvailable()` (`:468-471`) already no-ops the
   whole anchor system with no HMD, and nothing added here runs outside it.

---

## 7. Files touched

| File | Change | Section |
|---|---|---|
| `Assets/Scripts/PlayerControls.cs` | Nametag driven from `facePos`; `FaceBelowEyes` / `NameTagAboveEyes` constants | §2.2 |
| `Assets/Prefabs/Player.prefab` | `Username` `m_AnchoredPosition.y` 1.43 → 0 (now dead data) | §2.3 |
| `Assets/Scripts/CameraController2.cs` | Remove `newPos.y = 0f`; add `MaxAnchorHeightDisagreement` guard | §4.2 |
| `Assets/Scripts/ColocationProbe.cs` | New, temporary — delete when the numbers are known | §3.4 |
| `Assets/Scripts/PlayerControls.cs` | Drop the 0.2 m lever arm; optional per-device `gripCalibration` | §5.2, §5.3 |
| `Assets/Prefabs/Player.prefab` | Both cones `m_LocalPosition.z` −1.22/−1.23 → −0.22 | §5.2 |

§2 and §4 are independent of each other and of §5; land them separately so a regression has one
suspect. §5 should not be started until §3's numbers exist and §4 has shipped, because §4 changes
what §3.3 measures.

---

## 8. Things not to do

- **Do not "fix" the nametag by changing only the prefab number.** §2.3. It looks right for one
  person at one height and is wrong for everyone else, and it will be re-broken the first time
  someone sits down.
- **Do not add a per-headset y fudge in the Inspector to cancel δ.** The anchor already carries the
  answer; a hand-entered constant is wrong the moment either headset re-runs Space Setup.
- **Do not move the world instead of the rig.** `classroomAnchorUpdate.md` §3.3 and
  `CameraController2.cs:207-223`: drawn geometry is world coordinates baked into meshes on identity
  transforms with `MeshCollider`s generated from the same vertices. Moving the world means rebuilding
  every stroke and every collider in the scene.
- **Do not take pitch or roll from the anchor.** `AlignRigToAnchor:229-241` deliberately uses yaw
  only. §4.2's change is a pure vertical translation and keeps that property; a full-rotation
  alignment would tip the classroom off the real floor.
- **Do not re-enable the per-frame seat lock to "hold people still".** `CameraController2.cs:57-76`
  — re-setting the rig every frame cancels real steps and is nauseating in passthrough.
