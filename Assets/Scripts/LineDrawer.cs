using System;
using System.Collections;
using System.Collections.Generic;
using System.Xml.Schema;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UIElements;

public class LineDrawer : MonoBehaviour
{
    public InputReader inputs;
    public GameObject Line;
    public Transform RightDot;
    public Transform LeftDot;
    public Transform Drawings;
    public Transform rh;
    public Transform lh;
    public Transform Middle;
    public NetworkLineDrawer netLineDraw;
    public Queue<GameObject> UnpairedLines = new Queue<GameObject>();
    public ulong currentLineNetId;
    public ulong myNetworkDrawingsObjectId;
    public GameObject myNetworkDrawings;
    public float minPointDistance = .1f;
    public int colorNumber = 4;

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

    public GameObject graph;
    public GameObject graphAxes;
    public GameObject sphericalAxes;
    public GameObject vectorField;
    public bool drawStraight = false;
    public GrabControl rightGrabber;
    public GrabControl leftGrabber;
    public string currentAction = "listening";
    public GameObject plane;

    // Bounds for the two-handed resize, in multiples of the drawing's authored size.
    public float MinDrawingScale = 0.05f;
    public float MaxDrawingScale = 5f;

    // Bounds for the A + joystick gesture, in the same spirit as MinDrawingScale/MaxDrawingScale:
    // a real room has walls, and there is no reset control.
    public float MinVectorScale = 0.05f;
    public float MaxVectorScale = 20f;
    public float VectorScaleSpeed = 1f;

    private PipeRenderer rightDrawLine;
    private PipeRenderer leftDrawLine;
    private List<Vector3> rightLinePoints;
    private List<Vector3> leftLinePoints;
    public float lineWidth = 0.02f;
    private float originalDistance;

    

    // Start is called before the first frame update
    void Start()
    {
        rightLinePoints = new List<Vector3>();
        leftLinePoints = new List<Vector3>();

        if (head == null && Camera.main != null)
        {
            head = Camera.main.transform;
        }
    }

