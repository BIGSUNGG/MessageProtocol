namespace MessageProtocol.CodeGenerator.Reference
{
    internal static class MetadataNames
    {
        public const string MessageAttribute = "MessageProtocol.MessageAttribute";
        // Assembly-level: [assembly: MessageProtocolScope("id")] sends this assembly's generated registrations to a named scope.
        public const string MessageProtocolScopeAttribute = "MessageProtocol.MessageProtocolScopeAttribute";
        public const string MessageKind = "MessageProtocol.MessageKind";
        public const string MessageIgnoreAttribute = "MessageProtocol.MessageIgnoreAttribute";
        public const string MessageIncludeAttribute = "MessageProtocol.MessageIncludeAttribute";
        public const string VarIntAttribute = "MessageProtocol.VarIntAttribute";

        public const string MessageSerializableInterface = "MessageProtocol.Serialize.IMessageSerializable`1";
        public const string HasIdMessageSerializableInterface = "MessageProtocol.Serialize.IHasIdMessageSerializable`1";
        public const string GenericMessageAttribute = "MessageProtocol.GenericMessageAttribute";

        // Generated Serialize/Deserialize signatures include these buffers — MSGPROT020 matches user methods against them.
        public const string MessageBufferWriter = "MessageProtocol.Serialize.MessageBufferWriter";
        public const string MessageBufferReader = "MessageProtocol.Serialize.MessageBufferReader";
    }
}
