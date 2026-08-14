using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Diagnostic for fix1.md §3. Prints, once a second, the numbers that separate a vertical
/// frame error from a controller-geometry error. Attached to "XRRig"; the output lands in the
/// in-headset debug box via DebugLog, so no adb logcat and no tether. Delete it, or untick the
/// component in the Inspector, when you are done — it logs forever and the box only holds ten
/// lines.
///
/// Two readings, both taken with the app running on both headsets:
///
///   δ (fix1.md §3.2) — rest both headsets on the same table, side by side, upright, and compare
///   head.y. Two identical physical heights that read differently differ by exactly the amount the
///   two headsets disagree about where the floor is. Take this reading with aligned=False on both,
///   or you are measuring height above the teacher's floor instead of above your own.
///
///   ε (fix1.md §3.3) — both users hold their right controllers physically touching, tip to tip,
///   and hold still. rH.y (this headset's own hand) and the remote player's rH.y (what they
///   broadcast) should read the same. Subtracting δ from the difference leaves the amount the two
///   controller generations disagree about where the grip pose sits inside the plastic.
///
/// It also carries fix2.md §5's three numbers, which are what separate "the fix works" from
/// "we got lucky":
///
///   recenters — every time the runtime moved the tracking origin under us. Before per-frame
///   alignment, a tick here and the other person's cones jumping are the same event. After it,
///   the count goes up and nothing visible moves.
///
///   tracked — whether the anchor can currently be located. False for more than a moment means
///   this client is holding its last good pose rather than deriving a new one.
///
///   uuid — the anchor this headset is actually on. Two headsets showing different values are
///   aligned to different points in the room, which is the one thing the cones cannot tell you.
/// </summary>
public class ColocationProbe : MonoBehaviour
{
    public float IntervalSeconds = 1f;

    private float nextAt;
    private Transform cam;
    private Transform rightHand;

    private int recenterCount;
    private bool subscribed;

    void OnDisable()
    {
        Unsubscribe();
    }

    /// <summary>
    /// Every system-initiated recenter of the tracking origin. OVRDisplay polls
    /// OVRPlugin.GetLocalTrackingSpaceRecenterCount() every frame on Quest and raises this
    /// regardless of who asked, so it catches the ones the app never requested — which are
    /// exactly the ones that used to slide a one-shot alignment out of the shared frame.
    ///
    /// Subscribed lazily rather than in OnEnable: OVRManager.display does not exist until
    /// OVRManager has initialized, which is its Awake only when OVRPlugin is already up and its
    /// Update otherwise. It stays null forever in the Editor with no headset, which is why this
    /// is a poll rather than a one-shot.
    /// </summary>
    private void Subscribe()
    {
        if (subscribed || OVRManager.display == null) return;

        OVRManager.display.RecenteredPose += OnRecentered;
        subscribed = true;
    }

    private void Unsubscribe()
    {
        if (!subscribed) return;

        if (OVRManager.display != null) OVRManager.display.RecenteredPose -= OnRecentered;
        subscribed = false;
    }

    private void OnRecentered()
    {
        recenterCount++;
        Debug.Log("probe RECENTER #" + recenterCount + " - the tracking origin just moved.");
    }

    void Update()
    {
        Subscribe();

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
        // (SecondScene.unity m_TrackingOriginMode: 2), so the rig transform's origin is the
        // tracking origin — until AlignRigToAnchor moves it onto the teacher's floor, which is
        // what aligned= is there to tell you.
        string line = string.Format("probe rig.y={0:F3} head.y={1:F3} rH.y={2:F3} aligned={3}",
            transform.position.y, cam.position.y, rightHand.position.y,
            CameraController2.LocalIsAligned);

        ClassroomAnchor anchors = ClassroomAnchor.Instance;
        line += string.Format(" | anchored={0} tracked={1} uuid={2} recenters={3}",
            anchors != null && anchors.IsAnchored,
            anchors != null && anchors.IsAnchorTracked,
            anchors != null ? anchors.BoundUuidShort : "-",
            recenterCount);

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
