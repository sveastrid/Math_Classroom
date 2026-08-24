using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.VisualScripting.Antlr3.Runtime;
using UnityEngine;

public class seatControl : NetworkBehaviour
{
    public List<Vector3> seats;
    public PlayerControls player;
    public InputReader inputs;
    
    NetworkVariable<bool> assignedSeats = new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    // Start is called before the first frame update
    void Start()
    {
        makeSeats();
    }

    private void makeSeats()
    {
        seats = new List<Vector3>();
        float r = 2;
        //main row
        for (float theta = Mathf.PI/2; theta< Mathf.PI; theta += Mathf.PI/10)
        {
            if (theta > Mathf.PI/2)
            {
                seats.Add(new Vector3(r * Mathf.Cos(theta), 0, r * Mathf.Sin(theta)));
                seats.Add(new Vector3(-r * Mathf.Cos(theta), 0, r * Mathf.Sin(theta)));
            }
            else
            {
                seats.Add(new Vector3(r * Mathf.Cos(theta), 0, r * Mathf.Sin(theta)));
            }
            
        }

        //row above
        for (float theta = Mathf.PI / 2; theta < Mathf.PI; theta += Mathf.PI / 10)
        {
            if (theta > Mathf.PI / 2)
            {
                seats.Add(new Vector3(r * Mathf.Cos(theta), 1, r * Mathf.Sin(theta)));
                seats.Add(new Vector3(-r * Mathf.Cos(theta), 1, r * Mathf.Sin(theta)));
            }
            else
            {
                seats.Add(new Vector3(r * Mathf.Cos(theta), 1, r * Mathf.Sin(theta)));
            }

        }
        //row below
        for (float theta = Mathf.PI / 2; theta < Mathf.PI; theta += Mathf.PI / 10)
        {
            if (theta > Mathf.PI / 2)
            {
                seats.Add(new Vector3(r * Mathf.Cos(theta), -1, r * Mathf.Sin(theta)));
                seats.Add(new Vector3(-r * Mathf.Cos(theta), -1, r * Mathf.Sin(theta)));
            }
            else
            {
                seats.Add(new Vector3(r * Mathf.Cos(theta), -1, r * Mathf.Sin(theta)));
            }

        }
    }

    public void Setup(PlayerControls newPlayer)
    {
        player = newPlayer;
    }

    public bool AssignedSeatsOn()
    {
        return assignedSeats.Value;
    }

    public void TurnOnAssignedSeats()
    {
        ChangeAssignedSeatsServerRpc(true);
    }

    public void TurnOffAssignedSeats()
    {
        ChangeAssignedSeatsServerRpc(false);
    }

    [ServerRpc(RequireOwnership = false)]
    private void ChangeAssignedSeatsServerRpc(bool assigned)
    {
        assignedSeats.Value = assigned;
    }
}
