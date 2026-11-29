using System;

namespace MessageProtocol
{
    /// <summary>Excludes the member from serialization.</summary>
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
    public class MessageIgnoreAttribute : Attribute
    {
    }

    /// <summary>Includes a non-public member in serialization.</summary>
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
    public class MessageIncludeAttribute : Attribute
    {
    }

    /// <summary>
    /// Encodes an integer member as a LEB128 varint instead of the fixed-width layout. Supported on
    /// <c>int</c>/<c>uint</c>/<c>long</c>/<c>ulong</c> only (MSGPROT023 otherwise). Signed values use ZigZag, so small
    /// magnitudes (positive or negative) take one byte; the width is 1–5 bytes for 32-bit and 1–10 for 64-bit.
    /// Fixed-width is the default, so every message without this attribute keeps its wire bytes (ADR-0011).
    /// </summary>
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
    public class VarIntAttribute : Attribute
    {
    }
}
