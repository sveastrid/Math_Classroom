# anchorUpdate.md

Shared spatial anchors: players in the same physical room see the board in the same physical
place. Players who are somewhere else are unaffected.

**Audience:** the developer doing the work. Every claim below references a real file, a real line,
or a real serialized value in this repo as of 2026-07-31, branch `mr-passthrough`, Unity 6000.5.4f1,
Meta XR Core SDK 205.0.0. Read `MRTemplate.md` and `updates1.md` first — this builds directly on the
player-ring and scene-switching work described there.

---

## 0. What is being asked for

| # | Requirement | One-line answer |
|---|---|---|
| 1 | Two people in the same real room see the board in the same real place | The host drops a spatial anchor at the board's origin and shares it to a group UUID; everyone else loads it and moves **their own rig** so the anchor lands back on the world origin — §3.3 |
| 2 | Their avatars appear where their real bodies are | Falls out of requirement 1 for free. Once two rigs are aligned to the same anchor, the two clients share one world coordinate frame, and the existing world-space networking is suddenly correct with no changes — §1.3 |
| 3 | Players who are somewhere else are unaffected | **You do not need to detect this.** A shared anchor can only be localized by a headset that has actually mapped that physical space. Localization failure *is* the "different room" signal — §3.4 |

Requirement 3 is the one that usually turns into a research project, and it is the one that costs
nothing here. There is no proximity test to write, no GPS, no "are you in the same room?" prompt.
You call `LocalizeAsync` with a timeout; if it comes back `false`, that client is somewhere else,
and you leave them on the player ring exactly as they are today.

**Estimated effort:** one 30-minute spike (§2, do this first and do not skip it), then two new
scripts (~250 lines), edits to two existing scripts, three project-config toggles and a manifest
regen. One to two days, dominated by two-headset testing — this is a feature you cannot verify in
the Editor.

---

## 1. Where the code stands today

### 1.1 The board is already at the world origin

`Assets/Scenes/StairsGame.unity`:

| Object | Line | Transform |
|---|---|---|
| `Board` | 135 | position `(0, 0.8, 0)`, scale `(2, 0.02, 2)` — a 2 m × 2 m top at table height |
| `World Root` | 2006 | position `(0, 0, 0)`, empty, no children |
| `XRRig` | 940 | position `(0, 0, -2)`, `m_TrackingOriginMode: 2` (floor/stage), `m_CameraYOffset: 1.36144` |

`PlayerRing.cs:6-8` states the invariant deliberately: *"The board sits at the centre of the scene —
the world origin — so the ring is centred on (0, 0, 0) and every slot is on the floor at y = 0."*

**This is what makes the feature cheap.** The pose every client has to agree on is the world origin,
at floor level, under the middle of the board. There is nothing to re-parent and no offset to
bookkeep: the anchor goes at `(0,0,0)` with identity rotation, and "aligned" means "the anchor is
back at `(0,0,0)`."

The floor tracking origin matters too. `m_TrackingOriginMode: 2` means y = 0 is the real floor on
every headset, so the vertical component of the alignment is already solved and should be left
alone rather than taken from the anchor (§3.3).

### 1.2 Every client already moves its own rig, and only its own rig

This project has been built around one rule, stated twice in the code:

- `PlayerRing.cs:9-11` — *"nothing here is networked and nothing here moves the shared world: a slot
  is only ever used as the anchor for this client's rig … so every networked value in the project
  stays in world space."*
- `CameraController2.cs:208-210` — *"Only this client's rig moves; the shared virtual world never
  does, so every networked value in the project stays in world space and needs no conversion."*

Colocation is the same operation with a different target pose. `CameraController2.Recenter()`
(`:212-234`) already does exactly the arithmetic you need — cancel out where the user's head is in
their real room, then place the rig so that a chosen anchor lands under their feet. Alignment adds
one more source for that anchor pose. **This design does not need to be fought; it needs one more
case.**

### 1.3 What is networked, and why alignment fixes avatars for free

