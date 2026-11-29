using System.Collections.Generic;

namespace MessageProtocol.Serialize
{
    /// <summary>
    /// A registration or dispatch touched a message that belongs to a different protocol scope.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Derives from <see cref="KeyNotFoundException"/> because the dispatch path is where the type is normally noticed: an id that
    /// is absent from this scope's tables while another scope owns it. Callers that already catch
    /// <see cref="KeyNotFoundException"/> for unknown ids (the published dispatch contract) therefore keep working unchanged.
    /// </para>
    /// <para>
    /// <see cref="DiagnosticCode"/> names the reason: <c>MSGPROT101</c> for a type that belongs to another protocol,
    /// <c>MSGPROT102</c> for a frame whose MessageId is registered in another protocol only.
    /// </para>
    /// </remarks>
    public sealed class ProtocolScopeMismatchException : KeyNotFoundException
    {
        /// <summary>A message type was registered, serialized, or looked up through a scope that does not own it.</summary>
        public const string TypeOwnershipCode = "MSGPROT101";

        /// <summary>A frame's MessageId is registered in another protocol scope only (dispatch path).</summary>
        public const string FrameOwnershipCode = "MSGPROT102";

        /// <param name="diagnosticCode">One of <see cref="TypeOwnershipCode"/> / <see cref="FrameOwnershipCode"/>.</param>
        /// <param name="message">Human-readable explanation, including both protocol ids when known.</param>
        public ProtocolScopeMismatchException(string diagnosticCode, string message) : base(message)
        {
            DiagnosticCode = diagnosticCode;
        }

        /// <summary>The reason code, stable for operators and tests: <c>MSGPROT101</c> or <c>MSGPROT102</c>.</summary>
        public string DiagnosticCode { get; }
    }
}
