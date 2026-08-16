using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

public class NetworkLineDrawer : NetworkBehaviour
{
    public GameObject NetworkLinePrefab;
    public GameObject NetworkDrawings;
    public GameObject NetworkGraphPrefab;
    public GameObject NetworkGraphAxesPrefab;
    public GameObject NetworkPlane;
    public GameObject NetworkSphericalAxesPrefab;
    public GameObject NetworkVectorFieldPrefab;

    public override void OnNetworkSpawn()
    {
        SpawnDrawingsObjectServerRpc();
        base.OnNetworkSpawn();
        LateSyncLinePointsServerRpc();
        GameObject.Find("Scene Two Manager").GetComponent<LineDrawer>().UnpairedLines.Clear();
    }

    [ClientRpc]
    private void DebugClientRpc(string s)
    {
        Debug.Log(s);
    }

    /// <summary>
    /// The axis set that belongs to a drawing, or null. A graph's axes are its only child and have
    /// always been at index 0, but a vector field fills itself with one arrow GameObject per
    /// lattice point BEFORE its axes are parented in, so for a field the axes are the last child,
    /// not the first. Searching by tag is the only thing that is true of both.
    /// </summary>
    private static Transform FindAxesChild(Transform drawing)
    {
        for (int i = 0; i < drawing.childCount; i++)
        {
            if (drawing.GetChild(i).tag == "Axes")
            {
                return drawing.GetChild(i);
            }
        }
        return null;
    }

    [ServerRpc(RequireOwnership = false)]
    private void LateSyncLinePointsServerRpc(ServerRpcParams rpcParams = default)
    {
        ulong joiningClientId = rpcParams.Receive.SenderClientId;
        GameObject[] allDrawings = GameObject.FindGameObjectsWithTag("Drawings");
        foreach (GameObject networkDrawings in allDrawings)
        {
            for (int i = 0; i < networkDrawings.transform.childCount; i++)
            {
                Transform nextDrawing = networkDrawings.transform.GetChild(i);

                // One drawing per try. This was a single unprotected walk, so anything that threw
                // escaped the whole ServerRpc and every drawing *after* it was never replayed --
                // the late joiner silently got half a room, with nothing in the log to say which
                // half or why. One bad object should cost one object, loudly.
                try
                {
                    LateSyncOneDrawing(nextDrawing, joiningClientId);
                }
                catch (System.Exception e)
                {
                    Debug.LogError("Late sync skipped " + nextDrawing.name + ": " + e.Message);
                }
            }
        }
    }

