using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Unity.Netcode;
using TMPro;
using Unity.Collections;

public class PlayerControls : NetworkBehaviour
{
    public InputReader inputs;
    public TextMeshPro username;
    public Transform usernameTransform;
    public Transform myCam;
    public RelayVivox relayVivoxInfo;
    public Transform localLeft;
    public Transform localRight;
    public Transform playerLeft;
    public Transform playerRight;
    public Transform face;
    public Transform body;
    public seatControl theSeats;
    public Transform rig;

    // The mainFace mesh pivot sits this far below the eye point. Used by the owner to write
    // facePos and by everyone else to recover the eye point from it, so it is one constant
    // rather than the same magic number in two places.
    private const float FaceBelowEyes = 0.36f;

    // Nametag clearance above the eye point. Must clear the top of a real head seen through
    // passthrough, not just the top of the virtual one — the virtual head is hidden for
    // co-located players (ApplyAvatarVisibility).
    public float NameTagAboveEyes = 0.28f;

    // Touch v3 (Quest 1 / 2) and Touch Plus (Quest 3 / 3S) do not put the tracked grip pose in
    // the same place relative to the plastic, and every hand offset in this project was eyeballed
    // against Touch v3. The owner applies it, because the owner is the only one that knows what it
    // is holding.
    //
    // Grip-local metres, applied through the controller's rotation: +z runs along the controller's
    // forward axis. Both hands get the same vector, so a nonzero x would need mirroring on the
    // left — measure before assuming one is needed.
    //
    // Both default to zero, i.e. no correction at all, and should stay that way until somebody
    // actually measures the difference on two headsets (fix1.md §3.3). Do not fill these in from
    // a blog post or from fix1.md itself — neither has measured this hardware.
    public Vector3 TouchV3GripCalibration = Vector3.zero;
    public Vector3 TouchPlusGripCalibration = Vector3.zero;

    // Master switch for the remote avatar's head and body. Off: they never render, for anybody,
    // co-located or not — which is what was asked for while the alignment work in fix2.md is in
    // flight, because a head drawn in the wrong place is worse than no head at all.
    //
    // The colocation logic in ApplyAvatarVisibility is intact and correct; ticking this restores
    // it. What it does NOT restore is the reason it was switched off: "co-located" is a claim a
    // client cannot always back up, so the head was appearing exactly when the alignment had
    // silently failed.
    //
    // Also set inactive in Player.prefab, because OnNetworkSpawn is not the first frame these
    // objects exist and one frame of a head in the wrong place is one frame too many.
    public bool ShowRemoteHeadAndBody = false;

    // Whichever of the two above matches this headset, resolved once at spawn.
    private Vector3 gripCalibration = Vector3.zero;

    private NetworkVariable<bool>.OnValueChangedDelegate colocatedHandler;
    private System.Action localAlignmentHandler;

