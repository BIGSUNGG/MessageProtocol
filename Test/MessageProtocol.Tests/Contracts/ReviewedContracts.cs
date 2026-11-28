using System.Reflection;
using MessageProtocol;

namespace MessageProtocol.Tests.Contracts
{
    /// <summary>
    /// The golden drift gate covers the contracts compiled into the shipped assemblies. Receive-side registration tests
    /// emit a protocol assembly with <see cref="Assembly.Load(byte[])"/> — those types report an empty
    /// <see cref="Assembly.Location"/> — and registering one adds it to the process-wide catalog, so comparing
    /// "whatever is registered right now" would make the gate depend on which test ran first.
    /// </summary>
    internal static class ReviewedContracts
    {
        public static IReadOnlyList<MessageContract> Filter(IReadOnlyList<MessageContract> contracts)
            => contracts.Where(IsCompiledContract).ToList();

        static bool IsCompiledContract(MessageContract contract)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type? type = assembly.GetType(contract.TypeName, throwOnError: false);
                if (type is not null)
                {
                    return !string.IsNullOrEmpty(type.Assembly.Location);
                }
            }

            return false;
        }
    }
}
