using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;

/// <summary>
/// Shared spatial anchor colocation: everyone physically in the teacher's room sees every
/// drawing, graph and avatar in the same real place. Everyone else is untouched.
///
/// The teacher's headset drops one anchor on the world origin — which is already the pose the
/// whole project agrees on, since seatControl's arcs are centred there and CameraController2
/// points every seat back at it — saves it, shares it to a fresh group UUID, and publishes that
/// UUID over Netcode (seatControl.anchorGroup). Every other client loads the group, localizes it
/// and then moves ITS OWN RIG so the anchor lands back on (0, 0, 0). Two rigs aligned to the same
/// anchor share one world coordinate frame, which makes every existing world-space NetworkVariable
/// and RPC payload in the project physically correct with no change to the sync code.
///
/// The failure path is the feature. A shared anchor can only be localized by a headset that has
/// actually mapped that physical space, so LocalizeAsync returning false IS the "this student is
/// somewhere else" signal. There is no proximity test, no GPS and no prompt: that client simply
/// stays on its assigned seat and the app behaves exactly as it did before.
///
/// Alignment is held every frame, not taken once (see HoldAlignment). The anchor's
/// tracking-space pose is not a constant, so a one-shot snapshot goes stale the moment the
/// runtime recenters the tracking origin or refines the room map.
///
/// Not networked and not a PersistentObject. The only scene load in this project is
/// OpeningScene -> SecondScene, and nothing reloads SecondScene, so a plain scene object is
/// correct. It provisions itself (see EnsureInstance) rather than being placed in SecondScene by
/// hand, for the same reason PassthroughController.EnsureOvrComponents exists: a rig or scene
/// rebuilt without it should still work instead of failing silently.
/// </summary>
// Must run after OVRSpatialAnchor.Update() (default order), which is what refreshes
// boundAnchor.transform's world pose for this frame from the runtime's tracking-space pose.
// Reading it at default order gets last frame's rig baked in. Same value and same reason as
// Meta's own AlignCameraToAnchor in the Colocation sample.
[DefaultExecutionOrder(10)]
public class ClassroomAnchor : MonoBehaviour
{
    public const string ObjectName = "Anchor Manager";

    // Seconds to wait for a shared anchor to localize before deciding this headset is not in the
    // teacher's room. Too short gives co-located students false negatives; too long makes remote
    // students stare at "aligning...". Measure both on device and set this from the data.
    public double LocalizeTimeoutSeconds = 8.0;

    // Backoff between "the teacher shared, but the cloud has not served it to us yet" retries.
    // The nth retry waits RetrySeconds * n.
    public float RetrySeconds = 4f;
    public int MaxLoadAttempts = 5;

    public float StatusMessageSeconds = 6f;

    // Seconds of continuously untracked anchor before telling the user. Short enough to explain a
    // frozen classroom, long enough that ordinary one-frame dropouts never surface.
    public float UntrackedWarningSeconds = 2f;

    private static ClassroomAnchor instance;

    private seatControl seats;
    private CameraController2 rig;
    private InputReader inputs;
    private LineDrawer drawing;

    // Latched the moment A + the left joystick starts scaling vector fields, so the release of A
    // does not also re-align. See ReadReAlignInput.
    private bool aHeldConsumed;

    // The anchor this client is currently aligned to. On the teacher it is the one they created;
    // on a student it is the localized copy of it. Non-null means alignment can be re-derived
    // locally with no cloud round trip — which is the whole of the reconnect fix.
    private OVRSpatialAnchor boundAnchor;
    private Guid currentGroup = Guid.Empty;

    private bool busy;
    private bool anchorPlaced;
    private bool placementRequested;
    private Guid pendingGroup = Guid.Empty;

    private TextMeshPro statusText;
    private float statusHideAt;

    private float untrackedSince = -1f;
    private bool untrackedReported;

    public bool IsAnchored { get { return boundAnchor != null; } }

    /// <summary>
    /// Whether the runtime can currently locate the bound anchor. False means the alignment is
    /// being held at its last good value rather than re-derived — see HoldAlignment.
    /// </summary>
    public bool IsAnchorTracked { get { return boundAnchor != null && boundAnchor.IsTracked; } }

    /// <summary>
    /// First 8 characters of the bound anchor's UUID. Enough to compare two debug boxes across a
    /// room, short enough to fit in one.
    /// </summary>
    public string BoundUuidShort
    {
        get { return boundAnchor == null ? "-" : boundAnchor.Uuid.ToString().Substring(0, 8); }
    }

