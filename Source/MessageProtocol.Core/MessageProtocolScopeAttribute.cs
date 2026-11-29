using System;

namespace MessageProtocol
{
    /// <summary>
    /// Declares which message protocol an assembly's messages belong to: every generated registration in this assembly
    /// then goes to <c>ProtocolScope.For(<see cref="ProtocolId"/>)</c> instead of the default scope.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An assembly without this attribute is unchanged: its messages register in <c>ProtocolScope.Default</c> and its generated
    /// code is byte-for-byte what earlier versions produced (ADR-0013).
    /// </para>
    /// <para>
    /// The id travels in source, not on the wire: two processes that must exchange these frames have to select the same protocol
    /// scope for the connection, because a frame carries no protocol tag. Two assemblies that declare the same id share one scope,
    /// which is how a protocol is split across projects.
    /// </para>
    /// </remarks>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
    public sealed class MessageProtocolScopeAttribute : Attribute
    {
        /// <param name="protocolId">Protocol name, for example <c>"billing"</c>. Must not be null, empty, or whitespace.</param>
        /// <exception cref="ArgumentNullException"><paramref name="protocolId"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentException"><paramref name="protocolId"/> is empty or whitespace.</exception>
        public MessageProtocolScopeAttribute(string protocolId)
        {
            if (protocolId is null) throw new ArgumentNullException(nameof(protocolId));
            if (protocolId.Trim().Length == 0)
            {
                throw new ArgumentException("A protocol id must not be empty or whitespace.", nameof(protocolId));
            }

            ProtocolId = protocolId;
        }

        /// <summary>The protocol name this assembly's messages register in.</summary>
        public string ProtocolId { get; }
    }
}
