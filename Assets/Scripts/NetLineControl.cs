using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.VisualScripting;
using UnityEngine;

public class NetLineControl : NetworkBehaviour
{
    public Transform myLocalLine;
    public Material[] materials;
    public int MaterialNumber;
    // Start is called before the first frame update
    void Start()
    {
        if (!IsOwner)
        {
            return;
        }

        GameObject manager = GameObject.Find("Scene Two Manager");
        LineDrawer drawer = manager != null ? manager.GetComponent<LineDrawer>() : null;
        if (drawer == null)
        {
            return;
        }

        // Skip destroyed heads rather than pairing against them, and give up quietly on an empty
        // queue. The B button can delete a local copy before its twin has spawned, and both a bare
        // Dequeue() on an empty queue and a .transform on a destroyed object throw from inside a
        // Netcode spawn callback -- which leaves this twin unpaired *and* every later one shifted.
        while (drawer.UnpairedLines.Count > 0)
        {
            GameObject candidate = drawer.UnpairedLines.Dequeue();
            if (candidate == null)
            {
                continue;
            }

            LineControl control = candidate.GetComponent<LineControl>();
            if (control == null)
            {
                continue;
            }

            myLocalLine = candidate.transform;
            control.pairedNetLineId = this.GetComponent<NetworkObject>().NetworkObjectId;
            return;
        }

        Debug.LogWarning("Networked drawing spawned with no local copy waiting to pair with it.");
    }

    // Update is called once per frame
    void Update()
    {

    }

    public void ChangeMaterial(int matNum)
    {
        MaterialNumber = matNum;
        UpdateMaterial();
    }

    public void UpdateMaterial()
    {
        this.GetComponent<Renderer>().material = materials[MaterialNumber];
    }

    public void SyncLinePoints(Vector3[] positions, float lineWidth)
    {
        SyncLinePointsServerRpc(positions, lineWidth);
    }

    [ServerRpc(RequireOwnership = false)]
    private void SyncLinePointsServerRpc(Vector3[] positions, float lineWidth)
    {
        PipeRenderer networkRenderer = this.GetComponent<PipeRenderer>();
        networkRenderer.positionCount = positions.Length;
        networkRenderer.startWidth = lineWidth;
        networkRenderer.SetPositions(positions);
        if (this.transform.parent != null)
        {
            this.transform.parent.gameObject.SetActive(true);
        }
        SyncLinePointsClientRpc(positions, lineWidth, this.GetComponent<NetworkObject>().NetworkObjectId);
    }

    [ClientRpc]
    private void SyncLinePointsClientRpc(Vector3[] positions, float lineWidth, ulong netId)
    {
        if (NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(netId, out NetworkObject networkLineObject))
        {
            PipeRenderer networkRenderer = networkLineObject.GetComponent<PipeRenderer>();
            networkRenderer.positionCount = positions.Length;
            networkRenderer.startWidth = lineWidth;
            networkRenderer.SetPositions(positions);
        }
    }

    public void SyncTransforms(Vector3 position, Quaternion rot, Vector3 scale)
    {
        SyncTransformsServerRpc(position, rot, scale);
    }

    [ServerRpc(RequireOwnership = false)]
    private void SyncTransformsServerRpc(Vector3 pos, Quaternion rot, Vector3 scale)
    {
        this.transform.position = pos;
        this.transform.rotation = rot;
        this.transform.localScale = scale;
        SyncTransformsClientRpc(pos, rot, scale);
    }

    [ClientRpc]
    private void SyncTransformsClientRpc(Vector3 pos, Quaternion rot, Vector3 scale)
    {
        this.transform.position = pos;
        this.transform.rotation = rot;
        this.transform.localScale = scale;
        if (IsOwner && this.transform.parent != null)
        {
            this.transform.parent.gameObject.SetActive(true);
        }
    }
}