`PlayerControls.cs:26-40` syncs head and hands as **world-space** values
(`facePos`, `faceRot`, `lHPos`, `rHPos`, …), and `ClientNetworkTransform.cs` makes player
transforms client-authoritative.

World-space sync only produces correct-looking avatars if the clients agree on what world space
means. Today they deliberately do not — every player's rig is parked on a different ring slot
(`CameraController2.PlaceAtRingSlot`, `:136`), so each client's tracking space maps to a different
part of the virtual room. That is fine, and in fact desirable, when everyone is in a different
physical place: there is no ground truth to violate.

The moment two people share a room, world-space agreement becomes the entire requirement. Aligning
both rigs to a common anchor makes their world spaces coincide, and every existing NetworkVariable
becomes physically correct with **no change to the sync code**. Do not be tempted to send
anchor-relative poses instead; that is a much larger change and it is not needed.

### 1.4 What is not in the project yet

`Assets/Oculus/OculusProjectConfig.asset` — all three relevant features are off:

```yaml
  anchorSupport: 0             # line 19
  sharedAnchorSupport: 0       # line 20
  colocationSessionSupport: 0  # line 26
```

`Assets/Plugins/Android/AndroidManifest.xml` has the passthrough, internet and mic entries but
**none** of the three anchor permissions. The SDK's manifest tool adds them from the toggles above
(`OVRManifestPreprocessor.cs:769`, `:781`, `:795`):

| Toggle | Permission added |
|---|---|
| `anchorSupport` | `com.oculus.permission.USE_ANCHOR_API` |
| `sharedAnchorSupport` | `com.oculus.permission.IMPORT_EXPORT_IOT_MAP_DATA` |
| `colocationSessionSupport` | `com.oculus.permission.USE_COLOCATION_DISCOVERY_API` |

There is also no Meta Platform SDK (`com.meta.xr.sdk.platform` is not in `Packages/manifest.json`)
and no App ID asset (`Assets/Resources/OculusPlatformSettings.asset` does not exist).

**Good news:** the group-sharing path does not need Platform SDK user IDs. `ShareAsync(Guid)` takes
any UUID you like — `OVRSpatialAnchor.cs:338`: *"You may arbitrarily generate your own UUIDs (e.g.
with `System.Guid.NewGuid`), or you may use UUIDs provided by colocation APIs."* The Platform SDK
appears in the SDK only behind `#if META_PLATFORM_SDK_DEFINED` (an optional `versionDefines` entry
in `Meta.XR.MultiplayerBlocks.Shared.asmdef:24-26`) and is used for Oculus user IDs, friend
matchmaking and name tags — none of which this feature needs.

**Caveat, and the reason for §2:** shared anchors still round-trip through Meta's cloud, and what a
given app ID is permitted to do there is a developer-dashboard question, not a Unity question. Do
not assume it works. Prove it works before building on it.

---

## 2. Do this first — the 30-minute spike

Everything in §3 and §4 is wasted work if sharing does not function for this app in the first place.
Before writing a line of production code:

1. In `OculusProjectConfig`, set **Anchor Support** and **Shared Spatial Anchor Support** to
   `Required` (or `Supported`). Run `Meta > Tools > Update AndroidManifest.xml` and confirm
   `USE_ANCHOR_API` and `IMPORT_EXPORT_IOT_MAP_DATA` appear in
   `Assets/Plugins/Android/AndroidManifest.xml`.
2. Throwaway scene, two buttons, ~40 lines: one creates an `OVRSpatialAnchor`, saves it and shares
   it to a hardcoded `Guid`; the other loads that group and localizes. Or import Meta's
   *Shared Spatial Anchors* sample from the Core SDK package.
3. **Positive test:** two headsets, same room, both signed into accounts you control. Anchor shared
   on A must load *and localize* on B.
4. **Negative test, equally important:** take headset B to a different room, or a different
   building, and run the same load. It must **fail or time out** — not hang forever, and not return
   a localized anchor at a garbage pose. §3.4 depends entirely on this behaviour, so measure how
   long the failure actually takes and use that to pick the timeout.