    // Update is called once per frame
    void Update()
    {
        if (currentAction == "listening")
        {
            if (inputs.RightMainTriggerDown)
            {
                currentAction = "drawingRH";
            }
            else if (inputs.LeftMainTriggerDown)
            {
                currentAction = "drawingLH";
            }
            else if (inputs.ButtonBDown)
            {
                currentAction = "deletingLines";
            }
            // Before the plain-joystick test, which is the whole mechanism: holding A claims the
            // left stick for vector-field scaling and leaves line width working without it.
            else if (inputs.ButtonA && inputs.leftJoystick[1] != 0)
            {
                currentAction = "scalingVectorField";
            }
            else if (inputs.leftJoystick[1] != 0)
            {
                currentAction = "changingLineWidth";
            }
            else if (inputs.RightGripDown && rightGrabber.lineHit)
            {
                currentAction = "grabbingRH";
            }
            else if (inputs.LeftGripDown && leftGrabber.lineHit)
            {
                currentAction = "grabbingLH";
            }
            else if ((inputs.LeftGripDown && inputs.RightGrip) || (inputs.RightGripDown && inputs.LeftGrip))
            {
                currentAction = "resizingDrawings";
            }
        }

        if (currentAction == "drawingRH")
        {
            if (inputs.RightMainTriggerDown)
            {
                rightLinePoints.Clear();
                rightLinePoints.Add(RightDot.position);
                makeNewLine(RightDot.position, true);
                rightDrawLine.autoCreateCollider = false;
                rightDrawLine.startWidth = lineWidth;
                rightDrawLine.positionCount = 1;
                rightDrawLine.SetPositions(rightLinePoints.ToArray());
            }
            else if (inputs.RightMainTrigger)
            {
                if (Vector3.Distance(rightLinePoints[rightLinePoints.Count - 1], RightDot.position) > minPointDistance)
                {
                    rightLinePoints.Add(RightDot.position);

                    if (drawStraight && rightLinePoints.Count > 2)
                    {
                        rightLinePoints.RemoveAt(rightLinePoints.Count - 2);
                    }

                    rightDrawLine.positionCount = rightLinePoints.Count;
                    rightDrawLine.SetPositions(rightLinePoints.ToArray());
                }
            }
            else if (inputs.RightMainTriggerUp)
            {
                rightDrawLine.SyncCollisionMesh();
                Drawings.GetChild(Drawings.childCount - 1).transform.position = new Vector3(0, 0, 0);
                Vector3[] positions = new Vector3[rightLinePoints.Count];
                rightDrawLine.GetPositions(ref positions);
                netLineDraw.CreateNetworkLine(myNetworkDrawingsObjectId, colorNumber, positions, rightDrawLine.startWidth);
                currentAction = "listening";
            }
        }

        else if (currentAction == "drawingLH")
        {
            if (inputs.LeftMainTriggerDown)
            {
                leftLinePoints.Clear();
                leftLinePoints.Add(LeftDot.position);
                makeNewLine(LeftDot.position, false);
                leftDrawLine.autoCreateCollider = false;
                leftDrawLine.startWidth = lineWidth;
                leftDrawLine.positionCount = 1;
                leftDrawLine.SetPositions(leftLinePoints.ToArray());
            }
            else if (inputs.LeftMainTrigger)
            {
                if (Vector3.Distance(leftLinePoints[leftLinePoints.Count - 1], LeftDot.position) > minPointDistance)
                {
                    leftLinePoints.Add(LeftDot.position);

                    if (drawStraight && leftLinePoints.Count > 2)
                    {
                        leftLinePoints.RemoveAt(leftLinePoints.Count - 2);
                    }

                    leftDrawLine.positionCount = leftLinePoints.Count;
                    leftDrawLine.SetPositions(leftLinePoints.ToArray());
                }
            }
            else if (inputs.LeftMainTriggerUp)
            {
                leftDrawLine.SyncCollisionMesh();
                Drawings.GetChild(Drawings.childCount - 1).transform.position = new Vector3(0, 0, 0);
                Vector3[] positions = new Vector3[leftLinePoints.Count];
                leftDrawLine.GetPositions(ref positions);
                netLineDraw.CreateNetworkLine(myNetworkDrawingsObjectId, colorNumber, positions, leftDrawLine.startWidth);
                currentAction = "listening";
            }
        }
        else if (currentAction == "deletingLines")
        {
            if (inputs.ButtonBDown && Drawings.childCount > 0)
            {
                GameObject lastLine = Drawings.GetChild(Drawings.childCount - 1).gameObject;
                LineControl control = lastLine.GetComponent<LineControl>();
                ulong netId = control != null ? control.pairedNetLineId : 0;

                if (netId != 0)
                {
                    netLineDraw.RemoveNetworkLine(netId);
                }
                else
                {
                    // 0 is the default, so this drawing's twin was never stamped by
                    // NetLineControl.Start(). RemoveNetworkLine resolves nothing and says nothing,
                    // leaving a copy on every other client that nobody can ever delete.
                    Debug.LogWarning("Deleted an unpaired drawing - its networked copy may be orphaned.");
                }

                // Before the Destroy. The pairing queue is positional, so a destroyed object left
                // sitting in it shifts every later local/network pairing by one, permanently.
                ForgetUnpairedLine(lastLine);
                Destroy(lastLine);
            }
            currentAction = "listening";
        }
        else if (currentAction == "changingLineWidth")
        {
            if (lineWidth < .2 && inputs.leftJoystick[1] > 0)
            {
                lineWidth += inputs.leftJoystick[1] * .003f;
            }
            else if (lineWidth > .005 && inputs.leftJoystick[1] < 0)
            {
                lineWidth += inputs.leftJoystick[1] * .003f;
            }
            else if (inputs.leftJoystick[1] == 0)
            {
                currentAction = "listening";
            }
        }
        else if (currentAction == "scalingVectorField")
        {
            if (!inputs.ButtonA || inputs.leftJoystick[1] == 0)
            {
                currentAction = "listening";
            }
            else
            {
                // Multiplicative, so a push feels the same whether the arrows are currently tiny or
                // huge -- the same reason the two-handed resize works on a ratio rather than a
                // delta. At VectorScaleSpeed 1 a full deflection is about e per second.
                ScaleVectorFields(1f + inputs.leftJoystick[1] * VectorScaleSpeed * Time.deltaTime);
            }
        }
        else if (currentAction == "grabbingRH")
        {
            if (inputs.RightGripDown && rightGrabber.lineHit)
            {
                myNetworkDrawings.SetActive(false);
                GrabHeld(rightGrabber);
            }

            // Deliberately not gated on lineHit any more. A drawing destroyed while it is held
            // clears lineHit, and that used to strand currentAction in "grabbingRH" for the rest
            // of the session -- which is indistinguishable from a freeze, because drawing, the
            // menus, the B button and re-align are all gated on "listening".
            if (inputs.RightGripUp)
            {
                ReleaseHeld(rightGrabber);
                currentAction = "listening";
            }
        }
        else if (currentAction == "grabbingLH")
        {
            if (inputs.LeftGripDown && leftGrabber.lineHit)
            {
                myNetworkDrawings.SetActive(false);
                GrabHeld(leftGrabber);
            }
            if (inputs.LeftGripUp)
            {
                ReleaseHeld(leftGrabber);
                currentAction = "listening";
            }
        }
        else if (currentAction == "resizingDrawings")
        {
            //first frame both grips are held
            if ((inputs.LeftGripDown && inputs.RightGrip) || (inputs.LeftGrip && inputs.RightGripDown))
            {
                Drawings.SetParent(Middle);
                originalDistance = (rh.position - lh.position).magnitude;
                myNetworkDrawings.SetActive(false);
            }
            //While both grips are being held
            if (inputs.LeftGrip && inputs.RightGrip)
            {
                //scaling
                if (originalDistance > 0)
                {
                    float scaleChange = (((rh.position - lh.position).magnitude) / originalDistance);

                    // MR clamp: a real room has walls. Unbounded two-handed scaling either
                    // pushes drawings out through them or shrinks them to a speck, and there
                    // is no "reset scale" control to get back from either.
                    float current = Middle.localScale.x;
                    if (current > 0f)
                    {
                        float target = Mathf.Clamp(current * scaleChange, MinDrawingScale, MaxDrawingScale);
                        scaleChange = target / current;
                    }

                    Middle.localScale = Middle.localScale * scaleChange;
                    originalDistance = (rh.position - lh.position).magnitude;
                }
            }
            else if (inputs.LeftGripUp || inputs.RightGripUp)
            {
                Drawings.SetParent(null);
                ulong[] networkLineIds = new ulong[Drawings.childCount];
                Vector3[] positions = new Vector3[Drawings.childCount];
                Quaternion[] rotations = new Quaternion[Drawings.childCount];
                Vector3[] scales = new Vector3[Drawings.childCount];

                for (int i = 0; i < Drawings.childCount; i++)
                {
                    networkLineIds[i] = Drawings.GetChild(i).GetComponent<LineControl>().pairedNetLineId;
                    positions[i] = Drawings.GetChild(i).position;
                    rotations[i] = Drawings.GetChild(i).rotation;
                    scales[i] = Drawings.GetChild(i).localScale;
                }

                netLineDraw.MoveNetworkDrawingsObject(myNetworkDrawingsObjectId, Drawings.position, Drawings.rotation, Drawings.localScale);
                netLineDraw.MoveNetworkLines(networkLineIds, positions, rotations, scales);
                currentAction = "listening";
            }
        }
    }

