namespace MessageProtocol.Serialize
{
    /// <summary>
    /// Outcome of a streaming deserialize attempt that must not throw when the frame has not arrived yet.
    /// </summary>
    public enum DeserializeStatus
    {
        /// <summary>The frame was complete and the value was produced.</summary>
        Success = 0,

        /// <summary>The input held fewer than the declared frame bytes; no parsing happened and the input can be extended.</summary>
        NeedMoreData = 1,
    }
}
