using UdonSharp;

/// Something to press: an hour, the wind, the cat.
[UdonBehaviourSyncMode(BehaviourSyncMode.None)]
public class Key : UdonSharpBehaviour
{
    public Line line;
    public int key;

    public override void Interact()
    {
        line.Press(key);
    }
}
