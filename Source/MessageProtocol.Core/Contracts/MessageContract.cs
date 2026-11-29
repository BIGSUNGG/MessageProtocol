namespace MessageProtocol
{
    /// <summary>
    /// One registered message contract: the wire identity (<see cref="MessageId"/>, <see cref="ClassId"/>), the
    /// declared kind/category, the CLR type name, and the build-time <see cref="LayoutFingerprint"/> (ADR-0010).
    /// <para>
    /// NonId messages are not represented: a NonId frame carries no MessageId, so it cannot be keyed by one
    /// (see <see cref="MessageCatalog.Snapshot()"/>) and its per-scope overload.
    /// </para>
    /// </summary>
    /// <param name="MessageId">Composed wire MessageId (header byte + 24-bit id value) — the same value the generated serializer writes.</param>
    /// <param name="ClassId">Generic construction ClassId (1..0xFFFFFF); 0 for non-generic messages and for the generic declaration row, which represents every construction of that message.</param>
    /// <param name="Kind">Declared message kind decoded from the MessageId header flags.</param>
    /// <param name="Category">Category nibble decoded from the MessageId header byte.</param>
    /// <param name="TypeName">CLR full name of the registered message type (<c>Namespace.Type</c>, nested types with <c>+</c>).</param>
    /// <param name="LayoutFingerprint">First 16 hex characters of SHA-256 over the canonical layout string, or empty when the type carries no generated fingerprint (hand-written implementation).</param>
    public readonly record struct MessageContract(
        uint MessageId,
        uint ClassId,
        MessageKind Kind,
        MessageCategory Category,
        string TypeName,
        string LayoutFingerprint);
}