    /// <summary>
    /// Parents everything the grabber is touching onto the controller. Destroyed entries are swept
    /// first: a drawing can be deleted while it is still inside the trigger, and Unity does not
    /// fire OnTriggerExit for it.
    /// </summary>
    private void GrabHeld(GrabControl grabber)
    {
        grabber.PruneDestroyed();
        for (int i = 0; i < grabber.lines.Count; i++)
        {
            grabber.lines[i].transform.SetParent(grabber.transform);
        }
    }

    /// <summary>
    /// Hands everything the grabber is holding back to Drawings and pushes the new poses out.
    /// Must never throw: it is the only route back to "listening" from a grab.
    /// </summary>
    private void ReleaseHeld(GrabControl grabber)
    {
        grabber.PruneDestroyed();
        int count = grabber.lines.Count;

        ulong[] networkLineIds = new ulong[count];
        Vector3[] positions = new Vector3[count];
        Quaternion[] rotations = new Quaternion[count];
        Vector3[] scales = new Vector3[count];
        bool anyPaired = false;

        for (int i = 0; i < count; i++)
        {
            Transform line = grabber.lines[i].transform;
            line.SetParent(Drawings);

            LineControl control = grabber.lines[i].GetComponent<LineControl>();
            networkLineIds[i] = control != null ? control.pairedNetLineId : 0;
            anyPaired |= networkLineIds[i] != 0;

            positions[i] = line.position;
            rotations[i] = line.rotation;
            scales[i] = line.localScale;
        }

        if (count > 0)
        {
            netLineDraw.MoveNetworkLines(networkLineIds, positions, rotations, scales);
        }

        // The container was hidden on grip down and is normally re-shown when the server echoes a
        // transform back through NetLineControl.SyncTransformsClientRpc. With nothing paired left
        // to echo -- everything we were holding got deleted -- that never arrives, and the user's
        // own drawings would stay invisible to them for the rest of the session.
        if (!anyPaired && myNetworkDrawings != null)
        {
            myNetworkDrawings.SetActive(true);
        }
    }

