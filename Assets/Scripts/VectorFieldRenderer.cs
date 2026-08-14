using System;
using System.Collections.Generic;
using UnityEngine;

// A 3D vector field, drawn as one Arrow.prefab per lattice point, where the lattice is every
// `stride`-th integer measured from the ORIGIN -- multiples of 2 by default, so 125 arrows over the
// +-5 box rather than 1331.
//
// AXIS CONVENTION -- the same trap as FunctionRenderer. This class talks in MATH coordinates
// (x right, y forward, z UP) because that is what the user typed and what GraphAxisControl labels,
// and Unity is y-up. Every conversion goes through ToLocalPoint/ToLocalDirection below and nowhere
// else. FunctionRenderer.cs:123 does the same swap inline for the same reason.
public class VectorFieldRenderer : MonoBehaviour
{
    public GameObject arrowPrefab;

    // What the user typed, and the bounds. Public and serialized because the late-join replay
    // reads them off the component -- see NetworkLineDrawer.LateSyncLinePointsServerRpc.
    public string fx = "0";
    public string fy = "0";
    public string fz = "0";
    public int min = -5;
    public int max = 5;

    // Sample every `stride`-th integer, ANCHORED ON THE ORIGIN rather than on `min`. With stride 2
    // over the +-5 box that is {-4, -2, 0, 2, 4} per axis: 5^3 = 125 arrows, one on every second
    // grid line, one at the dead centre, none on the outer edge. Stepping up from `min` instead
    // would give {-5, -3, -1, 1, 3, 5} -- 216 arrows, all on odd coordinates, nothing at the origin.
    // Sample() is where that is enforced; vectorFieldUpdates2.md 12.9 is why it matters.
    //
    // Serialized so it shows in the Inspector, but SetField overwrites it on every path that gives a
    // field its geometry, and the Inspector value is NOT the source of truth. This component sits on
    // two separate prefab assets -- the local copy and the networked twin -- and two hand-edited
    // ints would drift. LineDrawer.FieldStride is the source; the RPCs carry it.
    public int stride = 2;

    // World metres per graph unit. SetAxesAutoScale(min, max, ..., 1.2f, 1.2f, 1.2f) makes this
    // 1.2 / (max - min) = 0.12 for the default box, and LineDrawer passes the same number, so the
    // arrows land exactly on the grid the axes drew.
    public float unitsPerGraphUnit = 0.12f;

    // Multiplies every arrow. 1 means "the average arrow is one LATTICE STEP long" -- stride graph
    // units, 0.24 m at the defaults -- because autoScale below normalises the mean magnitude to
    // stride first. This is the value the A + joystick gesture drives and the only thing about a
    // field that changes after it is drawn.
    public float lengthScale = 1f;

    // Sized for the old 1331-arrow lattice, where anything thicker turned the box into a thicket.
    // At 125 arrows there is room to go thicker if the arrows read as wires on device; the authored
    // Arrow.prefab proportion would be 0.024 for a 0.24 m arrow. Cheap to try, so try it.
    public float arrowRadius = 0.006f;

    // Same cutoff and the same NaN rule as FunctionRenderer.cs:25 and 109-113, for the same reason:
    // a user can and will type tan(x) and hand you infinities.
    private const float Cutoff = 10000f;

    // The design target is 125 (section 2), so this is pure backstop -- it exists so that
    // experimenting with the bounds or dropping to stride 1 cannot hang the headset. It leaves
    // plenty of room for both: stride 1 over +-5 is 1331, stride 2 over +-12 is 2197.
    private const int MaxArrows = 2200;

    private readonly List<ArrowControl> arrows = new List<ArrowControl>();
    private Vector3[] samplePoints;    // graph space
    private Vector3[] sampleVectors;   // graph space
    private float autoScale = 1f;

    /// <summary>
    /// Throws InvalidOperationException with a user-facing message, the same contract
    /// FunctionRenderer.GenerateGraph has. MenuControl puts e.Message straight in the error label.
    /// </summary>
    public void SetField(string newFx, string newFy, string newFz,
                         int newMin, int newMax, int newStride,
                         float newUnits, float newLengthScale)
    {
        // A blank box is zero, not an error. EvaluateFunction("") throws "Possible missing number
        // in your function", which would make Fz mandatory the day it appears.
        fx = string.IsNullOrEmpty(newFx) ? "0" : newFx;
        fy = string.IsNullOrEmpty(newFy) ? "0" : newFy;
        fz = string.IsNullOrEmpty(newFz) ? "0" : newFz;
        min = newMin;
        max = newMax;
        stride = newStride < 1 ? 1 : newStride;
        unitsPerGraphUnit = newUnits;
        lengthScale = newLengthScale;

        Sample();
        Build();
    }

    /// <summary>
    /// The A + joystick gesture, and the networked echo of it. No re-sampling and no
    /// instantiation: the arrows are already there and already pointing the right way.
    /// </summary>
    public void SetLengthScale(float newLengthScale)
    {
        lengthScale = newLengthScale;
        if (samplePoints != null) Build();
    }