    /// <summary>
    /// Replays one networked drawing to one joining client. Dispatch is by tag, matching the tag
    /// list in CLAUDE.md: a new networked drawing type needs a tag *and* a branch here.
    /// </summary>
    private void LateSyncOneDrawing(Transform nextDrawing, ulong joiningClientId)
    {
        NetworkObject netObj = nextDrawing.GetComponent<NetworkObject>();
        if (netObj == null)
        {
            return;
        }

        ClientRpcParams toJoiner = new ClientRpcParams
        {
            Send = new ClientRpcSendParams
            {
                TargetClientIds = new[] { joiningClientId }
            }
        };

        if (nextDrawing.tag == "Graph")
        {
            FunctionRenderer functionDraw = nextDrawing.GetComponent<FunctionRenderer>();
            bool scaleZ = functionDraw.scaleZ;
            bool bigScale = functionDraw.bigBox;

            LateSyncGraphClientRpc(netObj.NetworkObjectId, functionDraw.function, functionDraw.xmin, functionDraw.xmax, functionDraw.ymin, functionDraw.ymax, functionDraw.xStep, functionDraw.yStep, functionDraw.zIncrement, scaleZ, bigScale, toJoiner);

            // FindAxesChild rather than GetChild(0). Netcode deparents a child NetworkObject to
            // the scene root *synchronously* when its parent despawns, while the parent's Destroy
            // waits for end of frame -- so a client joining in the same frame as a graph delete
            // used to find a graph with no children at all and throw out of the entire replay.
            LateSyncAxesChild(nextDrawing, scaleZ, bigScale, toJoiner);
        }
        else if (nextDrawing.tag == "Axes")
        {
            LateSyncAxes(nextDrawing, true, false, toJoiner);
        }
        else if (nextDrawing.tag == "VectorField")
        {
            VectorFieldRenderer field = nextDrawing.GetComponent<VectorFieldRenderer>();
            LateSyncVectorFieldClientRpc(netObj.NetworkObjectId, field.fx, field.fy, field.fz, field.min, field.max, field.stride, field.unitsPerGraphUnit, field.lengthScale, toJoiner);

            // The field's axes, exactly as the "Graph" branch replays a graph's above.
            LateSyncAxesChild(nextDrawing, true, false, toJoiner);
        }
        else if (nextDrawing.GetComponent<PipeRenderer>() != null)
        {
            PipeRenderer lineDraw = nextDrawing.GetComponent<PipeRenderer>();
            Vector3[] positions = new Vector3[lineDraw.positionCount];
            lineDraw.GetPositions(ref positions);
            NetLineControl control = lineDraw.GetComponent<NetLineControl>();
            int materialNum = control != null ? control.MaterialNumber : 0;
            LateSyncLinePointsClientRpc(netObj.NetworkObjectId, materialNum, positions, lineDraw.startWidth, toJoiner);
        }
        else
        {
            // A plane: tagged "Line", so it matches none of the branches above, and it has no
            // PipeRenderer to read a point list off. There is no geometry to rebuild -- a plane is
            // only a pose -- but the old code fell into the line branch and dereferenced that null
            // PipeRenderer, which is why a room containing a plane replayed nothing after it.
            LateSyncTransformClientRpc(netObj.NetworkObjectId, nextDrawing.position, nextDrawing.rotation, nextDrawing.localScale, toJoiner);
        }
    }

    private void LateSyncAxesChild(Transform drawing, bool scaleZ, bool bigScale, ClientRpcParams toJoiner)
    {
        Transform axesTransform = FindAxesChild(drawing);
        if (axesTransform != null)
        {
            LateSyncAxes(axesTransform, scaleZ, bigScale, toJoiner);
        }
    }

    /// <summary>
    /// Replays an axis set. Both axis prefabs are tagged "Axes", but only Network Graph Axis
    /// carries a GraphAxisControl -- Network Spherical Axis carries SphericalAxisControl, and
    /// reading axesXMin off it used to NRE and take the rest of the room's replay with it.
    /// </summary>
    private void LateSyncAxes(Transform axesTransform, bool scaleZ, bool bigScale, ClientRpcParams toJoiner)
    {
        NetworkObject axesObject = axesTransform.GetComponent<NetworkObject>();
        if (axesObject == null)
        {
            return;
        }

        GraphAxisControl graphControl = axesTransform.GetComponent<GraphAxisControl>();
        if (graphControl != null)
        {
            LateSyncAxesClientRpc(axesObject.NetworkObjectId, graphControl.axesXMin, graphControl.axesXMax, graphControl.axesYMin, graphControl.axesYMax, graphControl.axesZMin, graphControl.axesZMax, graphControl.xIncrement, graphControl.yIncrement, graphControl.zIncrement, scaleZ, bigScale, toJoiner);
            return;
        }

        // SetAxes() takes no parameters, so there is nothing to replay but the object itself.
        if (axesTransform.GetComponent<SphericalAxisControl>() != null)
        {
            LateSyncSphericalAxesClientRpc(axesObject.NetworkObjectId, toJoiner);
        }
    }

