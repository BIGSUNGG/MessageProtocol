using System;
using System.Collections.Generic;

namespace MessageProtocol.Serialize
{
    /// <summary>
    /// Read-only access to the registration tables for <see cref="MessageCatalog"/>. Kept internal: the public
    /// snapshot shape (<see cref="MessageContract"/>) is the contract, the raw tables are not.
    /// </summary>
    public static partial class MessageSerializer
    {
        internal static int RegisteredMessageIdCount => _registeredMessageIds.Count;

        /// <summary>Snapshot of the id → type registration table (enumeration of a concurrent dictionary is safe).</summary>
        internal static IEnumerable<KeyValuePair<uint, Type>> RegisteredMessages()
        {
            return _registeredMessageIds;
        }

        internal static bool IsMessageIdRegistered(uint messageId)
        {
            return _registeredMessageIds.ContainsKey(messageId);
        }

        internal static bool TryGetRegisteredType(uint messageId, out Type type)
        {
            if (_registeredMessageIds.TryGetValue(messageId, out Type? registered))
            {
                type = registered;
                return true;
            }

            type = null!;
            return false;
        }

        internal static bool TryGetRegisteredGenericType(uint messageId, uint classId, out Type type)
        {
            if (_registeredGenericIds.TryGetValue(GenericDispatchKey(messageId, classId), out Type? registered))
            {
                type = registered;
                return true;
            }

            type = null!;
            return false;
        }

        internal static uint GetRegisteredClassId(Type type)
        {
            return _genericClassIds.TryGetValue(type, out uint classId) ? classId : 0;
        }
    }
}