    public static ClassroomAnchor Instance { get { return instance; } }

    public static ClassroomAnchor EnsureInstance()
    {
        if (instance != null) return instance;

        instance = FindFirstObjectByType<ClassroomAnchor>(FindObjectsInactive.Include);
        if (instance != null) return instance;

        GameObject go = new GameObject(ObjectName);
        instance = go.AddComponent<ClassroomAnchor>();
        return instance;
    }

    void Awake()
    {
        if (instance == null) instance = this;
    }

    void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    public void SetSeating(seatControl seating)
    {
        seats = seating;
    }

    void Update()
    {
        // Both the teacher's placement and a student's alignment can be asked for before the work
        // can actually start — OVRManager provisions the tracking session in its own Awake/Update
        // and PassthroughController may only just have added it, and seats is not set until
        // seatControl spawns. Latch the request and start it here once everything is ready,
        // rather than dropping it on the floor.
        if (!busy && seats != null && AnchorsAvailable())
        {
            if (placementRequested && !anchorPlaced)
            {
                placementRequested = false;
                PlaceClassroomAnchor();
            }
            else if (pendingGroup != Guid.Empty && (pendingGroup != currentGroup || boundAnchor == null))
            {
                Guid group = pendingGroup;
                pendingGroup = Guid.Empty;
                LoadAndAlign(group);
            }
            else if (pendingGroup != Guid.Empty)
            {
                // Latched while a load for this same group was in flight, and that load succeeded
                // — we are bound to it. Restarting would tear down a working anchor and re-run the
                // whole cloud round trip for nothing. Dropping it here is safe precisely because
                // it is the one case where the request has already been satisfied.
                pendingGroup = Guid.Empty;
            }
        }

        HoldAlignment();
        ReadReAlignInput();
        TickStatus();
    }

    // ---------------------------------------------------------------- teacher (server) side

    /// <summary>
    /// Called by CameraController2.InitializePosition on the server. Timing matters: the world
    /// origin has no fixed relationship to the teacher's real room until the teacher has been
    /// recentered onto their seat, so dropping the anchor any earlier records the origin at
    /// XRRig's authored (0, 0, -10) in a room the teacher had not been placed in yet.
    /// </summary>
    public void PlaceClassroomAnchorOnce()
    {
        if (anchorPlaced || busy || placementRequested) return;
        placementRequested = true;
    }

    /// <summary>
    /// The teacher's "Place Room" control: recenter, then create/save/share a brand new anchor
    /// under a brand new group UUID. A new UUID rather than a reshare to the old one, because
    /// LoadUnboundSharedAnchorsAsync would otherwise return both anchors with no way to tell
    /// which one is current. Clients re-align on anchorGroup.OnValueChanged, so this costs
    /// nothing extra on the receiving side.
    /// </summary>
    public async void PlaceClassroomAnchor()
    {
        if (busy) return;

        if (seats == null)
        {
            Debug.LogWarning("ClassroomAnchor: no Seating Manager yet, cannot publish an anchor group.");
            return;
        }

        if (!seats.IsServer)
        {
            Debug.LogWarning("ClassroomAnchor: only the host places the classroom anchor.");
            return;
        }

        if (!AnchorsAvailable())
        {
            placementRequested = true;
            return;
        }

        busy = true;
        try
        {
            await CreateSaveAndShareAsync();
        }
        catch (Exception e)
        {
            Debug.LogError("ClassroomAnchor: placing the classroom anchor threw " + e);
            ShowStatus("Could not place the classroom in this room.");
        }
        finally
        {
            busy = false;
        }
    }

