using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class LineControl : MonoBehaviour
{
    public ulong pairedNetLineId;
    public Material[] materials;
    public int materialNumber=4;
    public GrabControl leftGrabber;
    public GrabControl rightGrabber;

    private void Awake()
    {
        if (materials.Length>0)
        {
            // materialNumber defaults to 4, so a shorter array used to throw here.
            this.GetComponent<Renderer>().material = materials[Mathf.Clamp(materialNumber, 0, materials.Length - 1)];
        }

        GameObject left = GameObject.Find("Left Grabber");
        GameObject right = GameObject.Find("Right Grabber");
        leftGrabber = left != null ? left.GetComponent<GrabControl>() : null;
        rightGrabber = right != null ? right.GetComponent<GrabControl>() : null;
    }
    public void ChangeMaterial(int matNum)
    {
        materialNumber = matNum;
        this.GetComponent<Renderer>().material = materials[matNum];
    }

    private void OnDestroy()
    {
        // Null-checked because this also runs on scene unload and on quit, where the grabbers may
        // already be gone. Unguarded, the throw on the left grabber aborted the method and the
        // right grabber was never cleaned up at all.
        if (leftGrabber != null)
        {
            leftGrabber.LineDestroyed(this.gameObject);
        }
        if (rightGrabber != null)
        {
            rightGrabber.LineDestroyed(this.gameObject);
        }
    }
}