    /// <summary>
    /// Drops one object out of the UnpairedLines queue, and any already-destroyed entries with it.
    /// Queue has no removal, so this rebuilds it; it is normally empty or one deep, because a twin
    /// spawns within a frame or two of its local copy.
    /// </summary>
    private void ForgetUnpairedLine(GameObject line)
    {
        int count = UnpairedLines.Count;
        for (int i = 0; i < count; i++)
        {
            GameObject queued = UnpairedLines.Dequeue();
            if (queued != null && queued != line)
            {
                UnpairedLines.Enqueue(queued);
            }
        }
    }

    private void makeNewLine(Vector3 startPos, bool rightHand)
    {
        GameObject NewLine = Instantiate(Line, startPos - Drawings.position, Quaternion.identity);
        NewLine.GetComponent<LineControl>().ChangeMaterial(colorNumber);
        NewLine.transform.SetParent(Drawings);
        NewLine.transform.position = Vector3.zero;
        if (rightHand)
        {
            rightDrawLine = NewLine.GetComponent<PipeRenderer>();
        }
        else
        {
            leftDrawLine = NewLine.GetComponent<PipeRenderer>();
        }
        
        UnpairedLines.Enqueue(NewLine);
    }

    public void Setup(ulong newNetDrawControlId, GameObject newMyNetworkDrawings)
    {
        myNetworkDrawingsObjectId = newNetDrawControlId;
        myNetworkDrawings = newMyNetworkDrawings;
    }

