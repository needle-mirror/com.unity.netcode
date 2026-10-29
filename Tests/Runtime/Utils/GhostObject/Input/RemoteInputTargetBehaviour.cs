namespace Unity.Netcode.Tests
{
    [System.Serializable]
    internal struct RemoteWrittenInput : IInputComponentData
    {
        public int Value;
    }

    /// <summary>
    /// Holds an input without gathering it, another ghost writes it.
    /// </summary>
    internal partial class RemoteInputTargetBehaviour : GhostBehaviour
    {
        public GhostComponentRef<RemoteWrittenInput> Input;
    }
}
