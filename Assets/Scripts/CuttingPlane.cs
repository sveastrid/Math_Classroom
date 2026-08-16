using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Marks a plane the graph shader cuts against. Goes on the ROOT of Plane.prefab and of
/// Network Plane.prefab -- not on their child, which is the same physical plane flipped 180
/// degrees so the one-sided built-in mesh is visible from both sides. Registering the child too
/// would spend two of PlaneCutHighlight's four slots on one visible plane.
///
/// The component holds no state of its own: everything the shader needs is read off the
/// transform once a frame by PlaneCutHighlight. Nothing here is networked -- the plane's pose
/// already travels through NetLineControl.SyncTransforms, so every client can derive the same
/// intersection curve from what it already has.
/// </summary>
public class CuttingPlane : MonoBehaviour
{
    // Unity's built-in Plane mesh spans -5..5 in mesh-local units on X and Z.
    public const float MeshHalfExtent = 5f;

    public static readonly List<CuttingPlane> Active = new List<CuttingPlane>();

    private NetworkObject netObj;

    void Awake()
    {
        // Null on the local copy, which is a plain prefab with no NetworkObject.
        netObj = GetComponent<NetworkObject>();
    }

    // OnEnable/OnDisable rather than Awake/OnDestroy on purpose. LineDrawer deactivates the whole
    // networked drawings container while its owner is grabbing (myNetworkDrawings.SetActive(false)),
    // and a plane nobody can see should not be cutting anything. OnDisable also runs before
    // OnDestroy, so a scene load or a NetworkReconnectHandler respawn drains the list on its own --
    // which matters, because the list is static and outlives both.
    void OnEnable() { Active.Add(this); }
    void OnDisable() { Active.Remove(this); }

    /// <summary>
    /// True for MY OWN networked twin. The author of a plane has both copies live at the same pose
    /// (NetLineControl.SyncTransformsClientRpc re-activates the owner's Network Drawings), and
    /// registering both would burn two of the four slots on one visible plane.
    /// </summary>
    public bool IsMyOwnNetworkTwin()
    {
        return netObj != null && netObj.IsSpawned && netObj.IsOwner;
    }
}
