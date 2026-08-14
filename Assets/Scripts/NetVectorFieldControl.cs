using Unity.Netcode;
using UnityEngine;

// The one thing about a vector field that changes after it is drawn: how long the arrows are.
//
// A NetworkVariable rather than the ServerRpc -> ClientRpc pair the rest of NetworkLineDrawer uses,
// because this value is driven by a joystick held down for seconds at a time. An RPC per frame is
// 72 messages a second per person scaling; a NetworkVariable is coalesced to the network tick. It
// is also the only shape that reaches somebody who joins mid-gesture, since Netcode ships the
// current value as part of initial synchronization.
public class NetVectorFieldControl : NetworkBehaviour
{
    // Owner-writable, like PlayerControls' head and hand positions: the person holding the joystick
    // owns the field they drew.
    private NetworkVariable<float> lengthScale = new NetworkVariable<float>(
        1f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    private NetworkVariable<float>.OnValueChangedDelegate lengthScaleHandler;
    private VectorFieldRenderer field;

    public override void OnNetworkSpawn()
    {
        field = GetComponent<VectorFieldRenderer>();

        // Read once AND subscribe. OnValueChanged does not fire for the value a late joiner
        // receives during initial synchronization -- seatControl.OnNetworkSpawn has the same
        // comment for the same reason.
        //
        // Assigning the field rather than calling SetLengthScale: at spawn there is no geometry to
        // rebuild yet, and LateSyncVectorFieldClientRpc carries the scale alongside the functions.
        field.lengthScale = lengthScale.Value;

        lengthScaleHandler = (oldVal, newVal) => field.SetLengthScale(newVal);
        lengthScale.OnValueChanged += lengthScaleHandler;
    }

    public override void OnNetworkDespawn()
    {
        // NetworkReconnectHandler restarts the client on any dropped connection, which despawns and
        // respawns everything. Without this the handler list grows by one per reconnect.
        if (lengthScaleHandler != null)
        {
            lengthScale.OnValueChanged -= lengthScaleHandler;
            lengthScaleHandler = null;
        }
    }

    public void SetLengthScale(float newScale)
    {
        if (!IsOwner) return;
        lengthScale.Value = newScale;
    }
}
