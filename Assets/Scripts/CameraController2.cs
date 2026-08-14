using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.XR;
using TMPro;

public class CameraController2 : MonoBehaviour
{
    public InputReader Inputs;
    public Transform RightHand;
    float yAngle;
    float movement;
    public seatControl theSeats;
    public PlayerControls myPlayer;
    public Transform head;

    public float RotationAngle;
    public float RotationSpeed;
    public float MovingSpeed;

    // A shared anchor placed at the teacher's floor should localize within a few centimetres of
    // this headset's own floor. Anything past this is a tracking failure, not a calibration
    // difference. Generous on purpose — a teacher standing on a step counts as legitimate.
    public float MaxAnchorHeightDisagreement = 0.25f;

    // Seconds between repeats of the anchor-height warning. AlignRigToAnchor runs every frame
    // (ClassroomAnchor.HoldAlignment), so an unrate-limited warning is a log flood — and the
    // interesting events are "it started" and "it stopped", not the sixty in between.
    public float HeightWarningIntervalSeconds = 5f;
    private float nextHeightWarningAt;

    private bool rightJoystickReleased = true;
    private bool recentered = false;

    /// <summary>
    /// True once this client's rig has been aligned to the classroom's shared spatial anchor,
    /// i.e. this user is physically in the teacher's room. Every path in this class that moves
    /// the rig has to check it: the rig pose IS the alignment, so moving the rig for any other
    /// reason slides every drawing away from the real place it was made.
    /// </summary>
    public bool IsAligned { get { return isAligned; } }
    private bool isAligned;

    /// <summary>
    /// The same flag, reachable without a reference to the rig, plus a change notification.
    /// There is exactly one XRRig per client so this is not a second source of truth — it exists
    /// because the remote avatars in PlayerControls have to know whether the LOCAL user is in the
    /// room before deciding whether to draw somebody's head, and a spawned player object has no
    /// wiring to the rig. Static state that outlives a scene load is the same shape
    /// PassthroughController and MenuControl already use.
    /// </summary>
    public static bool LocalIsAligned { get; private set; }
    public static event System.Action LocalAlignmentChanged;

    // Start is called before the first frame update
    void Start()
    {
        if (head == null && Camera.main != null)
        {
            head = Camera.main.transform;
        }
    }

    // Update is called once per frame
    void Update()
    {
        if (theSeats.AssignedSeatsOn())
        {
            // Seat assignment is a one-shot recenter in MR, not a per-frame lock.
            // Physical walking must remain the user's own — re-setting the rig every frame
            // cancels out real steps and is instantly nauseating in passthrough.
            //
            // This one fires with no action by the local user: the teacher presses "On" and it
            // triggers on every client at once. Without the IsAligned check, that teleports every
            // co-located student off the shared frame mid-class. Students sitting in real chairs
            // in a real room are already seated — "assigned seats" only means anything for the
            // students who are not in the room, and the teacher's UI should say so.
            if (!recentered && myPlayer != null)
            {
                if (!IsAligned)
                {
                    RecenterToSeat();
                }
                recentered = true;
            }
        }
        else if (IsAligned)
        {
            recentered = false;

            // Aligned players lose joystick locomotion and the M/N debug tilt: moving or tipping
            // the rig is precisely what alignment forbids. You walk instead of gliding, which is
            // normal for colocated MR. Recenter still works, and re-aligns rather than reseating.
            if (Inputs.RightJoystickButtonDown && myPlayer != null)
            {
                RecenterToSeat();
            }
        }
        else
        {
            recentered = false;
            //rotation
            if (Inputs.RightControllerFound)
            {
                if ((Inputs.rightJoystick[0] > .95 || Inputs.rightJoystick[0] < -.95) && rightJoystickReleased)
                {
                    rightJoystickReleased = false;
                    this.transform.Rotate(0f, Inputs.rightJoystick[0] * RotationAngle, 0f, Space.World);
                }
                if (Inputs.rightJoystick[0] < .95 && Inputs.rightJoystick[0] > - .95)
                {
                    rightJoystickReleased = true;
                }
            }
            else
            {
                yAngle = Inputs.rightJoystick[0];
                this.transform.Rotate(0f, yAngle * RotationSpeed, 0f, Space.World);
            }
            
            

            //translation
            movement = Inputs.rightJoystick[1];
            this.transform.Translate(RightHand.forward * MovingSpeed * movement * Time.deltaTime, Space.World);

            //If the player presses right joystick, the classroom is re-placed around them.
            //This is the single most important control in an MR app.
            if (Inputs.RightJoystickButtonDown && myPlayer != null)
            {
                RecenterToSeat();
            }

            //Need Keyboard method of tilting up and down for debugging purposes, M tilts down, N tilts up
            if (Input.GetKey(KeyCode.M))
            {
                this.transform.Rotate(RotationSpeed, 0f, 0f, Space.Self);
            }
            if (Input.GetKey(KeyCode.N))
            {
                this.transform.Rotate(-RotationSpeed, 0f, 0f, Space.Self);
            }
        }



    }

