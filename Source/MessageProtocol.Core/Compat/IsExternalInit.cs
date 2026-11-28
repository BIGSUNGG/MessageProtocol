#if !NET6_0_OR_GREATER
// netstandard2.1 ships without IsExternalInit, which `init` accessors (and therefore readonly record structs) need.
// Internal and empty: it exists only to satisfy the compiler on the older target.
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }
}
#endif
