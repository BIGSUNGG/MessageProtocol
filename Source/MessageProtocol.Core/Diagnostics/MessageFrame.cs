using System;
using MessageProtocol.Serialize;

namespace MessageProtocol
{
    /// <summary>
    /// Header of a wire frame, decoded without deserializing the payload.
    /// <see cref="ClassId"/> is 0 and <see cref="MessageId"/> is null whenever the frame does not carry them
    /// (<see cref="PayloadOffset"/> tells them apart: <c>1</c> = NonId, <c>4</c> = ID message, <c>7</c> = generic).
    /// </summary>
    public readonly record struct FrameHeader(
        uint? MessageId,
        uint ClassId,
        MessageKind Kind,
        MessageCategory Category,
        int PayloadOffset,
        int PayloadLength);

    /// <summary>
    /// Frame inspection for diagnostics: what a frame claims to be, whether it is structurally a frame at all, and a
    /// one-shot dump for logs. Nothing here dispatches or deserializes, and nothing here throws for bad input.
    /// </summary>
    /// <remarks>
    /// <see cref="TryPeek"/> answers "what does this frame claim to be"; <see cref="TryValidate"/> answers "are these bytes
    /// a frame at all" for callers that never read the header, and both apply the same header rules.
    /// <see cref="TryValidate"/> applies the rules that need **no target type**: header present, flag nibble a single
    /// defined kind, header bytes complete for that kind. Everything else the deserializer guards (a header that does not
    /// match the requested type, NonId trailing bytes — KI-5 — reference tags, UTF-8, length prefixes — KI-36) depends on
    /// the target type and stays in <see cref="MessageSerializer.Deserialize{T}(System.ReadOnlySpan{byte})"/>. The triple
    /// of header digits lives in <see cref="MessageWireFormat.TryReadHeader"/> so inspection and dispatch decode it the
    /// same way; the boundary rule is <see cref="MessageWireFormat.HasEmbeddedMessageId"/> for both sides.
    /// </remarks>
    public static class MessageFrame
    {
        const int DumpPreviewBytes = 32;

        /// <summary>Decodes the header of <paramref name="frame"/>. False when the frame is not a frame; never throws.</summary>
        public static bool TryPeek(ReadOnlySpan<byte> frame, out FrameHeader header, out string? error)
        {
            header = default(FrameHeader);
            if (!MessageWireFormat.TryReadHeader(
                frame,
                out uint messageId,
                out uint classId,
                out MessageKind kind,
                out byte categoryNibble,
                out int headerSize,
                out bool isGeneric,
                out error))
            {
                return false;
            }

            bool hasId = kind != MessageKind.NonId;
            header = new FrameHeader(
                hasId ? messageId : (uint?)null,
                isGeneric ? classId : 0u,
                kind,
                (MessageCategory)categoryNibble,
                headerSize,
                frame.Length - headerSize);
            return true;
        }

        /// <summary>
        /// Structural validation of a whole frame — the header rules of <see cref="TryPeek"/> without the decoded header.
        /// False means the bytes are not a frame this library could have written; a true result does not promise the payload
        /// decodes for a specific type (see the remarks). Payload length is not validated separately: it is whatever the
        /// frame holds, and the rules that constrain it belong to the target type.
        /// </summary>
        public static bool TryValidate(ReadOnlySpan<byte> frame, out string? error)
        {
            return TryPeek(frame, out _, out error);
        }

        /// <summary>
        /// Log-friendly dump: header summary, type name resolved through <see cref="MessageCatalog"/>, then through the
        /// registration table for a dispatch-only registration (marked <c>(not a declared contract)</c>), and the first
        /// <c>32</c> payload bytes in hex. Malformed input yields one line saying why.
        /// </summary>
        public static string FormatDump(ReadOnlySpan<byte> frame)
        {
            if (!TryPeek(frame, out FrameHeader header, out string? error))
            {
                return "frame " + frame.Length + " byte(s) | unreadable: " + error;
            }

            // The category is printed as a number: the enum carries a CategoryMask alias for 0x0F, so ToString() would name
            // one nibble value "CategoryMask" instead of "Category15" depending on declaration order.
            string summary = "frame " + frame.Length + " byte(s) | kind " + header.Kind + " | category "
                + (byte)header.Category + " (0x" + ((byte)header.Category).ToString("X") + ")";
            if (header.MessageId.HasValue)
            {
                summary += " | messageId 0x" + header.MessageId.Value.ToString("X8") + " (" + ResolveTypeName(header) + ")";
            }
            else
            {
                summary += " | messageId none (NonId frame)";
            }

            if (header.PayloadOffset == MessageWireFormat.GenericIdHeaderSize)
            {
                summary += " | classId " + header.ClassId;
            }

            summary += " | payload " + header.PayloadLength + " byte(s) at " + header.PayloadOffset;

            if (header.PayloadLength == 0)
            {
                return summary + "\nhex (no payload)";
            }

            int preview = Math.Min(header.PayloadLength, DumpPreviewBytes);
            Span<char> hex = stackalloc char[preview * 3];
            int written = 0;
            for (int i = 0; i < preview; i++)
            {
                byte value = frame[header.PayloadOffset + i];
                hex[written++] = HexDigit(value >> 4);
                hex[written++] = HexDigit(value & 0x0F);
                if (i + 1 < preview)
                {
                    hex[written++] = ' ';
                }
            }

            string dump = summary + "\nhex " + new string(hex.Slice(0, written));
            if (header.PayloadLength > preview)
            {
                dump += " … (+" + (header.PayloadLength - preview) + " byte(s))";
            }

            return dump;
        }

        static string ResolveTypeName(FrameHeader header)
        {
            uint messageId = header.MessageId!.Value;
            string? declaredName = MessageCatalog.GetTypeName(messageId);
            if (declaredName is not null)
            {
                return declaredName;
            }

            // Registered but not declared (a hand-written RegisterType message, or a generic construction): dispatch works while
            // the catalog deliberately omits it (ADR-0010 §6), so the dump names it and says what it is not.
            bool genericFrame = header.PayloadOffset == MessageWireFormat.GenericIdHeaderSize;
            if (MessageSerializer.TryGetRegisteredType(messageId, out Type type)
                || (genericFrame && MessageSerializer.TryGetRegisteredGenericType(messageId, header.ClassId, out type)))
            {
                return (type.FullName ?? type.Name) + " (not a declared contract)";
            }

            return "unregistered";
        }

        static char HexDigit(int value)
        {
            return (char)(value < 10 ? '0' + value : 'A' + (value - 10));
        }
    }
}