    public void ClearLineLists()
    {
        UnpairedLines.Clear();
    }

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
    /// reason (CameraController2.AlignRigToAnchor): a vector that is straight up or straight down
    /// has no yaw to read.
    /// </summary>
    private Vector3 SpawnCenter()
    {
        // Degrades to the old behaviour -- objects at the rig -- rather than throwing inside a
        // menu callback, where an exception leaves the menu open and the drawing half-made.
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

    public void DrawFunction(string function, int xmin, int xmax, int ymin, int ymax,  float xIncrement, float yIncrement, float zIncrement, bool zScale, bool bigScale)
    {
        Vector3 center = SpawnCenter();
        GameObject NewGraph = Instantiate(graph, Vector3.zero, Quaternion.identity);
        NewGraph.transform.SetParent(Drawings);
        try
        {
            if (zScale)
            {
                NewGraph.GetComponent<FunctionRenderer>().bigBox = bigScale;
                NewGraph.GetComponent<FunctionRenderer>().SetFunction(function, xmin, xmax, ymin, ymax, zScale, zIncrement);
            }
            else
            {
                NewGraph.GetComponent<FunctionRenderer>().bigBox = bigScale;
                NewGraph.GetComponent<FunctionRenderer>().SetFunction(function, xmin, xmax, ymin, ymax, zScale, xIncrement, yIncrement, zIncrement);
            }
        }
        catch (InvalidOperationException e)
        {
            Destroy(NewGraph);
            throw e;
        }
        UnpairedLines.Enqueue(NewGraph);
        NewGraph.transform.position += center;
        netLineDraw.CreateNetworkGraph(myNetworkDrawingsObjectId, function, center, xmin, xmax, ymin, ymax, NewGraph.GetComponent<FunctionRenderer>().zmin, NewGraph.GetComponent<FunctionRenderer>().zmax, xIncrement, yIncrement, zIncrement, zScale, bigScale);

        DrawLocalGraphAxes(xmin, xmax, ymin, ymax, NewGraph.GetComponent<FunctionRenderer>().zmin, NewGraph.GetComponent<FunctionRenderer>().zmax, zScale, zIncrement, xIncrement, yIncrement, NewGraph.transform, bigScale);
    }

    // Sizes must match the axes DrawLocalGraphAxes drops below: SetAxesAutoScale(-5, 5, ..., 1.2f)
    // gives 1.2 / 10 = 0.12 world metres per graph unit. If you ever change one, change both, or the
    // arrows come off the grid.
    private const int FieldMin = -5;
    private const int FieldMax = 5;
    private const float FieldUnitsPerGraphUnit = .12f;

    // Plot at multiples of 2 only: {-4, -2, 0, 2, 4} per axis, 5^3 = 125 arrows. This is the source
    // of truth for the lattice -- it is passed to SetField and it goes over the wire, so the
    // serialized `stride` on either prefab never decides anything. NOT a performance dial; changing
    // it changes what everyone in the room sees.
    private const int FieldStride = 2;

    public void DrawVectorField(string fx, string fy, string fz)
    {
        Vector3 center = SpawnCenter();
        GameObject NewField = Instantiate(vectorField, Vector3.zero, Quaternion.identity);
        NewField.transform.SetParent(Drawings);
        try
        {
            NewField.GetComponent<VectorFieldRenderer>()
                    .SetField(fx, fy, fz, FieldMin, FieldMax, FieldStride, FieldUnitsPerGraphUnit, 1f);
        }
        catch (InvalidOperationException e)
        {
            // Destroy and rethrow before anything is enqueued or sent. MenuControl catches this and
            // puts the message in the error label; the wire only ever carries validated expressions.
            Destroy(NewField);
            throw e;
        }
        UnpairedLines.Enqueue(NewField);
        NewField.transform.position += center;

        // The lattice travels with the field. A twin that sampled a different stride would draw a
        // different number of arrows AND, through the auto scale, a different length for every one
        // of them -- see vectorFieldUpdates2.md 12.9.
        netLineDraw.CreateNetworkVectorField(myNetworkDrawingsObjectId, fx, fy, fz, center,
                                             FieldMin, FieldMax, FieldStride, FieldUnitsPerGraphUnit);

        // Reused verbatim. scaleZ true + bigScale false resolves to
        // SetAxesAutoScale(-5, 5, -5, 5, -5, 5, 1.2f, 1.2f, 1.2f) -- the same box Draw Grid makes --
        // and parenting to the field is what makes RemoveNetworkLine and Delete All take both away.
        //
        // The order of the last three statements is the pairing contract: NetLineControl.Start()
        // dequeues UnpairedLines on the owner in network spawn order, so the local enqueue order has
        // to match -- field, then axes, with nothing in between. DrawFunction depends on the same
        // thing.
        DrawLocalGraphAxes(FieldMin, FieldMax, FieldMin, FieldMax, FieldMin, FieldMax, true,
                           FieldUnitsPerGraphUnit, FieldUnitsPerGraphUnit, FieldUnitsPerGraphUnit,
                           NewField.transform, false);
    }

    // Every vector field under the local Drawings tree, not a selected one: there is no selection
    // mechanism in this project, and Delete All already means "everything I own".
    public void ScaleVectorFields(float factor)
    {
        for (int i = 0; i < Drawings.childCount; i++)
        {
            VectorFieldRenderer field = Drawings.GetChild(i).GetComponent<VectorFieldRenderer>();
            if (field == null) continue;

            float target = Mathf.Clamp(field.lengthScale * factor, MinVectorScale, MaxVectorScale);
            field.SetLengthScale(target);

            // Local copy first, networked twin second -- the dual-copy rule. pairedNetLineId is
            // stamped by NetLineControl.Start(); MoveNetworkLines resolves the twin the same way.
            netLineDraw.SetVectorFieldScale(
                Drawings.GetChild(i).GetComponent<LineControl>().pairedNetLineId, target);
        }
    }

    public void DrawLocalGraphAxes(float x1, float x2, float y1, float y2, float z1, float z2, bool scaleZ, float zIncrement, float xIncrement, float yIncrement, Transform parent, bool bigScale)
    {
        GameObject NewAxes = Instantiate(graphAxes, Vector3.zero, Quaternion.identity);
        NewAxes.transform.SetParent(parent);
        UnpairedLines.Enqueue(NewAxes);
        if (scaleZ)
        {
            if (bigScale)
            {
                NewAxes.GetComponent<GraphAxisControl>().SetAxesAutoScale(x1, x2, y1, y2, z1, z2, 3, 3, 1.25f);
            }
            else
            {
                NewAxes.GetComponent<GraphAxisControl>().SetAxesAutoScale(x1, x2, y1, y2, z1, z2, 1.2f, 1.2f, 1.2f);
            }
        }
        else
        {
            NewAxes.GetComponent<GraphAxisControl>().SetAxes(x1, x2, y1, y2, z1, z2, xIncrement, yIncrement, zIncrement);
        }
        
        // The axes sit exactly on their parent, which DrawFunction and DrawVectorField have both
        // already moved to the spawn centre. Read it back off the parent rather than calling
        // SpawnCenter() a second time: two calls in the same frame agree only by luck.
        NewAxes.transform.position = parent.position;
    }

    public void DrawGraphAxes()
    {
        Vector3 center = SpawnCenter();
        GameObject NewAxes = Instantiate(graphAxes, Vector3.zero, Quaternion.identity);
        NewAxes.transform.SetParent(Drawings);
        UnpairedLines.Enqueue(NewAxes);
        NewAxes.GetComponent<GraphAxisControl>().SetAxesAutoScale(-5,5,-5,5,-5,5, 1.2f, 1.2f, 1.2f);
        NewAxes.transform.position += center;

        netLineDraw.CreateNetworkGraphAxes(myNetworkDrawingsObjectId, center, -5,5,-5,5,-5,5);
    }

    public void DrawSpherical()
    {
        Vector3 center = SpawnCenter();
        GameObject NewSphericalAxes = Instantiate(sphericalAxes, Vector3.zero, Quaternion.identity);
        NewSphericalAxes.transform.SetParent(Drawings);
        UnpairedLines.Enqueue(NewSphericalAxes);
        NewSphericalAxes.GetComponent<SphericalAxisControl>().SetAxes();
        NewSphericalAxes.transform.position += center;

        netLineDraw.CreateNetworkSphericalAxes(myNetworkDrawingsObjectId, center);
    }

    public void DeleteAllLinesOwned()
    {
        netLineDraw.DeleteAllLines(myNetworkDrawingsObjectId);
        for (int i = 0; i < Drawings.childCount; i++)
        {
            Transform line = Drawings.GetChild(i).transform;
            Destroy(line.gameObject);
        }
        UnpairedLines.Clear();
    }

    public void MakePlane()
    {
        Vector3 center = SpawnCenter();
        GameObject NewPlane = Instantiate(plane, Vector3.zero, Quaternion.identity);
        NewPlane.transform.SetParent(Drawings);
        UnpairedLines.Enqueue(NewPlane);
        NewPlane.transform.position += center;

        netLineDraw.MakeNetworkPlane(myNetworkDrawingsObjectId,center);
    }
}