If step 3 fails: the problem is account, app ID or dashboard configuration. Fix it there. No amount
of Unity code will route around it, and the rest of this document assumes it passes.

Both users must also have run Space Setup on the room. An unmapped space cannot host a localizable
anchor.

---

## 3. The design

### 3.1 The group UUID: generated by the host, distributed over Netcode

Anchors are shared to a *group UUID*, and everyone who wants to load them needs the same UUID. The
app already has a shared secret per room — the Relay join code in `RelayVivox.relayRoomCode`
(`RelayVivox.cs:17`) — and it is tempting to hash it into a Guid.

**Don't.** Relay join codes are short and get recycled. Deriving the group UUID from one means a
room that happens to draw a previously-used code will fetch a stale anchor from an unrelated session
in someone else's building, and you will spend a day debugging a board that localizes to the wrong
place. Generate a fresh one:

```csharp
Guid group = Guid.NewGuid();   // server, once per room
```

and distribute it the way the project distributes everything else — over Netcode. The natural home
is `PlayerControls`, which already carries a server-written `roomOwner` flag (`:33`) and already
walks the other players' `NetworkVariable`s (`:140`):

```csharp
// PlayerControls.cs, alongside spawnSlot (:40)
public NetworkVariable<FixedString64Bytes> anchorGroup =
    new NetworkVariable<FixedString64Bytes>("",
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);
```

Written by the server on the room owner's player object in `OnNetworkSpawn` (`:42`), read by
everyone else off whichever player has `roomOwner.Value == true`. This survives the game switches in
`GameSelector.LoadGameScene` for the same reason `spawnSlot` does — Netcode carries spawned player
objects across a `LoadSceneMode.Single` load.

### 3.2 Creating and sharing the anchor (room owner only)

Once, when the room owner's player spawns and `anchorGroup` has been set. The anchor goes at the
world origin with identity rotation, because §1.1:

```csharp
var go = new GameObject("Board Anchor");           // (0,0,0), identity — the board's origin
var anchor = go.AddComponent<OVRSpatialAnchor>();

if (!await anchor.WhenLocalizedAsync())            // OVRSpatialAnchor.cs:206
{
    Debug.LogWarning("Board anchor could not be created; colocation is off for this room.");
    return;
}

var save = await OVRSpatialAnchor.SaveAnchorsAsync(new[] { anchor });   // :579
if (!save.Success) { /* log, bail */ }

var share = await OVRSpatialAnchor.ShareAsync(new[] { anchor }, group); // :446
if (!share.Success) { /* log, bail */ }
```

Anchors must exist, be localized **and be saved** before sharing — `OVRSpatialAnchor.cs:419-421`.
Skipping the save is the most common reason a share silently produces nothing loadable.

Put the anchor GameObject under `PersistentObject` (`PersistentObject.cs`, `DontDestroyOnLoad`) so a
game switch does not destroy it. The `XRRig` is per-scene; the anchor should not be.

### 3.3 Aligning a client

```csharp
var unbound = new List<OVRSpatialAnchor.UnboundAnchor>();
var result  = await OVRSpatialAnchor.LoadUnboundSharedAnchorsAsync(group, unbound);  // :1257

if (!result.Success || unbound.Count == 0)
    return false;                       // not shared yet, or no network — try again later

// The co-location test. Timeout in seconds; pick it from what §2 step 4 measured.
if (!await unbound[0].LocalizeAsync(timeout: 8))                                     // :1034
    return false;                       // ← this client is in a different physical place

var go = new GameObject("Board Anchor");
var anchor = go.AddComponent<OVRSpatialAnchor>();
unbound[0].BindTo(anchor);                                                           // :1068
```

Then the alignment itself. The goal is: **the anchor's world pose becomes the world origin.**

The subtlety worth slowing down for: the anchor's `transform` is driven by the tracking system
*through* the rig, so the moment you move the rig the anchor's world pose moves with it. Chasing it
frame by frame does not converge cleanly. Measure the anchor in the rig's own space first — that is
tracking space, and it does not move when the rig does — then invert it:

```csharp
// Pose of the anchor in tracking space (the rig's local space).
Vector3    aPos = rig.InverseTransformPoint(anchor.transform.position);
Quaternion aRot = Quaternion.Inverse(rig.rotation) * anchor.transform.rotation;

// Rig := inverse(anchor-in-tracking-space), yaw only: taking pitch or roll from the anchor
// would tip the whole board off the real floor.
Quaternion newRot = Quaternion.Euler(0f, -aRot.eulerAngles.y, 0f);
Vector3    newPos = -(newRot * aPos);
newPos.y = 0f;                    // floor tracking origin already solves height — §1.1

rig.SetPositionAndRotation(newPos, newRot);
```

Because the measurement happens in rig-local space, this is correct regardless of where the rig
happened to be beforehand, and it is idempotent — safe to re-run after a game switch.

### 3.4 The failure path is the feature

| Outcome | Meaning | Action |
|---|---|---|
| `LoadUnboundSharedAnchorsAsync` returns empty | Host has not shared yet, or no network | Retry with backoff; stay on the ring meanwhile |
| `LocalizeAsync` returns `false` / times out | **This headset has never mapped that physical space** | Do nothing. Leave the player on their ring slot. This is requirement 3, satisfied |
| Localized and bound | Same physical room | Align (§3.3), and apply the guards in §3.5 |

No proximity detection, no user prompt, no extra matchmaking. The room either localizes or it does
not.

Worth stating plainly for the product side: a **false negative is possible and survivable**. A
poorly-mapped room, bad lighting, or a headset that has not seen that space recently can fail to
localize even when the two people are standing next to each other. The result is that one of them
gets the old ring behaviour — the app still works, it is just not colocated for them. A retry
button ("Re-align to the room") is worth the ten minutes it costs.

### 3.5 What must be switched off for an aligned player

This is the sharpest integration point in the job, and skipping any of it produces a board that
drifts out of place minutes into a session:

| Location | What it does | Why it breaks alignment |
|---|---|---|
| `CameraController2.Recenter()` `:212` | Left-joystick-click re-places the rig on the player's ring anchor | Instantly destroys alignment. Must become a no-op for aligned players — or better, re-run §3.3 |
| `CameraController2.PlaceAtRingSlot()` `:136` | Puts the rig on the assigned ring slot | Aligned players stand where their body is, not on a slot. Must return early |
| `CameraController2.Update()` `:95` (translate), `:78` and `:88` (rotate) | Joystick locomotion | Moves the rig, so virtual content slides relative to the real room. Must be gated |
| `PlayerControls` `:63` `PickFreeSlot` | Assigns a ring slot | An aligned player should not consume one |

The cleanest shape is a single `bool IsAligned` on `CameraController2` that all four paths check,
set when §3.3 succeeds and cleared on a game switch until re-alignment completes.

### 3.6 Two consequences you should decide on, not discover

**Aligned players lose joystick locomotion.** You cannot have both — moving the rig is precisely
what alignment forbids. This is normal for colocated MR (you walk instead of gliding), but it is a
real behaviour change for anyone in the room, and it should be a deliberate call rather than
something a tester reports as a bug.

**A remote player's ring slot can overlap a co-located player's real body.** Remote players are
still placed on the ring around the board; co-located players stand wherever they physically are.
Nothing stops slot 4 from being exactly where somebody in the room is standing. Options, cheapest
first: accept it (avatars pass through each other, which they already do); reserve the arc the
co-located group occupies and bias `PlayerRing.PickFreeSlot` away from it; or push remote players
to a larger radius. Recommend accepting it for the first version and revisiting after you have
watched three people use it.

---

## 4. Implementation order

**Phase 0 — the spike (§2).** Do not proceed until the positive *and* negative tests pass.

**Phase 1 — project config.** `OculusProjectConfig`: `anchorSupport` and `sharedAnchorSupport`
to `Required`. Run `Meta > Tools > Update AndroidManifest.xml`. Verify the two new permissions
landed and that the **passthrough feature tag and the mic/internet permissions survived** — the
manifest tool regenerates the file, and `MRTemplate.md` §1.5 lists what must not be lost. Commit the
manifest diff and read it before you do.

