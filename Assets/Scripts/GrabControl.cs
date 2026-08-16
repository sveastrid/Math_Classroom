using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class GrabControl : MonoBehaviour
{
    public bool lineHit;
    public List<GameObject> lines = new List<GameObject>();

    public void OnTriggerEnter(Collider other)
    {
        if (other.gameObject.tag != "Line")
        {
            return;
        }

        GameObject drawing = FindDrawingRoot(other.transform);
        if (drawing == null)
        {
            return;
        }

        lines.Add(drawing);
        PruneDestroyed();
    }

    public void OnTriggerExit(Collider other)
    {
        if (other.gameObject.tag != "Line")
        {
            return;
        }

        GameObject drawing = FindDrawingRoot(other.transform);
        if (drawing == null)
        {
            return;
        }

        lines.Remove(drawing);
        PruneDestroyed();
    }

    public void LineDestroyed(GameObject deletedLine)
    {
        // RemoveAll, not Remove. A drawing is registered once per "Line"-tagged collider that
        // entered the trigger, and every one of those entries is the same root GameObject -- a
        // Plane has two coincident ones, a Spherical Axis four. Dropping only the first left the
        // rest pointing at a destroyed object with lineHit still true, and the next grip press
        // then threw a MissingReferenceException out of LineDrawer.Update() before it could get
        // back to "listening", which reads in the headset as the whole app freezing.
        lines.RemoveAll(l => l == deletedLine);
        PruneDestroyed();
    }

    /// <summary>
    /// Drops entries whose GameObject has been destroyed and re-derives lineHit from what is left.
    /// Unity never calls OnTriggerExit for a collider that was destroyed inside the trigger, so
    /// this is the only thing that ever cleans those up.
    /// </summary>
    public void PruneDestroyed()
    {
        lines.RemoveAll(l => l == null);
        lineHit = lines.Count > 0;
    }

    /// <summary>
    /// The direct child of "Drawings" (or of a grabber, for something already held) that owns this
    /// collider, or null if the collider is not part of a grabbable drawing at all. The null case
    /// is real, not defensive: "Network Plane" is tagged "Line" and carries MeshColliders, but it
    /// hangs off a container named "Network Drawings", so this walk used to run off the top of the
    /// hierarchy and dereference a null parent inside a physics callback.
    /// </summary>
    private static GameObject FindDrawingRoot(Transform hit)
    {
        Transform currentObject = hit;
        while (currentObject.parent != null)
        {
            string parentName = currentObject.parent.name;
            if (parentName == "Drawings" || parentName == "Right Grabber" || parentName == "Left Grabber")
            {
                return currentObject.gameObject;
            }
            currentObject = currentObject.parent;
        }
        return null;
    }
}