    [ClientRpc]
    private void LateSyncSphericalAxesClientRpc(ulong netId, ClientRpcParams rpcParams)
    {
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkAxes))
        {
            SphericalAxisControl axesDraw = networkAxes.GetComponent<SphericalAxisControl>();
            if (axesDraw != null)
            {
                axesDraw.SetAxes();
            }
        }
    }

    [ClientRpc]
    private void LateSyncTransformClientRpc(ulong netId, Vector3 position, Quaternion rotation, Vector3 scale, ClientRpcParams rpcParams)
    {
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var netObj))
        {
            netObj.transform.SetPositionAndRotation(position, rotation);
            netObj.transform.localScale = scale;
        }
    }

    [ClientRpc]
    private void LateSyncAxesClientRpc(ulong netId, float xmin, float xmax, float ymin, float ymax, float zmin, float zmax, float xIncrement, float yIncrement, float zIncrement, bool scaleZ, bool bigScale, ClientRpcParams rpcParams)
    {
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkAxes)) 
        {
            GraphAxisControl axesDraw = networkAxes.GetComponent<GraphAxisControl>();
            if (scaleZ)
            {
                if (bigScale)
                {
                    axesDraw.SetAxesAutoScale(xmin, xmax, ymin, ymax, zmin, zmax, 3, 3, 1.25f);
                }
                else
                {
                    axesDraw.SetAxesAutoScale(xmin, xmax, ymin, ymax, zmin, zmax, 1.2f, 1.2f, 1.2f);
                }
            }
            else
            {
                axesDraw.SetAxes(xmin, xmax, ymin, ymax, zmin, zmax, xIncrement, yIncrement, zIncrement);
            }
        }
    }

    [ClientRpc]
    private void LateSyncGraphClientRpc(ulong netId, string function, int xmin, int xmax, int ymin, int ymax, float xIncrement, float yIncrement, float zIncrement, bool scaleZ, bool bigScale, ClientRpcParams rpcParams)
    {
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkGraph))
        {
            FunctionRenderer functionDraw = networkGraph.GetComponent<FunctionRenderer>();
            functionDraw.bigBox = bigScale;
            functionDraw.SetFunction(function, xmin, xmax, ymin, ymax, scaleZ, xIncrement, yIncrement, zIncrement);
        }
    }

    [ClientRpc]
    private void LateSyncLinePointsClientRpc(ulong netId, int materialNum, Vector3[] positions, float lineWidth, ClientRpcParams rpcParams = default)
    {
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkLine))
        {
            PipeRenderer netLineRend = networkLine.GetComponent<PipeRenderer>();
            netLineRend.positionCount = positions.Length;
            netLineRend.startWidth = lineWidth;
            netLineRend.SetPositions(positions);
            netLineRend.GetComponent<NetLineControl>().ChangeMaterial(materialNum);
            
        }
    }

    [ServerRpc(RequireOwnership = false)]
    public void SpawnDrawingsObjectServerRpc(ServerRpcParams rpcParams = default)
    {
        GameObject netDraw = Instantiate(NetworkDrawings);
        netDraw.GetComponent<NetworkObject>().SpawnWithOwnership(rpcParams.Receive.SenderClientId);
    }

    public void CreateNetworkGraph(ulong netDrawingsId, string function, Vector3 center, int xmin, int xmax, int ymin, int ymax, float zmin, float zmax, float xIncrement, float yIncrement, float zIncrement, bool scaleZ, bool bigScale)
    {
        CreateNetworkGraphServerRpc(netDrawingsId, function, center, xmin, xmax, ymin, ymax, zmin, zmax, xIncrement, yIncrement, zIncrement, scaleZ, bigScale);
    }

    [ServerRpc(RequireOwnership = false)]
    private void CreateNetworkGraphServerRpc(ulong netDrawingsId, string function, Vector3 center, int xmin, int xmax, int ymin, int ymax, float zmin, float zmax, float xIncrement, float yIncrement, float zIncrement, bool scaleZ, bool bigScale, ServerRpcParams rpcParams = default)
    {
        GameObject NewGraph = Instantiate(NetworkGraphPrefab, Vector3.zero, Quaternion.identity);
        NetworkObject netObj = NewGraph.GetComponent<NetworkObject>();
        netObj.SpawnWithOwnership(rpcParams.Receive.SenderClientId);

        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netDrawingsId, out var networkDrawings))
        {
            NewGraph.transform.SetParent(networkDrawings.transform);
            UpdateGraphParentClientRpc(netObj.NetworkObjectId, netDrawingsId);
        }
        
        if (scaleZ)
        {
            netObj.GetComponent<FunctionRenderer>().bigBox = bigScale;
            netObj.GetComponent<FunctionRenderer>().SetFunction(function, xmin, xmax, ymin, ymax, scaleZ, zIncrement);
        }
        else
        {
            netObj.GetComponent<FunctionRenderer>().SetFunction(function, xmin, xmax, ymin, ymax, scaleZ, xIncrement, yIncrement, zIncrement);
        }
        
        NewGraph.transform.position += center;
        SetFunctionClientRpc(netObj.NetworkObjectId, function, center, xmin, xmax, ymin, ymax, xIncrement, yIncrement, zIncrement, scaleZ, bigScale);

        CreateNetworkGraphAxesWithOwnerServerRpc(rpcParams.Receive.SenderClientId, netObj.NetworkObjectId, center, xmin, xmax, ymin, ymax, zmin, zmax, xIncrement, yIncrement, zIncrement, scaleZ, bigScale);
    }

    [ClientRpc]
    private void UpdateGraphParentClientRpc(ulong graphNetId, ulong drawingsNetId)
    {
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(drawingsNetId, out var networkDrawings))
        {
            if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(graphNetId, out var networkGraph))
            {
                networkGraph.transform.SetParent(networkDrawings.transform);
            }
        }
    }

    [ClientRpc]
    private void SetFunctionClientRpc(ulong netId, string function, Vector3 center, int xmin, int xmax, int ymin, int ymax,  float xIncrement, float yIncrement, float zIncrement, bool scaleZ, bool bigScale)
    {
        if (IsServer)
        {
            return;
        }
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkGraph))
        {
            if (scaleZ)
            {
                networkGraph.GetComponent<FunctionRenderer>().bigBox = bigScale;
                networkGraph.GetComponent<FunctionRenderer>().SetFunction(function, xmin, xmax, ymin, ymax, scaleZ, zIncrement);
            }
            else
            {
                networkGraph.GetComponent<FunctionRenderer>().SetFunction(function, xmin, xmax, ymin, ymax, scaleZ, xIncrement, yIncrement, zIncrement);
            }
            
            networkGraph.transform.position += center;
        }
    }

    public void CreateNetworkVectorField(ulong netDrawingsId, string fx, string fy, string fz, Vector3 center, int min, int max, int stride, float units)
    {
        CreateNetworkVectorFieldServerRpc(netDrawingsId, fx, fy, fz, center, min, max, stride, units);
    }

    [ServerRpc(RequireOwnership = false)]
    private void CreateNetworkVectorFieldServerRpc(ulong netDrawingsId, string fx, string fy, string fz, Vector3 center, int min, int max, int stride, float units, ServerRpcParams rpcParams = default)
    {
        GameObject NewField = Instantiate(NetworkVectorFieldPrefab, Vector3.zero, Quaternion.identity);
        NetworkObject netObj = NewField.GetComponent<NetworkObject>();
        netObj.SpawnWithOwnership(rpcParams.Receive.SenderClientId);

        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netDrawingsId, out var networkDrawings))
        {
            NewField.transform.SetParent(networkDrawings.transform);
            UpdateParentClientRpc(netObj.NetworkObjectId, netDrawingsId);
        }

        netObj.GetComponent<VectorFieldRenderer>().SetField(fx, fy, fz, min, max, stride, units, 1f);
        NewField.transform.position += center;
        SetVectorFieldClientRpc(netObj.NetworkObjectId, fx, fy, fz, center, min, max, stride, units);

        // Same call CreateNetworkGraphServerRpc makes for a graph's axes, with the field's own net
        // id as the parent -- so the axes become a child of the field, which is what makes the
        // B-button delete and Delete All take both away. Last, deliberately: SetField above has
        // already filled the field with arrow children, so the axes land at the END of the child
        // list, which is why nothing may look them up by index (FindAxesChild).
        CreateNetworkGraphAxesWithOwnerServerRpc(rpcParams.Receive.SenderClientId, netObj.NetworkObjectId, center, min, max, min, max, min, max, units, units, units, true, false);
    }

    [ClientRpc]
    private void SetVectorFieldClientRpc(ulong netId, string fx, string fy, string fz, Vector3 center, int min, int max, int stride, float units)
    {
        // Not optional and not defensive: the server already ran SetField and already applied
        // center, so without this the host's copy is offset twice. SetFunctionClientRpc has the
        // same guard for the same reason.
        if (IsServer)
        {
            return;
        }
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkField))
        {
            networkField.GetComponent<VectorFieldRenderer>().SetField(fx, fy, fz, min, max, stride, units, 1f);
            networkField.transform.position += center;
        }
    }

    [ClientRpc]
    private void LateSyncVectorFieldClientRpc(ulong netId, string fx, string fy, string fz, int min, int max, int stride, float units, float lengthScale, ClientRpcParams rpcParams)
    {
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkField))
        {
            // lengthScale travels here even though NetVectorFieldControl also carries it as a
            // NetworkVariable: at spawn the late joiner's field has no geometry yet, so its
            // OnNetworkSpawn can only cache the value. Passing it alongside the functions makes the
            // one call that builds the geometry also give it the right scale, with no ordering race.
            networkField.GetComponent<VectorFieldRenderer>().SetField(fx, fy, fz, min, max, stride, units, lengthScale);
        }
    }

    public void SetVectorFieldScale(ulong netId, float scale)
    {
        if (NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkField))
        {
            NetVectorFieldControl control = networkField.GetComponent<NetVectorFieldControl>();
            if (control != null)
            {
                control.SetLengthScale(scale);
            }
        }
    }

    public void MakeNetworkPlane(ulong netDrawingsId, Vector3 center)
    {
        MakeNetworkPlaneServerRpc(netDrawingsId, center);
    }

    [ServerRpc(RequireOwnership = false)]
    private void MakeNetworkPlaneServerRpc(ulong netDrawingsId, Vector3 center, ServerRpcParams rpcParams = default)
    {
        GameObject NewPlane = Instantiate(NetworkPlane);
        NetworkObject netNewPlane = NewPlane.GetComponent<NetworkObject>();
        netNewPlane.SpawnWithOwnership(rpcParams.Receive.SenderClientId);

        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netDrawingsId, out var networkDrawings))
        {
            NewPlane.transform.SetParent(networkDrawings.transform);
            UpdateParentClientRpc(netNewPlane.NetworkObjectId, netDrawingsId);
        }

        NewPlane.transform.position += center;
        MoveObjectClientRpc(netNewPlane.NetworkObjectId, center);
    }

    [ClientRpc]
    private void MoveObjectClientRpc(ulong netObjectId, Vector3 center)
    {
        if (IsServer)
        {
            return;
        }

        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netObjectId, out var netObj))
        {
            netObj.transform.position += center;
        }
    }

    public void CreateNetworkGraphAxes(ulong netParentId, Vector3 center, float x1, float x2, float y1, float y2, float z1, float z2)
    {
        CreateNetworkGraphAxesServerRpc(netParentId, center, x1, x2, y1, y2, z1, z2);
    }

    public void CreateNetworkSphericalAxes(ulong netParentId, Vector3 center)
    {
        CreateNetworkSphericalAxesServerRpc(netParentId, center);
    }

    [ServerRpc(RequireOwnership = false)]
    private void CreateNetworkGraphAxesServerRpc(ulong netParentId, Vector3 center, float x1, float x2, float y1, float y2, float z1, float z2, ServerRpcParams rpcParams = default)
    {
        GameObject NewAxes = Instantiate(NetworkGraphAxesPrefab);
        NetworkObject netObjNewAxes = NewAxes.GetComponent<NetworkObject>();
        netObjNewAxes.SpawnWithOwnership(rpcParams.Receive.SenderClientId);

        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netParentId, out var networkDrawings))
        {
            NewAxes.transform.SetParent(networkDrawings.transform);
            UpdateParentClientRpc(netObjNewAxes.NetworkObjectId, netParentId);
        }

        netObjNewAxes.GetComponent<GraphAxisControl>().SetAxesAutoScale(x1, x2, y1, y2, z1, z2, 1.2f, 1.2f, 1.2f);
        netObjNewAxes.transform.position += center;
        SetAxesClientRpc(netObjNewAxes.NetworkObjectId, center, x1, x2, y1, y2, z1, z2, .12f, .12f, .12f, true, false);

    }

    [ServerRpc(RequireOwnership = false)]
    private void CreateNetworkSphericalAxesServerRpc(ulong netParentId, Vector3 center, ServerRpcParams rpcParams = default)
    {
        GameObject NewAxes = Instantiate(NetworkSphericalAxesPrefab);
        NetworkObject netObjNewAxes = NewAxes.GetComponent<NetworkObject>();
        netObjNewAxes.SpawnWithOwnership(rpcParams.Receive.SenderClientId);

        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netParentId, out var networkDrawings))
        {
            NewAxes.transform.SetParent(networkDrawings.transform);
            UpdateParentClientRpc(netObjNewAxes.NetworkObjectId, netParentId);
        }

        netObjNewAxes.GetComponent<SphericalAxisControl>().SetAxes();
        netObjNewAxes.transform.position += center;
        SetSphericalAxesClientRpc(netObjNewAxes.NetworkObjectId, center);

    }

    [ServerRpc(RequireOwnership = false)]
    private void CreateNetworkGraphAxesWithOwnerServerRpc(ulong ownerClientId, ulong netParentId, Vector3 center, float x1, float x2, float y1, float y2, float z1, float z2,  float xIncrement, float yIncrement, float zIncrement, bool scaleZ, bool bigScale)
    {
        GameObject NewAxes = Instantiate(NetworkGraphAxesPrefab);
        NetworkObject netObjNewAxes = NewAxes.GetComponent<NetworkObject>();
        netObjNewAxes.SpawnWithOwnership(ownerClientId);

        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netParentId, out var networkDrawings))
        {
            NewAxes.transform.SetParent(networkDrawings.transform);
            UpdateParentClientRpc(netObjNewAxes.NetworkObjectId, netParentId);
        }

        if (scaleZ)
        {
            if (bigScale)
            {
                netObjNewAxes.GetComponent<GraphAxisControl>().SetAxesAutoScale(x1, x2, y1, y2, z1, z2, 3, 3, 1.25f);
            }
            else
            {
                netObjNewAxes.GetComponent<GraphAxisControl>().SetAxesAutoScale(x1, x2, y1, y2, z1, z2, 1.2f, 1.2f, 1.2f);
            }
        }
        else
        {
            netObjNewAxes.GetComponent<GraphAxisControl>().SetAxes(x1, x2, y1, y2, z1, z2, xIncrement, yIncrement, zIncrement);
        }

        netObjNewAxes.transform.position += center;
        SetAxesClientRpc(netObjNewAxes.NetworkObjectId, center, x1, x2, y1, y2, z1, z2, xIncrement, yIncrement, zIncrement, scaleZ, bigScale);

    }

    [ClientRpc]
    private void UpdateParentClientRpc(ulong childNetId, ulong parentNetId)
    {
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(parentNetId, out var networkParent))
        {
            if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(childNetId, out var networkChild))
            {
                networkChild.transform.SetParent(networkParent.transform);
            }
        }
    }

    [ClientRpc]
    private void SetAxesClientRpc(ulong netId, Vector3 center, float x1, float x2, float y1, float y2, float z1, float z2, float xIncrement, float yIncrement, float zIncrement, bool scaleZ, bool bigScale)
    {
        if (IsServer)
        {
            return;
        }
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkGraphAxes))
        {
            if (scaleZ)
            {
                if (bigScale)
                {
                    networkGraphAxes.GetComponent<GraphAxisControl>().SetAxesAutoScale(x1, x2, y1, y2, z1, z2, 3, 3, 1.25f);
                }
                else
                {
                    networkGraphAxes.GetComponent<GraphAxisControl>().SetAxesAutoScale(x1, x2, y1, y2, z1, z2, 1.2f, 1.2f, 1.2f);
                }
            }
            else
            {
                networkGraphAxes.GetComponent<GraphAxisControl>().SetAxes(x1, x2, y1, y2, z1, z2, xIncrement, yIncrement, zIncrement);
            }
            networkGraphAxes.transform.position += center;
        }
    }

    [ClientRpc]
    private void SetSphericalAxesClientRpc(ulong netId, Vector3 center)
    {
        if (IsServer)
        {
            return;
        }
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkGraphAxes))
        {
            networkGraphAxes.GetComponent<SphericalAxisControl>().SetAxes();
            networkGraphAxes.transform.position += center;
        }
    }

    public void CreateNetworkLine(ulong netDrawingsId, int materialNumber, Vector3[] positions, float lineWidth)
    {
        CreateNetworkLineServerRpc(netDrawingsId, materialNumber, positions, lineWidth);
    }

    [ServerRpc(RequireOwnership = false)]
    private void CreateNetworkLineServerRpc(ulong netDrawingsId, int materialNumber, Vector3[] positions, float lineWidth, ServerRpcParams rpcParams = default)
    {
        GameObject NewLine = Instantiate(NetworkLinePrefab);
        NewLine.GetComponent<NetLineControl>().ChangeMaterial(materialNumber);
        NetworkObject networkObject = NewLine.GetComponent<NetworkObject>();
        networkObject.SpawnWithOwnership(rpcParams.Receive.SenderClientId);

        //parenting part
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netDrawingsId, out var networkDrawings))
        {
            NewLine.transform.SetParent(networkDrawings.transform);
            NewLine.transform.position = Vector3.zero;
            UpdateLineParentClientRpc(networkObject.NetworkObjectId, netDrawingsId, materialNumber);
        }
        networkObject.GetComponent<NetLineControl>().SyncLinePoints(positions, lineWidth);
        SyncLinePointsClientRpc(networkObject.NetworkObjectId, positions, lineWidth);
    }

    [ClientRpc]
    private void UpdateLineParentClientRpc(ulong lineNetId, ulong drawingsNetId, int materialNumber)
    {
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(drawingsNetId, out var networkDrawings))
        {
            if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(lineNetId, out var networkLine))
            {
                networkLine.transform.SetParent(networkDrawings.transform);
                networkLine.transform.position = Vector3.zero;
                networkLine.GetComponent<NetLineControl>().ChangeMaterial(materialNumber);
            }
        }
    }

    [ClientRpc]
    private void SyncLinePointsClientRpc(ulong networkLineId, Vector3[] positions, float lineWidth)
    { 
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(networkLineId, out var networkLineObject))
        {
            networkLineObject.GetComponent<NetLineControl>().SyncLinePoints(positions, lineWidth);
        }
    }

    public void MoveNetworkLines(ulong[] netIds, Vector3[] positions, Quaternion[] rotations, Vector3[] scales)
    {
        for (int i = 0; i < netIds.Length; i++)
        {
            if (NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(netIds[i], out var networkLineObject))
            {
                NetLineControl control = networkLineObject.GetComponent<NetLineControl>();
                if (control != null)
                {
                    control.SyncTransforms(positions[i], rotations[i], scales[i]);
                }
            }
        }
    }

    public void MoveNetworkDrawingsObject(ulong netId, Vector3 position, Quaternion rotation, Vector3 scale)
    {
        if (NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(netId, out var networkDrawingsObject))
        {
            networkDrawingsObject.GetComponent<NetDrawControl>().SyncTransforms(position, rotation, scale);
        }
    }

    public void RemoveNetworkLine(ulong netId)
    {
        RemoveNetworkLineServerRpc(netId);
    }

    [ServerRpc(RequireOwnership = false)]
    private void RemoveNetworkLineServerRpc(ulong netId)
    {
        if (NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(netId, out NetworkObject networkLineObject))
        {
            DespawnAxesChild(networkLineObject.transform);
            networkLineObject.Despawn(true);
        }
    }

    /// <summary>
    /// Despawns a drawing's axis set, if it has one. Netcode does not despawn child NetworkObjects
    /// along with their parent -- it reparents them to the scene root -- so skipping this strands
    /// a loose set of axes on every client.
    /// </summary>
    private static void DespawnAxesChild(Transform drawing)
    {
        Transform axes = FindAxesChild(drawing);
        if (axes == null)
        {
            return;
        }

        NetworkObject axesObject = axes.GetComponent<NetworkObject>();
        if (axesObject != null && axesObject.IsSpawned)
        {
            axesObject.Despawn(true);
        }
    }

    public void DeleteAllLines(ulong netDrawingsId)
    {
        DeleteAllLinesServerRpc(netDrawingsId);
    }

    [ServerRpc(RequireOwnership =false)]
    private void DeleteAllLinesServerRpc(ulong netDrawingsId)
    {
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netDrawingsId, out var networkDrawings))
        {
            for (int i = 0; i < networkDrawings.transform.childCount; i++)
            {
                NetworkObject line = networkDrawings.transform.GetChild(i).GetComponent<NetworkObject>();

                // Skip rather than throw: one odd child used to abort the loop here and leave the
                // board half cleared, which looks exactly like "Delete All is broken".
                if (line == null || !line.IsSpawned)
                {
                    continue;
                }

                DespawnAxesChild(line.transform);
                line.Despawn(true);
            }
        }
    }

    public void DeleteLocalDrawings()
    {
        RequestDeleteLocalDrawingsServerRpc();
    }

    [ServerRpc(RequireOwnership = false)]
    private void RequestDeleteLocalDrawingsServerRpc()
    {
        DeleteLocalDrawingsClientRpc();
    }

    [ClientRpc]
    private void DeleteLocalDrawingsClientRpc()
    {
        GameObject menuManager = GameObject.Find("Menu Manager");
        MenuControl menu = menuManager != null ? menuManager.GetComponent<MenuControl>() : null;
        if (menu != null)
        {
            menu.SceneManager.SetActive(true);
        }

        GameObject sceneManager = GameObject.Find("Scene Two Manager");
        LineDrawer lineDraw = sceneManager != null ? sceneManager.GetComponent<LineDrawer>() : null;
        if (lineDraw != null)
        {
            for (int i = 0; i < lineDraw.Drawings.childCount; i++)
            {
                Transform line = lineDraw.Drawings.GetChild(i).transform;
                Destroy(line.gameObject);
            }

            // For the same reason the B button now prunes: the pairing queue is positional, so a
            // destroyed object left in it shifts every later pairing by one, permanently.
            lineDraw.ClearLineLists();
        }

        if (menu != null && menu.myPlayer != null && menu.myPlayer.GetIsRoomOwner())
        {
            menu.SceneManager.SetActive(false);
        }

    }

    public void ClearLineLists()
    {
        ClearLineListsServerRpc();
    }

    [ServerRpc(RequireOwnership =false)]
    private void ClearLineListsServerRpc()
    {
        ClearLineListsClientRpc();
    }

    [ClientRpc]
    private void ClearLineListsClientRpc()
    {
        GameObject.Find("Scene Two Manager").GetComponent<LineDrawer>().ClearLineLists();
    }

    public void DisableObject(ulong netId)
    {
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var netObj))
        {
            netObj.gameObject.SetActive(false);
        }
    }

    public void EnableObject(ulong netId)
    {
        if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out var netObj))
        {
            netObj.gameObject.SetActive(true);
        }
    }

    
}