    public NetworkVariable<FixedString32Bytes> playerName = new NetworkVariable<FixedString32Bytes>("username", NetworkVariableReadPermission.Everyone,NetworkVariableWritePermission.Server);
    public NetworkVariable<Vector3> lHPos = new NetworkVariable<Vector3>(new Vector3(0,0,0),NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    public NetworkVariable<Vector3> lHRot = new NetworkVariable<Vector3>(new Vector3(1, 0, 0), NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    public NetworkVariable<Vector3> rHPos = new NetworkVariable<Vector3>(new Vector3(0, 0, 0), NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    public NetworkVariable<Vector3> rHRot = new NetworkVariable<Vector3>(new Vector3(1, 0, 0), NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    public NetworkVariable<Vector3> facePos = new NetworkVariable<Vector3>(new Vector3(1, 0, 0), NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    public NetworkVariable<Vector3> faceRot = new NetworkVariable<Vector3>(new Vector3(1, 0, 0), NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    public NetworkVariable<Vector3> mySeat = new NetworkVariable<Vector3>(new Vector3(0,0,0), NetworkVariableReadPermission.Everyone,NetworkVariableWritePermission.Server);
    public NetworkVariable<bool> roomOwner = new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    // True once this player's rig has been aligned to the classroom's shared spatial anchor, i.e.
    // they are physically in the teacher's room. Owner-written, because only the client that ran
    // the localization knows. Same shape as roomOwner, opposite writer.
    public NetworkVariable<bool> colocated = new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    public override void OnNetworkSpawn()
    {
        this.mySeat.OnValueChanged += (oldVal, newVal) =>
        {
            if (IsOwner)
            {
                GameObject.Find("XRRig").GetComponent<CameraController2>().InitializePosition();
            }
        };

        relayVivoxInfo = GameObject.Find("Network Manager").GetComponent<RelayVivox>();
        inputs = GameObject.Find("Input Reader").GetComponent<InputReader>();
        usernameTransform = this.GetComponent<Transform>().GetChild(1);
        myCam = Camera.main.transform;
        localLeft = GameObject.Find("Left Hand").transform;
        playerLeft = this.transform.GetChild(2);
        localRight = GameObject.Find("Right Hand").transform;
        playerRight = this.transform.GetChild(3);
        face = this.transform.GetChild(4);
        // Player.prefab's five children, in order: 0 tornado (the body), 1 Username, 2 PlayerLeft,
        // 3 PlayerRight, 4 mainFace (the head). Every one of these is a hardcoded index, so
        // reordering or deleting a child in the prefab shifts the rest and mis-binds them with no
        // compile error — deactivate, never delete. See ApplyAvatarVisibility.
        body = this.transform.GetChild(0);
        theSeats = GameObject.Find("Seating Manager").GetComponent<seatControl>();
        rig = GameObject.Find("XRRig").transform;


        if (IsOwner)
        {
            gripCalibration = ResolveGripCalibration();
            SetRoomOwnerServerRpc(relayVivoxInfo.roomOwner);
            SetPlayerNameServerRpc(relayVivoxInfo.myUserDisplayName);
            GameObject.Find("Seating Manager").GetComponent<seatControl>().Setup(this);
            CameraController2 mainRig = GameObject.Find("XRRig").GetComponent<CameraController2>();
            mainRig.Setup(this);
            GameObject.Find("Menu Manager").GetComponent<MenuControl>().Setup(this);
            FindMySeatServerRpc(roomOwner.Value, this.GetComponent<NetworkObject>().OwnerClientId);
        }
        
        username = this.GetComponent<Transform>().GetChild(1).GetComponent<TextMeshPro>();
        username.SetText(playerName.Value.ToString());
        
        if (IsOwner)
        {
            for (int i = 0; i<this.transform.childCount; i++)
            {
                this.transform.GetChild(i).gameObject.SetActive(false);
            }
        }
        else
        {
            // The !IsOwner guard is load-bearing: the branch above has already deactivated every
            // child of your own avatar so you do not see your own floating head, and re-running
            // this there would put it back in front of your own camera.
            ApplyAvatarVisibility();

            // colocated is written after alignment succeeds rather than at spawn, and the local
            // user can align at any point too, so read once AND subscribe to both signals.
            // OnValueChanged does not fire for the value a late joiner receives during initial
            // synchronization, which is why the read above is not redundant.
            colocatedHandler = (oldVal, newVal) => ApplyAvatarVisibility();
            colocated.OnValueChanged += colocatedHandler;

            localAlignmentHandler = ApplyAvatarVisibility;
            CameraController2.LocalAlignmentChanged += localAlignmentHandler;
        }

        this.playerName.OnValueChanged += (oldVal, newVal) =>
        {
            username.SetText(playerName.Value.ToString());
        };
    }

    public override void OnNetworkDespawn()
    {
        // NetworkReconnectHandler shuts the client down and restarts it on any dropped connection,
        // which despawns and respawns every player object. LocalAlignmentChanged is static and
        // outlives them, so without this it accumulates handlers on destroyed avatars.
        if (colocatedHandler != null)
        {
            colocated.OnValueChanged -= colocatedHandler;
            colocatedHandler = null;
        }

        if (localAlignmentHandler != null)
        {
            CameraController2.LocalAlignmentChanged -= localAlignmentHandler;
            localAlignmentHandler = null;
        }
    }

    /// <summary>
    /// Decide whether this player's head and body render. One function, so there is no second
    /// code path that could disagree.
    ///
    /// While ShowRemoteHeadAndBody is off they never render at all, which is the current
    /// requirement. Everything below describes what ticking it back on restores.
    ///
    /// Show this player's head and body unless they and the local user are in the same real room.
    ///
    /// "Same room" means both are aligned to the classroom's shared spatial anchor, which is the
    /// only signal in this project for two people being in one physical space (ClassroomAnchor:
    /// an anchor can only localize on a headset that has mapped that space). When it holds, the
    /// other person's real head and body are already visible through passthrough and a virtual
    /// copy renders on top of them. Both halves of the test matter: hiding a co-located teacher's
    /// head from a REMOTE student would leave them watching two disembodied hands with nothing
    /// real behind them, which is far too little presence.
    ///
    /// Deactivating rather than deleting. Transform.GetChild returns inactive children and
    /// assigning .position to one is legal, so Update goes on writing the head pose into a hidden
    /// object harmlessly, and re-showing it is one SetActive. The nametag deliberately stays —
    /// with the head gone it is the only thing left that says whose hands those are.
    /// </summary>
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

    // Update is called once per frame
    void Update()
    {
        if (!IsOwner)
        {
            // Driven from the networked head pose, not from a fixed height above the avatar root.
            // The root used to be a reliable stand-in for the head because the tracking origin was
            // eye level and a 1.36 m eye height was assumed on both sides of the arithmetic; under
            // the floor-level origin the root is the user's real feet and says nothing about how
            // tall they are, so a fixed offset lands the tag across the face of anyone over about
            // 1.45 m. A per-height number in the prefab would only move the problem to whoever
            // sits down. facePos is also owner-written, whereas the root's position rides on a
            // server-authoritative NetworkTransform that a client is not really entitled to set.
            //
            // Position before rotation: the billboard is derived from where the tag IS, so
            // computing it first also removes a one-frame lag that was there before.
            usernameTransform.position = facePos.Value +
                new Vector3(0f, FaceBelowEyes + NameTagAboveEyes, 0f);

            Vector3 lookDirection = myCam.position - usernameTransform.position;
            usernameTransform.rotation = Quaternion.LookRotation(-lookDirection);
            playerLeft.position = lHPos.Value;
            if (lHRot.Value != Vector3.zero)
            {
                playerLeft.rotation = Quaternion.LookRotation(lHRot.Value);
            }
            playerRight.position = rHPos.Value;
            if (rHRot.Value != Vector3.zero)
            {
                playerRight.rotation = Quaternion.LookRotation(rHRot.Value);
            }
            face.position = facePos.Value;
            if (faceRot.Value != Vector3.zero)
            {
                face.rotation = Quaternion.LookRotation(faceRot.Value);
            }
            

        }
        else
        {
            Vector3 faceOffset = new Vector3(0, FaceBelowEyes, 0);
            // Floor-level tracking origin: the rig's y IS the real floor, so project the head
            // straight down onto it. The old code subtracted a hardcoded 1.36 m eye height,
            // which now double-counts and leaves the avatar root floating ~0.3 m up.
            //
            // After the vertical half of anchor alignment (CameraController2.AlignRigToAnchor)
            // rig.position.y is no longer exactly 0 for an aligned player — it is their own floor
            // expressed in the shared frame. That is the number wanted here.
            this.transform.position = new Vector3(myCam.position.x, rig.position.y, myCam.position.z);
            facePos.Value = myCam.position - faceOffset;
            faceRot.Value = myCam.forward;
            // The tracked pose itself, plus a per-controller-generation correction that is zero
            // until measured. The 0.2 m push along the grip's forward axis that used to be added
            // here now lives entirely in Player.prefab, where the cone's own -1.22 local z very
            // nearly cancelled it: three hand-tuned numbers in two files netting out to -4.4 cm,
            // with a 20 cm lever arm in the middle that amplified every difference in where a
            // runtime puts the grip pose. Same cone position on screen, one number to calibrate.
            lHPos.Value = localLeft.position + localLeft.rotation * gripCalibration;
            rHPos.Value = localRight.position + localRight.rotation * gripCalibration;
            lHRot.Value = localLeft.forward;
            rHRot.Value = localRight.forward;
        }
    }

    /// <summary>
    /// Pick the grip correction for the controllers this headset is actually holding, once, at
    /// spawn. Guarded exactly the way ClassroomAnchor.AnchorsAvailable is: with no HMD the Editor
    /// keyboard path must not reach into OVRPlugin at all, and a keyboard "hand" has no grip pose
    /// to correct anyway.
    ///
    /// Quest Pro's Touch Pro falls in the default bucket. That is a guess rather than a
    /// measurement; give it its own entry if one ever turns up in a classroom.
    /// </summary>
    private Vector3 ResolveGripCalibration()
    {
        if (OVRManager.instance == null || !OVRManager.isHmdPresent) return Vector3.zero;

        switch (OVRPlugin.GetSystemHeadsetType())
        {
            case OVRPlugin.SystemHeadset.Meta_Quest_3:
            case OVRPlugin.SystemHeadset.Meta_Quest_3S:
            case OVRPlugin.SystemHeadset.Meta_Link_Quest_3:
            case OVRPlugin.SystemHeadset.Meta_Link_Quest_3S:
                return TouchPlusGripCalibration;
            default:
                return TouchV3GripCalibration;
        }
    }

    [ServerRpc(RequireOwnership =false)]
    private void SetPlayerNameServerRpc(string name)
    {
        playerName.Value = name;
    }
    
    [ServerRpc(RequireOwnership =false)]
    private void FindMySeatServerRpc(bool IsRoomOwner, ulong myId)
    {
        if (colocated.Value)
        {
            // This player is standing where their real body is. Assigning them a seat would drag
            // them out of it, and it would also consume an arc position that a remote student
            // could then be placed on. Leaving mySeat untouched matters as much as the value —
            // changing it fires InitializePosition on the owner.
            return;
        }

        if (IsRoomOwner)
        {
            mySeat.Value = new Vector3(0, 0, -1f);
        }
        else
        {
            List<ulong> clientIds = new List<ulong>();

            foreach (var client in NetworkManager.Singleton.ConnectedClients)
            {
                clientIds.Add(client.Key);
            }
            mySeat.Value = theSeats.GetSeat(clientIds.IndexOf(myId));
        }
    }

    public Vector3 GetMySeat()
    {
        return mySeat.Value;
    }

    /// <summary>
    /// Called by CameraController2 when this client aligns to (or loses) the classroom anchor.
    /// Owner-write, so it is a direct assignment rather than a ServerRpc.
    /// </summary>
    public void SetColocated(bool isColocated)
    {
        if (!IsOwner || !IsSpawned) return;
        if (colocated.Value == isColocated) return;

        colocated.Value = isColocated;
    }

    public bool GetIsColocated()
    {
        return colocated.Value;
    }

    [ServerRpc(RequireOwnership =false)]
    public void SetRoomOwnerServerRpc(bool IsRoomOwner)
    {
        roomOwner.Value = IsRoomOwner;
    }

    public bool GetIsRoomOwner()
    {
        return roomOwner.Value;
    }
}