**Phase 2 — group UUID plumbing (§3.1).** `anchorGroup` NetworkVariable on `PlayerControls`, written
by the server for the room owner. Verify over the wire with two clients before touching anchors —
log the Guid on both ends and confirm they match.

**Phase 3 — host anchor (§3.2).** New `BoardAnchor` script under `PersistentObject`. Room owner
creates, saves, shares. Log every result code; these APIs fail with information and you want it.

**Phase 4 — client align (§3.3, §3.4).** The load/localize/bind/align path, plus the retry and the
"not co-located, do nothing" branch.

**Phase 5 — guards (§3.5).** The `IsAligned` gate through `CameraController2` and `PlayerControls`.

**Phase 6 — game switches.** `GameSelector.LoadGameScene` reloads the scene `Single`, so each game
scene brings its own `XRRig` and alignment must be re-applied — the same problem `spawnSlot` already
has, with the same solution (`PlayerControls.cs:154-163`, `CameraController2.AdoptLocalPlayerSlot`
`:162`). The anchor itself persists; only the rig needs re-aligning. Re-run §3.3's final block on
the new rig — no reload, no re-localize.

**Phase 7 — UX.** Something visible for "aligning…", "aligned", and "you're not in the host's room."
Silence here reads as a bug.

---

## 5. Test matrix

You cannot test this in the Editor. Budget headset time.

| Scenario | Expected |
|---|---|
| 2 headsets, same room, host first | Both see the board in the same physical spot; each avatar appears on the other's real body |
| 2 headsets, different rooms | Both play normally on ring slots. No visible difference from today |
| 3 players: 2 co-located, 1 remote | The two agree physically; the remote one appears on a ring slot |
| Late joiner walks into the room mid-game | Localizes and snaps into alignment without disturbing the others |
| Game switch (Stairs → Chasms) while aligned | Alignment survives; board reappears in the same physical place |
| Host leaves and rejoins | Decide the policy: the group UUID dies with the room owner's player object unless you persist it. Cheapest answer is that a new host means a new anchor |
| Same room, one headset with no Space Setup | Fails to localize, falls back to the ring, app keeps working |
| Deliberately bad case: cover the cameras during localize | Times out cleanly, does not hang |

---

## 6. Risks and open questions

1. **Dashboard / entitlement (highest risk).** §2 answers it. Everything else is downstream.
2. **Localization timeout tuning.** Too short and co-located players get false negatives; too long
   and remote players stare at "aligning…". Measure both, pick from data.
3. **Anchor lifetime.** Cloud-shared anchors are not permanent. A room reopened days later should
   create a fresh anchor rather than assume the old group still resolves.
4. **Both users need Space Setup** on the room, and the space should be reasonably well mapped.
   Worth a one-line note in whatever instructions ship with the app.
5. **Same room, different Netcode rooms.** Two groups physically together but in separate Relay
   sessions will not share anything. Out of scope as specified, and the room code already handles it
   socially.
6. **`OVRColocationSession` as an alternative to §3.1.** The SDK ships nearby-session discovery over
   Bluetooth + shared wifi (`OVRColocationSession.cs:178` advertise, `:259` discover, `:58`
   discovered event), and the advertisement UUID is designed to be used directly as the anchor group
   UUID (`:78-83`). It would let a headset detect a nearby session with no room code at all. It is
   **not needed for the requirement as stated** — this app already has a room code that people in
   the same room will share out loud — and it adds a second matchmaking layer to reconcile with
   Relay, a third permission (`USE_COLOCATION_DISCOVERY_API`), and two new failure modes the SDK
   calls out explicitly: `NoDiscoveryMethodAvailable` (Bluetooth off) and `NetworkFailed`
   (`:119-123`), plus a documented requirement that users be on the same wifi
   (`OVRColocationSession.cs:32-34`). Revisit only if "join the game in this room without typing a
   code" becomes a product goal.
