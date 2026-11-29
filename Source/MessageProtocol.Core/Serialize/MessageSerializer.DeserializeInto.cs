using System;
using System.Runtime.CompilerServices;

namespace MessageProtocol.Serialize
{
    public static partial class MessageSerializer
    {
        /// <summary>
        /// Deserializes the frame at the reader's current position into <paramref name="target"/> instead of allocating a new
        /// instance — the receive-side counterpart of reusing a handler's objects (the send side reuses its buffer through
        /// <c>SerializePooled</c>). The reader's remaining bytes are treated as the frame: a Id frame may be followed by
        /// transport padding, a NonId frame must be consumed exactly.
        /// </summary>
        /// <remarks>
        /// The overwrite is complete, not a merge: every member the wire carries is assigned, and a reference member the wire
        /// marks null becomes null — nothing of the previous contents survives. Collection members are exception: the existing
        /// instance is kept and refilled (<c>Clear</c> first) when it is a <see cref="System.Collections.Generic.List{T}"/>,
        /// which is the instance type the generator always produces; an array member is replaced, never resized in place.
        /// </remarks>
        /// <param name="reader">Reader positioned at the frame's header byte. Its position is not advanced (the struct is passed by value).</param>
        /// <param name="target">Instance to fill. Its type must expose a generated populate method (see <see cref="RegisterPopulate{T}"/>).</param>
        public static void DeserializeInto<T>(this MessageBufferReader reader, T target) where T : class
        {
            if (target is null) throw new ArgumentNullException(nameof(target));

            var local = reader;
            PopulateIntoCore(ref local, target);
        }

        /// <summary>
        /// Non-throwing <see cref="DeserializeInto{T}"/>: rejects a bad frame with <c>false</c> and a human-readable reason
        /// instead of an exception, for the receive loop that turns a forged frame into a disconnect rather than a crash.
        /// </summary>
        /// <remarks>
        /// Rejection is not a rollback. The header is validated before anything is written, so a wrong-type or truncated
        /// <em>header</em> leaves <paramref name="target"/> untouched; a frame that fails in the middle of the payload leaves the
        /// members read so far applied, because unwinding them would mean a second copy of the whole graph. A caller that may
        /// reuse the instance after a <c>false</c> must therefore rebuild it (or discard it), not trust its contents.
        /// On failure the reader is left where it was, so the same bytes can be reported or retried; on success it is advanced.
        /// </remarks>
        /// <param name="reader">Reader positioned at the frame's header byte.</param>
        /// <param name="target">Instance to fill.</param>
        /// <param name="error">Rejection reason (<c>null</c> on success).</param>
        /// <returns><c>true</c> when the frame was read into <paramref name="target"/>.</returns>
        public static bool TryDeserializeInto<T>(ref MessageBufferReader reader, T target, out string? error) where T : class
        {
            if (target is null) throw new ArgumentNullException(nameof(target));

            // Work on a copy so the caller's reader only moves when the frame is accepted.
            var local = reader;
            try
            {
                PopulateIntoCore(ref local, target);
            }
            catch (Exception exception) when (IsFrameRejection(exception))
            {
                error = exception.Message;
                return false;
            }

            reader = local;
            error = null;
            return true;
        }

        static bool IsFrameRejection(Exception exception)
        {
            // ArgumentException reaching this filter comes only from the empty-frame guard in PopulateIntoCore; an
            // ArgumentException thrown inside the populate delegate is wrapped as a configuration error before it can
            // get here (MP-ARCH-010), so a damaged receiver must not masquerade as a rejected frame.
            return exception is System.IO.InvalidDataException
                || exception is System.IO.EndOfStreamException
                || exception is ArgumentException;
        }

        /// <summary>
        /// The shared entry for both overloads: header validation, populate, and the NonId boundary check — one copy of each
        /// rule (the generated populate delegate validates the header before touching the target, so a rejected header cannot
        /// leave a partially overwritten object behind).
        /// </summary>
        static void PopulateIntoCore<T>(ref MessageBufferReader reader, T target) where T : class
        {
            var populate = SerializerCache<T>.Populate;
            if (populate is null) ThrowMissingPopulate<T>();

            var frame = reader.UnreadSpan;
            if (frame.Length == 0) throw new ArgumentException("Message data is empty.", nameof(reader));

            int start = reader.Position;

            // Kept separate from the frame-rejection catch in TryDeserializeInto: a generated delegate signals a bad frame
            // with InvalidDataException/EndOfStreamException (nested dispatch included — its wire-shortage paths throw
            // InvalidDataException, MP-ARCH-014), while ArgumentException from a hand-written RegisterPopulate
            // delegate is a defect in the receiver. Letting it through as "frame rejected" silently dropped a valid frame,
            // so it becomes the same kind of error as a missing populate method — configuration, not a bad frame (MP-ARCH-010).
            try
            {
                populate!(ref reader, target);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidOperationException(
                    $"populate delegate for '{typeof(T).FullName}' failed: {exception.Message}",
                    exception);
            }

            // A NonId frame carries no length and no type identity, so the reader's remaining bytes are the frame: leftovers
            // mean a different layout or a corrupt frame (KI-5) — the same rule the span entry points apply.
            if (!MessageWireFormat.HasEmbeddedMessageId(frame[0]) && reader.Position != start + frame.Length)
            {
                ThrowNonIdTrailingBytes<T>(reader.Position - start, frame.Length);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowMissingPopulate<T>()
        {
            throw new InvalidOperationException(
                $"Type '{typeof(T).FullName}' has no populate method for DeserializeInto. " +
                "Generate the type with MessageProtocol.CodeGenerator (which registers one), or call " +
                $"'{nameof(Deserialize)}<{typeof(T).Name}>' instead of reusing an instance.");
        }
    }
}