    public void Setup(PlayerControls newPlayer)
    {
        myPlayer = newPlayer;
    }

    public void InitializePosition()
    {
        // RecenterToSeat re-aligns instead if this client is already aligned. That matters here
        // as well as on a button press: NetworkReconnectHandler shuts the client down and
        // restarts it on any dropped connection, which respawns the player object, re-runs
        // FindMySeatServerRpc and changes mySeat — so a two-second Relay hiccup would otherwise
        // silently throw a co-located student out of the shared frame with nothing in the logs.
        RecenterToSeat();
        recentered = true;

        // The classroom anchor goes down here and nowhere earlier. The world origin has no fixed
        // relationship to the teacher's real room until this first recenter has happened.
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
        {
            ClassroomAnchor.EnsureInstance().PlaceClassroomAnchorOnce();
        }
    }

    /// <summary>
    /// Move the rig so that the user's CURRENT real-world standing position maps onto
    /// their assigned seat in the shared classroom, facing the classroom origin.
    /// The shared virtual world never moves — only this client's rig does — so every
    /// networked value in the project stays in world space and needs no conversion.
    ///
    /// For an aligned player this becomes "re-align to the classroom anchor" rather than a
    /// no-op: the user pressed a button and needs to see something happen.
    /// </summary>
    public void RecenterToSeat()
    {
        if (IsAligned && ClassroomAnchor.Instance != null)
        {
            ClassroomAnchor.Instance.ReAlign();
            return;
        }

        if (myPlayer == null) return;

        Vector3 seat = myPlayer.GetMySeat();

        // Face the centre of the classroom.
        Vector3 lookDir = new Vector3(-seat.x, 0f, -seat.z);
        if (lookDir.sqrMagnitude < 0.0001f) lookDir = Vector3.forward;
        transform.rotation = Quaternion.LookRotation(lookDir.normalized, Vector3.up);

        if (head == null && Camera.main != null)
        {
            head = Camera.main.transform;
        }

        if (head == null)
        {
            // No head to anchor against — fall back to the old absolute placement.
            transform.position = new Vector3(seat.x, 0f, seat.z);
            return;
        }

        // Cancel out where the user's head currently is inside their real room,
        // so the seat lands under their actual feet. Rotation must be set first.
        Vector3 headLocal = transform.InverseTransformPoint(head.position);
        headLocal.y = 0f;
        transform.position = new Vector3(seat.x, 0f, seat.z) - transform.TransformVector(headLocal);
    }

