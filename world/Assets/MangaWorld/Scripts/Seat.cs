using UdonSharp;
using VRC.SDKBase;

/// A place in the train.
[UdonBehaviourSyncMode(BehaviourSyncMode.None)]
public class Seat : UdonSharpBehaviour
{
    public override void Interact()
    {
        Networking.LocalPlayer.UseAttachedStation();
    }
}