    private async Task CreateSaveAndShareAsync()
    {
        ShowStatus("Placing the classroom in this room...");

        // (0, 0, 0) with identity rotation: the classroom origin. "Aligned" therefore means
        // "this anchor is back on the world origin", with no offset to bookkeep.
        //
        // Created inactive so the pose is final before OVRSpatialAnchor can look at it.
        // OVRSpatialAnchor captures its tracking-space pose in Start() (CreateSpatialAnchor ->
        // GetTrackingSpacePose), which is the frame AFTER AddComponent — so a rig that moved in
        // between would put the anchor at a different physical point than the one asked for. An
        // inactive GameObject cannot run Start at all, which closes the window rather than
        // narrowing it.
        GameObject go = new GameObject("Classroom Anchor");
        go.SetActive(false);
        go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        OVRSpatialAnchor anchor = go.AddComponent<OVRSpatialAnchor>();
        go.SetActive(true);

        if (!await anchor.WhenLocalizedAsync())
        {
            Debug.LogWarning("ClassroomAnchor: the classroom anchor could not be created or localized. " +
                             "Colocation is off for this room. Has this room had Space Setup run on it?");
            ShowStatus("Colocation is not available in this room.");
            if (go != null) Destroy(go);
            return;
        }

        // Anchors must exist, be localized AND be saved before they can be shared. Skipping the
        // save is the most common reason a share silently produces nothing loadable.
        var save = await OVRSpatialAnchor.SaveAnchorsAsync(new[] { anchor });
        if (!save.Success)
        {
            Debug.LogError("ClassroomAnchor: SaveAnchorsAsync failed with " + save.Status + "; not sharing.");
            ShowStatus("Colocation is not available in this room.");
            if (go != null) Destroy(go);
            return;
        }

        // A fresh UUID per room. Hashing RelayVivox.relayRoomCode into a Guid is tempting because
        // it is already a shared secret, but Relay join codes are short and get recycled: a room
        // that happened to draw a previously-used code would fetch a stale anchor from an
        // unrelated session in someone else's building.
        Guid group = Guid.NewGuid();

        var share = await OVRSpatialAnchor.ShareAsync(new[] { anchor }, group);
        if (!share.Success)
        {
            Debug.LogError("ClassroomAnchor: ShareAsync failed with " + share.Status + ". Check the app's " +
                           "shared-anchor entitlement on the developer dashboard and that this headset has " +
                           "spatial data sharing turned on — a headset with it off saves anchors happily and " +
                           "then shares nothing.");
            ShowStatus("Could not share the classroom with the room.");
            if (go != null) Destroy(go);
            return;
        }

        // Adopt it locally BEFORE publishing, so the OnValueChanged this is about to trigger on
        // the host is a no-op instead of the host trying to load back its own share. From here on
        // the teacher is in the same position as everybody else: recenter means re-align.
        ReleaseAnchor();
        AdoptAnchor(anchor, group);
        anchorPlaced = true;

        // The UUID as well as the group, so every client can check it is on the anchor the
        // teacher actually shared rather than assuming the group holds exactly one.
        seats.PublishAnchorGroup(group, anchor.Uuid);
    }

    // ---------------------------------------------------------------- student (client) side

    /// <summary>
    /// Called by seatControl both for the value a late joiner receives at spawn and for every
    /// later change.
    /// </summary>
    public void OnAnchorGroupReceived(string groupString)
    {
        Guid group;
        if (!Guid.TryParse(groupString, out group) || group == Guid.Empty)
        {
            // The teacher has not shared yet. Stay on the assigned seat; the subscription will
            // bring us back here when they do.
            return;
        }

        if (group == currentGroup && boundAnchor != null)
        {
            // Same room, anchor still bound and still localized. This is the reconnect case:
            // NetworkReconnectHandler respawns the player object, mySeat changes and
            // InitializePosition fires, which would otherwise silently throw a co-located student
            // back onto a seat. No reload, no re-localize, no cloud round trip — just re-derive
            // the rig pose.
            Align();
            return;
        }

        LoadAndAlign(group);
    }

    public async void LoadAndAlign(Guid group)
    {
        // Latch rather than drop. LoadAndAlignAsync can be in flight for a minute (MaxLoadAttempts
        // with RetrySeconds * n backoff, plus LocalizeTimeoutSeconds per attempt), and a group
        // change that landed inside that window used to vanish — leaving that client bound to the
        // previous room's anchor with nothing to tell it otherwise. One headset in the class
        // silently aligned to a different point than everyone else.
        if (busy || !AnchorsAvailable())
        {
            pendingGroup = group;
            return;
        }

        busy = true;
        try
        {
            await LoadAndAlignAsync(group);
        }
        catch (Exception e)
        {
            Debug.LogError("ClassroomAnchor: aligning to group " + group + " threw " + e);
            ShowStatus("Could not align to the room.\nUsing your assigned seat.");
        }
        finally
        {
            busy = false;
        }
    }