    /// <summary>
    /// Colocation. Move the rig so that the classroom's shared spatial anchor lands back on the
    /// world origin — the pose seatControl's arcs are centred on and every drawing is authored
    /// against. Once two clients have done this against the same anchor their world spaces
    /// coincide, and every existing world-space NetworkVariable becomes physically correct.
    ///
    /// This is the same operation as RecenterToSeat with a different target pose, and it moves
    /// the rig for the same reason: drawn geometry is world coordinates baked into a mesh sitting
    /// on an identity transform (PipeRenderer.GenerateCylinder), with a MeshCollider generated
    /// from the same vertices. Moving the world instead would mean rebuilding every stroke mesh
    /// and every collider in the scene; moving the rig costs one SetPositionAndRotation.
    ///
    /// Expressed as the world-space move that would take the anchor to the origin, then applied
    /// to the rig. Done that way it is correct regardless of what sits between XRRig and the
    /// camera and regardless of where the rig happened to be beforehand, and it is idempotent —
    /// safe to re-run any number of times.
    /// </summary>
    public void AlignRigToAnchor(Transform anchor)
    {
        if (anchor == null) return;

        // Yaw only. Taking pitch or roll from the anchor would tip the whole classroom off the
        // real floor. Read the yaw off the flattened forward vector rather than eulerAngles.y,
        // which degenerates when an anchor comes back nearly vertical.
        Vector3 flatForward = anchor.forward;
        flatForward.y = 0f;
        if (flatForward.sqrMagnitude < 0.0001f)
        {
            flatForward = anchor.up;
            flatForward.y = 0f;
        }
        if (flatForward.sqrMagnitude < 0.0001f)
        {
            flatForward = Vector3.forward;
        }

        Quaternion deltaRot = Quaternion.Inverse(Quaternion.LookRotation(flatForward.normalized, Vector3.up));
        Vector3 deltaPos = -(deltaRot * anchor.position);

        Vector3 newPos = deltaRot * transform.position + deltaPos;

        // Take the anchor's height too, instead of trusting this headset's own floor. The anchor
        // is created at the teacher's floor (ClassroomAnchor.CreateSaveAndShareAsync places it at
        // Vector3.zero, after the teacher has been recentered), so world y = 0 is still the floor
        // — what changes is that it is now ONE floor, the teacher's, rather than each headset's
        // private estimate of its own. The floor tracking origin does put y = 0 on the real floor
        // on every headset, but only in that headset's own tracking space, and two headsets in one
        // room routinely disagree by a few centimetres: the Quest 3 derives floor height from the
        // depth sensor, the Quest 2 from whatever the user pointed a controller at during boundary
        // setup. That disagreement was going straight into every remote avatar, every remote
        // nametag and every remote stroke. The shared anchor is the only object in the system that
        // knows the real answer.
        //
        // This also subsumes the other reason the y used to be forced to zero — undoing height
        // accumulated by the joystick translate along RightHand.forward. anchor.position is a
        // world position, so it already reflects whatever y the rig has drifted to and the delta
        // cancels it.
        //
        // deltaRot is yaw-only, so it does not mix y with x/z: this is a pure vertical correction
        // and cannot introduce lean.
        float anchorAboveMyFloor = anchor.position.y - transform.position.y;
        if (Mathf.Abs(anchorAboveMyFloor) > MaxAnchorHeightDisagreement)
        {
            // Not a floor calibration difference — a re-localization jump or a badly mapped room.
            // Under per-frame alignment the right response is to leave the rig where it is rather
            // than to half-apply the correction: the previous frame's pose was good, and a
            // stale-by-one-frame classroom is invisible where a classroom snapping to the floor
            // and back is not.
            //
            // Sign flipped from the previous round, deliberately. That version fell back to y = 0
            // because it had one chance to produce a pose; with ClassroomAnchor.HoldAlignment
            // running every frame the previous frame's pose is strictly better than any fallback,
            // so declining to update wins.
            WarnHeightDisagreement(anchorAboveMyFloor);
            return;
        }

        transform.SetPositionAndRotation(newPos, deltaRot * transform.rotation);

        SetAligned(true);
        recentered = true;

        // The server needs to know so it stops handing this player a seat that a remote student
        // could otherwise be placed on top of.
        if (myPlayer != null) myPlayer.SetColocated(true);
    }

    private void WarnHeightDisagreement(float anchorAboveMyFloor)
    {
        if (Time.realtimeSinceStartup < nextHeightWarningAt) return;
        nextHeightWarningAt = Time.realtimeSinceStartup + HeightWarningIntervalSeconds;

        Debug.LogWarning("AlignRigToAnchor: the classroom anchor localized " +
                         anchorAboveMyFloor.ToString("F2") + " m from this headset's floor, which is " +
                         "past MaxAnchorHeightDisagreement. Holding the previous alignment. Re-run " +
                         "Space Setup on this headset if it keeps happening.");
    }

    /// <summary>
    /// Give up on colocation and go back to ordinary seated behaviour — locomotion, recentering
    /// and assigned seats all work again.
    /// </summary>
    public void ClearAlignment()
    {
        SetAligned(false);
        if (myPlayer != null) myPlayer.SetColocated(false);
    }

    private void SetAligned(bool aligned)
    {
        isAligned = aligned;

        if (LocalIsAligned == aligned) return;
        LocalIsAligned = aligned;

        if (LocalAlignmentChanged != null) LocalAlignmentChanged();
    }

}