    private void Sample()
    {
        if (max <= min) throw new InvalidOperationException("Invalid bounds");
        if (stride < 1) stride = 1;

        // The lowest multiple of `stride` at or above min. This one line is the difference between
        // 125 arrows on even coordinates and 216 on odd ones.
        //
        // CeilToInt on a FLOAT divide, never integer division: C# truncates toward zero, so
        // (-5 / 2) * 2 == -4 (right) but (3 / 2) * 2 == 2, which is below min (wrong). The bug only
        // shows for a positive min, and the only bounds this feature can produce today are +-5 --
        // so integer division would pass every test in section 13 and fail the first time somebody
        // adds a bounds row. Magnitudes here are single digits, so float precision is not a concern.
        int first = Mathf.CeilToInt(min / (float)stride) * stride;
        int n = first > max ? 0 : (max - first) / stride + 1;
        if (n == 0)
        {
            throw new InvalidOperationException("No lattice points in that range");
        }

        long total = (long)n * n * n;
        if (total > MaxArrows)
        {
            throw new InvalidOperationException("That is " + total + " arrows. Use a smaller range.");
        }

        // Validate all three expressions once, up front, so a typo produces one clear message
        // instead of the first of 125 identical ones. Parse errors do not depend on the sample
        // point, so one probe at the origin catches every one of them -- including a `z` typed into
        // a build where section 5 was skipped.
        Probe("Fx", fx);
        Probe("Fy", fy);
        Probe("Fz", fz);

        samplePoints = new Vector3[total];
        sampleVectors = new Vector3[total];

        int i = 0;
        double magnitudeSum = 0.0;
        for (int gx = first; gx <= max; gx += stride)
        {
            for (int gy = first; gy <= max; gy += stride)
            {
                for (int gz = first; gz <= max; gz += stride)
                {
                    Vector3 v = new Vector3(
                        Clean(FunctionEvaluator.EvaluateFunction(fx, gx, gy, gz)),
                        Clean(FunctionEvaluator.EvaluateFunction(fy, gx, gy, gz)),
                        Clean(FunctionEvaluator.EvaluateFunction(fz, gx, gy, gz)));

                    samplePoints[i] = new Vector3(gx, gy, gz);
                    sampleVectors[i] = v;
                    magnitudeSum += v.magnitude;
                    i++;
                }
            }
        }

        // "Automatically scaled so that the average length of the arrows is 1 unit" -- one LATTICE
        // STEP, hence stride rather than 1f (section 2). Tying the target to stride keeps the look
        // identical at any density: the mean arrow always just reaches its neighbour. Change stride
        // to 1 and the arrows halve to match; nothing else needs touching.
        //
        // Computed here rather than sent over the wire: every client re-derives it from the same
        // strings, bounds and stride, so it is one less thing that can disagree between two
        // headsets. That reasoning is exactly why stride has to be on the wire -- a client sampling
        // a different lattice computes a different mean and draws different-length arrows from the
        // same field. See 12.9.
        float mean = (float)(magnitudeSum / i);
        autoScale = mean > 1e-6f ? stride / mean : 1f;
    }

    private void Build()
    {
        EnsureArrowCount(samplePoints.Length);

        for (int i = 0; i < samplePoints.Length; i++)
        {
            Vector3 v = sampleVectors[i];
            float lengthInGraphUnits = v.magnitude * autoScale * lengthScale;

            arrows[i].transform.localPosition = ToLocalPoint(samplePoints[i]);
            arrows[i].SetVector(ToLocalDirection(v),
                                lengthInGraphUnits * unitsPerGraphUnit,
                                arrowRadius);
        }

        for (int i = samplePoints.Length; i < arrows.Count; i++)
        {
            if (arrows[i].gameObject.activeSelf) arrows[i].gameObject.SetActive(false);
        }
    }

    private void EnsureArrowCount(int wanted)
    {
        // Pool rather than destroy-and-respawn: SetLengthScale runs every frame of the joystick
        // gesture, and instantiating 125 prefabs per frame is still not a thing.
        while (arrows.Count < wanted)
        {
            GameObject go = Instantiate(arrowPrefab, transform);
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;   // ArrowControl assumes the root is unscaled
            ArrowControl arrow = go.GetComponent<ArrowControl>();
            if (arrow == null)
            {
                // Prefab wiring, not user input -- but this message reaches the menu's error label
                // rather than a NullReferenceException 125 frames deep, so say what is wrong.
                Destroy(go);
                throw new InvalidOperationException("The arrow prefab has no ArrowControl on it.");
            }
            arrows.Add(arrow);
        }
    }

    // Math (x, y, z) -> Unity local. The shift matches GraphAxisControl.cs:273 and is (0,0,0) for
    // the symmetric bounds this feature uses today; it is here so that the day the vector page
    // grows a bounds row, the field does not silently drift off its own axes.
    //
    // Note that this centre and Sample()'s lattice anchor are two different things: the box is
    // centred on (max+min)/2, the lattice is anchored on the origin. They coincide for +-5 and only
    // because it is symmetric. Under asymmetric bounds the arrows would sit off-centre in the box --
    // which is correct (they are at whole multiples of stride) and will still look like a bug. 12.5.
    private Vector3 ToLocalPoint(Vector3 g)
    {
        float c = 0.5f * (max + min);
        return new Vector3(g.x - c, g.z - c, g.y - c) * unitsPerGraphUnit;
    }

    // Direction only -- no unitsPerGraphUnit here, the length is applied separately by SetVector.
    // A pure axis swap preserves magnitude, which is why the auto scale can be computed in graph
    // space and applied in world space without a correction.
    private static Vector3 ToLocalDirection(Vector3 v)
    {
        return new Vector3(v.x, v.z, v.y);
    }

    private static float Clean(float value)
    {
        if (float.IsNaN(value) || Mathf.Abs(value) > Cutoff) return 0f;
        return value;
    }

    // Says WHICH box is wrong. With one equation the graph page could get away with a bare message;
    // with three it cannot.
    private static void Probe(string label, string expression)
    {
        try
        {
            FunctionEvaluator.EvaluateFunction(expression, 0f, 0f, 0f);
        }
        catch (InvalidOperationException e)
        {
            throw new InvalidOperationException(label + ": " + e.Message);
        }
    }
}