    private async Task LoadAndAlignAsync(Guid group)
    {
        ShowStatus("Aligning to the room...");

        List<OVRSpatialAnchor.UnboundAnchor> unbound = new List<OVRSpatialAnchor.UnboundAnchor>();

        for (int attempt = 1; attempt <= MaxLoadAttempts; attempt++)
        {
            var result = await OVRSpatialAnchor.LoadUnboundSharedAnchorsAsync(group, unbound);
            if (this == null) return;

            if (result.Success && unbound.Count > 0)
            {
                if (unbound.Count > 1)
                {
                    Debug.LogWarning("ClassroomAnchor: group " + group + " returned " + unbound.Count +
                                     " anchors. Selecting by the published UUID; anything else risks two " +
                                     "headsets aligning to different points in the room.");
                }

                int index = IndexOfPublishedUuid(unbound);
                if (index < 0)
                {
                    // Do NOT fall back to unbound[0]. Being on the wrong anchor looks like working
                    // software and is worse than being unaligned, which at least puts the student
                    // on a seat and leaves everyone's heads visible.
                    Debug.LogWarning("ClassroomAnchor: the published anchor UUID is not in group " + group +
                                     "; not aligning.");
                    ShowStatus("Could not find the classroom anchor.\nUsing your assigned seat.");
                    currentGroup = group;
                    return;
                }

                OVRSpatialAnchor.UnboundAnchor target = unbound[index];

                if (boundAnchor != null && boundAnchor.Uuid == target.Uuid)
                {
                    // Already holding this exact anchor. Binding a second component to the same
                    // UUID throws, and Destroy is deferred to end of frame so releasing first
                    // would not help. Just re-derive the rig pose. (LoadUnboundSharedAnchorsAsync
                    // skips anchors that are already bound, so reaching this needs the SDK to
                    // change its mind — which is exactly when a silent double-bind would be worst.)
                    currentGroup = group;
                    Align();
                    return;
                }

                // The co-location test, and all of "students who are somewhere else are
                // unaffected". Localization can only succeed on a headset that has mapped this
                // physical space, so a false here means a different room. A false negative is
                // possible (badly mapped room, bad lighting) and survivable: that student just
                // gets the old seated behaviour and can press re-align.
                bool localized = await target.LocalizeAsync(LocalizeTimeoutSeconds);
                if (this == null) return;

                if (!localized)
                {
                    Debug.Log("ClassroomAnchor: the shared anchor did not localize within " +
                              LocalizeTimeoutSeconds + "s. This headset is not in the teacher's room; " +
                              "staying on the assigned seat.");
                    ShowStatus("You are not in the teacher's room.\nUsing your assigned seat.");
                    currentGroup = group;
                    return;
                }

                // Created inactive so OVRSpatialAnchor.Start() cannot run between AddComponent and
                // BindTo: Start mints a brand new anchor when it finds itself uncreated, and
                // BindTo throws on a component that is already creating or created. An inactive
                // GameObject never runs Start, which is a stronger guarantee than "there is no
                // await between these two lines".
                GameObject go = new GameObject("Classroom Anchor");
                go.SetActive(false);
                OVRSpatialAnchor anchor = go.AddComponent<OVRSpatialAnchor>();
                target.BindTo(anchor);
                go.SetActive(true);

                ReleaseAnchor();
                AdoptAnchor(anchor, group);
                return;
            }

            Debug.Log("ClassroomAnchor: no shared anchor for group " + group + " yet (attempt " + attempt +
                      "/" + MaxLoadAttempts + ", status " + result.Status + ").");

            if (attempt < MaxLoadAttempts)
            {
                await WaitSeconds(RetrySeconds * attempt);
                if (this == null) return;
            }
        }

        ShowStatus("Could not reach the classroom anchor.\nUsing your assigned seat.");
        currentGroup = group;
    }

    /// <summary>
    /// Which of the loaded anchors is the one the teacher actually published. Returns -1 rather
    /// than guessing: a group with an unexpected anchor in it is the failure mode where two
    /// headsets end up on different points in the room, so it has to be visible, not smoothed
    /// over.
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

    // ---------------------------------------------------------------- alignment

    /// <summary>
    /// The student-facing "Re-align to the room" control, and what CameraController2 does with a
    /// recenter press once this client is aligned. Instant when the anchor is still bound.
    /// </summary>
    public void ReAlign()
    {
        if (boundAnchor != null)
        {
            Align();
            return;
        }

        if (currentGroup != Guid.Empty)
        {
            LoadAndAlign(currentGroup);
            return;
        }

        Guid group;
        if (seats != null && seats.TryGetAnchorGroup(out group))
        {
            LoadAndAlign(group);
            return;
        }

        ShowStatus("The teacher has not placed the classroom yet.");
    }

