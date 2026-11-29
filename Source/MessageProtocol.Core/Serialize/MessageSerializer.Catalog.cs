using System;
using System.Collections.Generic;

namespace MessageProtocol.Serialize
{
    /// <summary>
    /// Read-only access to the registration tables for <see cref="MessageCatalog"/>. Kept internal: the public
    /// snapshot shape (<see cref="MessageContract"/>) is the contract, the raw tables are not.
    /// </summary>
    /// <remarks>
    /// Every accessor takes the <see cref="ProtocolScope"/> it reads, so the catalog can answer for one protocol while a process
    /// hosts several. The parameterless default-scope readers exist for <see cref="MessageFrame"/>, whose frame inspection is
    /// about a single frame and not about which protocol it belongs to.
    /// </remarks>
    public static partial class MessageSerializer
    {
        internal static int RegisteredMessageIdCount => ProtocolScope.Default.RegisteredMessageIdCount;

        internal static int RegisteredMessageIdCountIn(ProtocolScope scope) => scope.RegisteredMessageIdCount;

        /// <summary>Snapshot of the id → type registration table (enumeration of a concurrent dictionary is safe).</summary>
        internal static IEnumerable<KeyValuePair<uint, Type>> RegisteredMessages()
        {
            return ProtocolScope.Default.RegisteredMessageIds;
        }

        /// <summary>Snapshot of a scope's id → type registration table.</summary>
        internal static IEnumerable<KeyValuePair<uint, Type>> RegisteredMessagesIn(ProtocolScope scope)
        {
            return scope.RegisteredMessageIds;
        }

        internal static bool IsMessageIdRegistered(uint messageId)
        {
            return ProtocolScope.Default.Contains(messageId);
        }

        internal static bool TryGetRegisteredType(uint messageId, out Type type)
        {
            return ProtocolScope.Default.TryGetRegisteredType(messageId, out type);
        }

        internal static bool TryGetRegisteredTypeIn(ProtocolScope scope, uint messageId, out Type type)
        {
            return scope.TryGetRegisteredType(messageId, out type);
        }

        internal static uint GetRegisteredClassIdIn(ProtocolScope scope, Type type)
        {
            return scope.GenericClassIds.TryGetValue(type, out uint classId) ? classId : 0;
        }
    }
}
