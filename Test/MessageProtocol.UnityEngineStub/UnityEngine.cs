namespace UnityEngine
{
    // Minimal stand-in used only to compile the consumer fixture into an Assembly-CSharp.dll that references a Unity
    // engine module. The test copies only Assembly-CSharp.dll, so this stub stays out of the probe directory and the
    // verifier must report incomplete dependencies instead of crashing.
    public class Object
    {
    }

    public class MonoBehaviour : Object
    {
    }
}
