using UnityEngine;

// One arrow of a vector field. Everything here is in the arrow's own local frame, in which the
// arrow points along +Y.
//
// Length and direction are applied to the SHAFT and to the ROOT ROTATION only. The tip is a rigid
// child that gets slid up to the end of the shaft and is never scaled and never rotated, so the
// head keeps the size and the orientation it was authored with no matter how long the arrow is or
// which way it points. That is the whole job of this class.
public class ArrowControl : MonoBehaviour
{
    public Transform shaft;
    public Transform tip;

    // Where the two head cylinders meet, in arrow-local Y, measured off Arrow.prefab with Tip at
    // localPosition zero: Cylinder (1) sits at y 0.08 with half length 0.03 tilted 36.44 degrees
    // off +Y, so its far end is 0.08 + 0.03*cos(36.44) = 0.1041.
    // RE-MEASURE THIS if you re-author the head (see vectorFieldUpdates2.md 3.2 step 4).
    public float authoredHeadApex = 0.1041f;

    // Below this the head is longer than the whole arrow and the thing reads as a blob with no
    // shaft. Hiding is also the cheap answer at a singularity, where a field hands you thousands of
    // near-zero samples. This is inherent to "the tip never changes size" -- if too much of your
    // field disappears, author a SMALLER head, do not scale it.
    public float minVisibleLength = 0.05f;

    /// <param name="direction">Unit-ish vector in the PARENT's local space.</param>
    /// <param name="length">Tail-to-apex length, in the parent's local units.</param>
    /// <param name="radius">Shaft radius scale. Does not touch the head, by design.</param>
    public void SetVector(Vector3 direction, float length, float radius)
    {
        if (length < minVisibleLength || direction.sqrMagnitude < 1e-12f)
        {
            if (gameObject.activeSelf) gameObject.SetActive(false);
            return;
        }
        if (!gameObject.activeSelf) gameObject.SetActive(true);

        Vector3 dir = direction.normalized;

        // LookRotation, not FromToRotation. FromToRotation picks an arbitrary roll, and this head
        // is FLAT -- both cylinders lie in the arrow's local XY plane -- so the roll decides
        // whether the arrowhead reads as a chevron or as a hairline. Composing with Euler(90,0,0)
        // maps local +Y onto dir (Euler(90,0,0) takes +Y to +Z, LookRotation takes +Z to dir).
        //
        // The reference vector then picks the roll, and it has to be the HORIZONTAL normal of the
        // vertical plane through the arrow, not Vector3.up. LookRotation's right is
        // Cross(reference, dir) and that is where the head's local X lands, so passing up would put
        // the head's plane HORIZONTAL -- edge-on to anybody standing and looking at it, which is
        // the one orientation worth avoiding. Crossing up with dir instead lands the head's plane
        // in the vertical plane that contains the arrow.
        Vector3 reference = Vector3.Cross(Vector3.up, dir);
        if (reference.sqrMagnitude < 1e-6f)
        {
            // Straight up or straight down: every vertical plane contains the arrow, so any
            // horizontal reference will do.
            reference = Vector3.Cross(Vector3.forward, dir);
        }
        transform.localRotation = Quaternion.LookRotation(dir, reference) * Quaternion.Euler(90f, 0f, 0f);

        // Unity's built-in cylinder is 2 units tall and centred on its origin, so localScale.y is a
        // HALF length. Setting it to length/2 and pushing the shaft up by the same amount puts the
        // tail on the root origin -- which is the lattice point -- instead of half a shaft below it.
        float half = 0.5f * length;
        shaft.localScale = new Vector3(radius, half, radius);
        shaft.localPosition = new Vector3(0f, half, 0f);

        // The only thing written on the tip. Its apex sits authoredHeadApex above its pivot, so
        // this lands the apex at exactly `length`.
        tip.localPosition = new Vector3(0f, length - authoredHeadApex, 0f);
    }
}
