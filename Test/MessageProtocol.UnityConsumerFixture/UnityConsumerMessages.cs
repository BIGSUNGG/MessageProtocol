using MessageProtocol.Serialize;

namespace AssemblyCSharpFixture
{
    // Carries the UnityEngine reference that real Assembly-CSharp.dll has. Loading this fixture without
    // UnityEngine.CoreModule.dll must produce a diagnostic, not a ReflectionTypeLoadException crash.
    public class UnityBehaviour : UnityEngine.MonoBehaviour
    {
    }

    public sealed class UnityConsumerMessage : IMessageSerializable<UnityConsumerMessage>
    {
        public int Value { get; set; }
    }
}