    /// <summary>
    /// The teacher's "Place Room" control. Recenter first so the world origin lands one metre in
    /// front of where the teacher is actually standing now, then drop a brand new anchor there.
    /// </summary>
    public void PlaceClassroomHere()
    {
        if (busy)
        {
            // Bail before un-aligning, or a double press would leave the teacher off the anchor
            // with no new one on the way.
            ShowStatus("Still placing the classroom...");
            return;
        }

        // Let go of the old anchor before recentering, not just the aligned flag. HoldAlignment
        // runs every frame off boundAnchor alone, so leaving it bound would re-derive the rig from
        // the anchor we are about to replace within the same frame — silently undoing the recenter
        // and dropping the new anchor exactly where the old one was.
        ReleaseAnchor();

        CameraController2 r = Rig;
        if (r != null)
        {
            // Clear first, or RecenterToSeat would helpfully re-align to the anchor we are about
            // to replace instead of recentering.
            r.ClearAlignment();
            r.RecenterToSeat();
        }

        anchorPlaced = false;
        PlaceClassroomAnchor();
    }

    private void AdoptAnchor(OVRSpatialAnchor anchor, Guid group)
    {
        boundAnchor = anchor;
        currentGroup = group;

        Debug.Log("ClassroomAnchor: bound to anchor " + anchor.Uuid + " in group " + group + ".");

        // Do not announce alignment from a pose the runtime has not actually given us yet.
        // OVRSpatialAnchor.UpdateTransform only writes the transform when it got a pose, so an
        // untracked anchor leaves a stale one in place — and on a freshly created GameObject that
        // stale pose is the world origin with identity rotation, which AlignRigToAnchor would
        // happily accept as "already aligned" and then report co-located from an arbitrary frame.
        // HoldAlignment picks it up as soon as it is tracked, and until then this client correctly
        // stays a remote student on its assigned seat.
        if (!anchor.IsTracked)
        {
            Debug.Log("ClassroomAnchor: bound anchor " + anchor.Uuid + " is not tracked yet; " +
                      "alignment will start when it is.");
            return;
        }

        Align();
    }

    /// <summary>
    /// The announced, transition-time alignment: once per adoption or per re-align press. The
    /// work itself is HoldAlignment's, which also runs every frame.
    /// </summary>
    private void Align()
    {
        if (boundAnchor == null) return;

        CameraController2 r = Rig;
        if (r == null)
        {
            Debug.LogWarning("ClassroomAnchor: no XRRig with a CameraController2 to align.");
            return;
        }

        if (!boundAnchor.IsTracked)
        {
            // Never claim an alignment that did not happen. HoldAlignment declines to align to an
            // anchor the runtime cannot currently locate, and it will pick this one up on its own
            // the moment it can, so the honest thing to say now is that we are still looking.
            ShowStatus("Finding the classroom...");
            return;
        }

        HoldAlignment();

        // Only here, not in HoldAlignment: a per-frame ShowStatus would pin the label on screen
        // forever.
        ShowStatus("Aligned to the room.");
    }

    /// <summary>
    /// Re-derive the rig pose from the anchor. Every frame while bound, not once at adoption: the
    /// anchor's tracking-space pose is not a constant. The runtime recenters the tracking origin
    /// on its own (OVRManager.AllowRecenter defaults to true and OVRDisplay polls
    /// OVRPlugin.GetLocalTrackingSpaceRecenterCount every frame on Quest), and it refines anchor
    /// poses as the room map improves. Each of those slides a one-shot alignment permanently out
    /// of the shared frame — which is what "sometimes the cones are right and sometimes they are
    /// not" was.
    ///
    /// Cheap: the TryLocateSpace is already being made by OVRSpatialAnchor.Update() whether we
    /// read it or not, so this costs one SetPositionAndRotation. Idempotent by construction —
    /// AlignRigToAnchor drives the anchor onto the world origin, which is a fixed point, so a
    /// frame in which nothing moved writes back the pose that is already there.
    /// </summary>
    private void HoldAlignment()
    {
        if (boundAnchor == null) return;

        // Do not align to an anchor the runtime cannot currently locate. UpdateTransform only
        // writes the transform when it got a pose, so an untracked anchor leaves a stale one in
        // place. Holding the last good rig pose is right: the user has not moved, only the tracker
        // has stopped reporting.
        if (!boundAnchor.IsTracked)
        {
            NoteUntracked();
            return;
        }

        ClearUntracked();

        CameraController2 r = Rig;
        if (r != null) r.AlignRigToAnchor(boundAnchor.transform);
    }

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

