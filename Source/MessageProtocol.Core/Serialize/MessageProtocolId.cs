using System;

namespace MessageProtocol.Serialize
{
    /// <summary>
    /// Identity of one message protocol — the namespace a <see cref="ProtocolScope"/> registers and dispatches in.
    /// </summary>
    /// <remarks>
    /// A protocol id is a plain ordinal string, compared exactly (<see cref="StringComparer.Ordinal"/>): two assemblies that
    /// declare the same id share a scope, so a protocol id is a wire-visible contract between peers even though it never
    /// travels inside a frame (ADR-0013).
    /// <para>
    /// This is a class, not a struct, on purpose: <c>default(MessageProtocolId)</c> would carry no value at all, and an id that
    /// silently equals nothing would turn a missing argument into a lookup in an unnamed scope.
    /// </para>
    /// </remarks>
    public sealed class MessageProtocolId : IEquatable<MessageProtocolId>
    {
        /// <summary>The scope every existing message uses. Its registrations are the process-wide tables of earlier versions.</summary>
        public static MessageProtocolId Default { get; } = new("default");

        /// <param name="value">Protocol name, for example <c>"billing"</c>. Must not be null, empty, or whitespace.</param>
        /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentException"><paramref name="value"/> is empty or whitespace.</exception>
        public MessageProtocolId(string value)
        {
            if (value is null) throw new ArgumentNullException(nameof(value));
            if (value.Trim().Length == 0)
            {
                throw new ArgumentException("A protocol id must not be empty or whitespace.", nameof(value));
            }

            Value = value;
        }

        /// <summary>The protocol name this id was created with, exactly as supplied.</summary>
        public string Value { get; }

        public bool Equals(MessageProtocolId? other)
        {
            return other is not null && string.Equals(Value, other.Value, StringComparison.Ordinal);
        }

        public override bool Equals(object? obj)
        {
            return Equals(obj as MessageProtocolId);
        }

        public override int GetHashCode()
        {
            return StringComparer.Ordinal.GetHashCode(Value);
        }

        public override string ToString()
        {
            return Value;
        }

        public static bool operator ==(MessageProtocolId? left, MessageProtocolId? right)
        {
            return left is null ? right is null : left.Equals(right);
        }

        public static bool operator !=(MessageProtocolId? left, MessageProtocolId? right)
        {
            return !(left == right);
        }
    }
}
