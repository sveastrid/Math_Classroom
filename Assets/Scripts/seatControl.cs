using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using Unity.VisualScripting.Antlr3.Runtime;
using UnityEngine;

public class seatControl : NetworkBehaviour
{
    public List<Vector3> seats;
    public PlayerControls player;
    public InputReader inputs;

    NetworkVariable<bool> assignedSeats = new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    // The UUID of the one anchor inside anchorGroup (below) that everybody must align to, as a
    // 36-character Guid string. The group alone is not enough: LoadUnboundSharedAnchorsAsync
    // returns a list, its order is not documented as stable, and "Place Room" exists so the
    // teacher can share again. Taking the first entry is how two headsets end up on different
    // points in the room.
    //
    // Declared BEFORE anchorGroup on purpose. Netcode serializes a behaviour's NetworkVariables in
    // declaration order and fires each OnValueChanged as it reads it, so the UUID has to land
    // first — otherwise the group's handler starts a load while this is still empty.
    NetworkVariable<FixedString64Bytes> anchorUuid = new NetworkVariable<FixedString64Bytes>("", NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    // The shared-anchor group UUID for this room, as a 36-character Guid string.
    //
    // It lives here rather than on PlayerControls because there is exactly one Seating Manager,
    // every script already resolves it by name, and it is semantically the thing that owns where
    // people are in space. PlayerControls has no cross-player lookup, and its roomOwner flag is
    // only set by a ServerRpc AFTER spawn, so "find the owner's player object" has a window in
    // which it finds nobody.
    //
    // Empty until the teacher's headset has actually created, saved AND shared an anchor —
    // publishing earlier just makes every client burn its retry budget on an anchor that does
    // not exist yet.
    NetworkVariable<FixedString64Bytes> anchorGroup = new NetworkVariable<FixedString64Bytes>("", NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private NetworkVariable<FixedString64Bytes>.OnValueChangedDelegate anchorGroupHandler;

    // Start is called before the first frame update
    void Start()
    {
        makeSeats();
    }

    public override void OnNetworkSpawn()
    {
        ClassroomAnchor anchors = ClassroomAnchor.EnsureInstance();
        anchors.SetSeating(this);

        // Read once AND subscribe. OnValueChanged does not fire for the value a late joiner
        // receives during initial synchronization, so a subscription on its own silently misses
        // every client that arrives after the teacher has already shared. PlayerControls reads
        // playerName the same way for the same reason.
        anchors.OnAnchorGroupReceived(anchorGroup.Value.ToString());

        anchorGroupHandler = (oldVal, newVal) => anchors.OnAnchorGroupReceived(newVal.ToString());
        anchorGroup.OnValueChanged += anchorGroupHandler;
    }

    public override void OnNetworkDespawn()
    {
        // NetworkReconnectHandler shuts the client down and restarts it on any dropped
        // connection, which despawns and respawns this scene object. Without this the handler
        // list grows by one every reconnect.
        if (anchorGroupHandler != null)
        {
            anchorGroup.OnValueChanged -= anchorGroupHandler;
            anchorGroupHandler = null;
        }
    }

    /// <summary>
    /// Server only. Called by ClassroomAnchor once ShareAsync has actually succeeded.
    /// </summary>
    public void PublishAnchorGroup(Guid group, Guid anchor)
    {
        if (!IsServer)
        {
            Debug.LogWarning("seatControl.PublishAnchorGroup called on a client; ignoring.");
            return;
        }

        // UUID before group. anchorGroup's OnValueChanged is what makes every client start
        // loading, and a client that starts before the UUID has arrived would look the anchor up
        // against an empty string and refuse to align.
        anchorUuid.Value = new FixedString64Bytes(anchor.ToString());
        anchorGroup.Value = new FixedString64Bytes(group.ToString());
        Debug.Log("seatControl: published anchor group " + group + " anchor " + anchor);
    }

    public bool TryGetAnchorGroup(out Guid group)
    {
        return Guid.TryParse(anchorGroup.Value.ToString(), out group) && group != Guid.Empty;
    }

    public bool TryGetAnchorUuid(out Guid anchor)
    {
        return Guid.TryParse(anchorUuid.Value.ToString(), out anchor) && anchor != Guid.Empty;
    }

    private void makeSeats()
    {
        seats = new List<Vector3>();
        // Concentric floor arcs instead of stacked vertical rows — MR has a real floor
        // and a real ceiling, so seats must all sit at y = 0.
        float[] radii = { 2.0f, 2.9f, 3.8f };

        foreach (float r in radii)
        {
            for (float theta = Mathf.PI / 2; theta < Mathf.PI; theta += Mathf.PI / 10)
            {
                if (theta > Mathf.PI / 2)
                {
                    seats.Add(new Vector3(r * Mathf.Cos(theta), 0, r * Mathf.Sin(theta)));
                    seats.Add(new Vector3(-r * Mathf.Cos(theta), 0, r * Mathf.Sin(theta)));
                }
                else
                {
                    seats.Add(new Vector3(r * Mathf.Cos(theta), 0, r * Mathf.Sin(theta)));
                }
            }
        }
    }

    /// <summary>
    /// Seat lookup that cannot throw. Relay allocates 12 slots but the arc geometry and the
    /// client list can disagree, and PlayerControls indexes this by connection order — an out
    /// of range or missing client id used to throw ArgumentOutOfRangeException on join.
    /// </summary>
    public Vector3 GetSeat(int index)
    {
        if (seats == null || seats.Count == 0)
        {
            makeSeats();
        }

        if (index < 0)
        {
            Debug.LogWarning("seatControl.GetSeat: client id not found in the connected client list; using the last seat.");
            return seats[seats.Count - 1];
        }

        if (index >= seats.Count)
        {
            Debug.LogWarning($"seatControl.GetSeat: seat {index} requested but only {seats.Count} exist; wrapping.");
            return seats[index % seats.Count];
        }

        return seats[index];
    }

    public void Setup(PlayerControls newPlayer)
    {
        player = newPlayer;
    }

    public bool AssignedSeatsOn()
    {
        return assignedSeats.Value;
    }

    public void TurnOnAssignedSeats()
    {
        ChangeAssignedSeatsServerRpc(true);
    }

    public void TurnOffAssignedSeats()
    {
        ChangeAssignedSeatsServerRpc(false);
    }

    [ServerRpc(RequireOwnership = false)]
    private void ChangeAssignedSeatsServerRpc(bool assigned)
    {
        assignedSeats.Value = assigned;
    }
}
