using System;

namespace MessageProtocol
{
#if MESSAGE_PROTOCOL_CODE_GENERATOR
    internal static class MessageWireFormat
#else
    /// <summary>Header and MessageId composition rules. Single source shared by the runtime and the code generator.</summary>
    public static class MessageWireFormat
#endif
    {
        public const int NonIdHeaderSize = 1;
        public const int IdHeaderSize = 4;
        /// <summary>Generic message header: 1 header byte + 3 MessageId bytes + 3 construction type ID bytes.</summary>
        public const int GenericIdHeaderSize = 7;
        public const int NullSizedPayloadLength = -1;
        public const int DefaultStreamCapacity = 256;

        public const byte NibbleMask = 0x0F;
        public const uint MessageIdValueMask = 0x00FF_FFFF;

        /// <summary>Composes the first header byte from flags (upper nibble) + category (lower nibble).</summary>
        public static byte ComposeHeaderByte(MessageFlag flags, byte category)
        {
            return (byte)((((byte)flags) & NibbleMask) << 4 | (category & NibbleMask));
        }

        /// <summary>Composes a MessageId from a header byte + 24-bit ID value.</summary>
        public static uint ComposeMessageId(MessageFlag flags, byte category, uint messageIdValue)
        {
            return ((uint)ComposeHeaderByte(flags, category) << 24) | (messageIdValue & MessageIdValueMask);
        }

        public static MessageFlag GetFlags(byte headerByte)
        {
            return (MessageFlag)((headerByte >> 4) & NibbleMask);
        }

        public static byte GetCategory(byte headerByte)
        {
            return (byte)(headerByte & NibbleMask);
        }

        /// <summary>Whether a 3-byte ID value follows the header.</summary>
        public static bool HasEmbeddedMessageId(byte headerByte)
        {
            return (GetFlags(headerByte) & MessageFlag.NonIdMessage) == 0;
        }

        /// <summary>Whether this is a generic message header (flag nibble 0 is reserved). Three construction type ID bytes follow the header.</summary>
        public static bool IsGenericMessage(byte headerByte)
        {
            return GetFlags(headerByte) == MessageFlag.Generic;
        }

        /// <summary>
        /// Maps a header flag nibble to the declared kind. False for nibbles that are not a single defined kind (2^4 - 5
        /// combinations) — those never come from this library, so every caller treats them as a forged header.
        /// The generic nibble is 0 (reserved) and a generic construction is a standalone message on the wire.
        /// </summary>
        public static bool TryDecodeKind(MessageFlag flags, out MessageKind kind)
        {
            switch (flags)
            {
                case MessageFlag.NonIdMessage: kind = MessageKind.NonId; return true;
                case MessageFlag.Parent: kind = MessageKind.Parent; return true;
                case MessageFlag.Child: kind = MessageKind.Child; return true;
                case MessageFlag.Standalone: kind = MessageKind.Standalone; return true;
                case MessageFlag.Generic: kind = MessageKind.Standalone; return true;
                default: kind = MessageKind.Automatic; return false;
            }
        }

        /// <summary>Inverse of <see cref="ComposeHeaderByte"/>'s flag nibble: header byte to declared kind, no exceptions.</summary>
        public static bool TryReadKind(ReadOnlySpan<byte> frame, out MessageKind kind)
        {
            if (frame.Length < NonIdHeaderSize)
            {
                kind = MessageKind.Automatic;
                return false;
            }

            return TryDecodeKind(GetFlags(frame[0]), out kind);
        }

        /// <summary>
        /// Header byte's category nibble, no exceptions. False only when the frame has no header byte. The nibble is
        /// returned raw because this file compiles into the code generator too, where the category enum does not exist.
        /// </summary>
        public static bool TryReadCategory(ReadOnlySpan<byte> frame, out byte category)
        {
            if (frame.Length < NonIdHeaderSize)
            {
                category = 0;
                return false;
            }

            category = GetCategory(frame[0]);
            return true;
        }

        /// <summary>
        /// Reads the MessageId (header byte + 3 big-endian ID bytes) out of a frame. False when the header has no embedded
        /// ID (NonId) or the frame is shorter than <see cref="IdHeaderSize"/> — a missing ID is reported, never invented
        /// from absent bytes. No exceptions.
        /// </summary>
        public static bool TryReadMessageId(ReadOnlySpan<byte> frame, out uint messageId)
        {
            if (frame.Length < IdHeaderSize || !HasEmbeddedMessageId(frame[0]))
            {
                messageId = 0;
                return false;
            }

            messageId = ComposeMessageId(GetFlags(frame[0]), GetCategory(frame[0]), ReadIdValue(frame, 1));
            return true;
        }

        /// <summary>
        /// Reads the construction ClassId out of a generic frame. False for non-generic headers and for frames shorter than
        /// <see cref="GenericIdHeaderSize"/>. No exceptions.
        /// </summary>
        public static bool TryReadClassId(ReadOnlySpan<byte> frame, out uint classId)
        {
            if (frame.Length < GenericIdHeaderSize || !IsGenericMessage(frame[0]))
            {
                classId = 0;
                return false;
            }

            classId = ReadIdValue(frame, IdHeaderSize);
            return true;
        }

        /// <summary>
        /// Decodes a whole frame header in one step: the shared entry point for frame inspection and for anything else that
        /// needs "which message is this, and where does its payload start" without knowing the expected type. Reports why it
        /// failed instead of throwing (the guarded entry points throw their own exception types from the same decode).
        /// </summary>
        public static bool TryReadHeader(
            ReadOnlySpan<byte> frame,
            out uint messageId,
            out uint classId,
            out MessageKind kind,
            out byte category,
            out int headerSize,
            out bool isGeneric,
            out string? error)
        {
            messageId = 0;
            classId = 0;
            kind = MessageKind.Automatic;
            category = 0;
            headerSize = 0;
            isGeneric = false;

            if (frame.Length < NonIdHeaderSize)
            {
                error = "Frame is empty; a message frame needs at least a header byte.";
                return false;
            }

            byte headerByte = frame[0];
            MessageFlag flags = GetFlags(headerByte);
            if (!TryDecodeKind(flags, out kind))
            {
                error = "Header byte 0x" + headerByte.ToString("X2") + " carries flag nibble 0x" + flags.ToString("X")
                    + ", which is not a single defined message kind.";
                return false;
            }

            category = GetCategory(headerByte);
            isGeneric = IsGenericMessage(headerByte);
            headerSize = !HasEmbeddedMessageId(headerByte) ? NonIdHeaderSize
                : isGeneric ? GenericIdHeaderSize
                : IdHeaderSize;

            if (frame.Length < headerSize)
            {
                error = "Frame is " + frame.Length + " byte(s) but its header needs " + headerSize
                    + (isGeneric ? " (1 header byte + MessageId + ClassId)." : " (1 header byte + MessageId).");
                return false;
            }

            if (HasEmbeddedMessageId(headerByte))
            {
                messageId = ComposeMessageId(flags, GetCategory(headerByte), ReadIdValue(frame, 1));
            }

            if (isGeneric)
            {
                classId = ReadIdValue(frame, IdHeaderSize);
            }

            error = null;
            return true;
        }

        static uint ReadIdValue(ReadOnlySpan<byte> frame, int offset)
        {
            return (uint)frame[offset] << 16 | (uint)frame[offset + 1] << 8 | frame[offset + 2];
        }
    }
}