    private void ReleaseAnchor()
    {
        if (boundAnchor == null) return;

        Destroy(boundAnchor.gameObject);
        boundAnchor = null;

        // Re-arm the hysteresis, or a release that happened while untracked would leave the
        // "already told the user" flag set and the next anchor's dropout would be silent.
        ClearUntracked();
    }

    private CameraController2 Rig
    {
        get
        {
            if (rig == null)
            {
                GameObject go = GameObject.Find("XRRig");
                if (go != null) rig = go.GetComponent<CameraController2>();
            }
            return rig;
        }
    }

    /// <summary>
    /// Without a headset the whole anchor path is a no-op: OVRManager provisions the tracking
    /// session the anchors live in. This is what keeps the app Editor-testable on a keyboard.
    /// </summary>
    private static bool AnchorsAvailable()
    {
        return OVRManager.instance != null && OVRManager.isHmdPresent;
    }

    private async Task WaitSeconds(float seconds)
    {
        // Task.Yield rather than Task.Delay so the continuation stays on Unity's main thread —
        // the same thing OVRSpatialAnchor does internally while it waits for creation.
        float until = Time.realtimeSinceStartup + seconds;
        while (Time.realtimeSinceStartup < until)
        {
            await Task.Yield();
            if (this == null) return;
        }
    }

    // ---------------------------------------------------------------- input and status

    private void ReadReAlignInput()
    {
        if (inputs == null)
        {
            GameObject go = GameObject.Find("Input Reader");
            if (go != null) inputs = go.GetComponent<InputReader>();
            if (inputs == null) return;
        }

        if (drawing == null) drawing = FindFirstObjectByType<LineDrawer>();

        // A is two gestures: a TAP re-aligns, a HOLD plus the left joystick scales vector fields
        // (LineDrawer's "scalingVectorField" state). Re-align therefore has to resolve on the
        // RELEASE, and it has to latch the fact that a scale happened — by the frame A comes up,
        // LineDrawer may already have dropped back to "listening", so reading the state on the
        // release frame is too late. This class runs at [DefaultExecutionOrder(10)], after
        // LineDrawer, so the state it reads is this frame's.
        //
        // Gating on ButtonADown alone would not have saved this: on the frame A goes down the user
        // has not touched the joystick yet, so currentAction is still "listening" and a co-located
        // student starting a scale gesture would get a cloud re-localization every time.
        if (inputs.ButtonADown) aHeldConsumed = false;
        if (drawing != null && drawing.currentAction == "scalingVectorField") aHeldConsumed = true;

        if (!inputs.ButtonAUp) return;

        if (aHeldConsumed)
        {
            aHeldConsumed = false;
            return;
        }

        // Gate on the drawing state machine so it cannot fire mid-stroke or mid-grab, exactly as
        // MenuControl does.
        if (drawing != null && drawing.currentAction != "listening") return;

        ReAlign();
    }

    private void ShowStatus(string message)
    {
        Debug.Log("ClassroomAnchor: " + message.Replace("\n", " "));

        if (statusText == null) CreateStatusText();
        if (statusText == null) return;

        statusText.SetText(message);
        statusText.gameObject.SetActive(true);
        statusHideAt = Time.realtimeSinceStartup + StatusMessageSeconds;
    }

    private void TickStatus()
    {
        if (statusText == null || !statusText.gameObject.activeSelf) return;
        if (Time.realtimeSinceStartup >= statusHideAt) statusText.gameObject.SetActive(false);
    }

    /// <summary>
    /// A head-locked label low in the field of view. Silence during alignment reads as a bug, and
    /// there is no other HUD in this project to put the message on.
    /// </summary>
    private void CreateStatusText()
    {
        Camera cam = Camera.main;
        if (cam == null) return;

        GameObject go = new GameObject("Alignment Status");

        // AddComponent first: TextMeshPro pulls in a RectTransform through RequireComponent, which
        // replaces the plain Transform this GameObject was created with.
        statusText = go.AddComponent<TextMeshPro>();
        statusText.fontSize = 1.1f;
        statusText.alignment = TextAlignmentOptions.Center;
        statusText.color = Color.white;

        RectTransform rect = go.transform as RectTransform;
        if (rect != null) rect.sizeDelta = new Vector2(1.6f, 0.4f);

        go.transform.SetParent(cam.transform, false);
        go.transform.localPosition = new Vector3(0f, -0.28f, 1f);
        go.transform.localRotation = Quaternion.identity;
        go.transform.localScale = Vector3.one;
    }
}
