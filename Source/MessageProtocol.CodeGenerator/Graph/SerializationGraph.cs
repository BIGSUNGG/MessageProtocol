using MessageProtocol.CodeGenerator.Metadata;
using MessageProtocol.CodeGenerator.Reference;
using Microsoft.CodeAnalysis;

namespace MessageProtocol.CodeGenerator.Graph
{
    /// <summary>
    /// Collects every serializable type reachable from the root message by following members.
    /// class/struct types defined in source become nested-payload targets even without a message attribute.
    /// </summary>
    internal sealed class SerializationGraph
    {
        readonly AttributeReferences _references;
        readonly Dictionary<ITypeSymbol, SerializableTypeModel> _lookup;
        readonly HashSet<string> _usedHelperSuffixes;
        readonly SerializableTypeModel[] _reachableTypes;

        SerializationGraph(
            SerializableTypeModel rootType,
            AttributeReferences references,
            Dictionary<ITypeSymbol, SerializableTypeModel> lookup,
            HashSet<string> usedHelperSuffixes,
            SerializableTypeModel[] reachableTypes)
        {
            RootType = rootType;
            _references = references;
            _lookup = lookup;
            _usedHelperSuffixes = usedHelperSuffixes;
            _reachableTypes = reachableTypes;
        }

        public SerializableTypeModel RootType { get; }

        /// <summary>
        /// Returns reachable types in **ascending type-name order**. Previously the helper-method emission order rode
        /// on a BCL implementation detail via `Dictionary.Values` enumeration (.NET Dictionary enumerates in insertion
        /// order when nothing was removed, but that is not a documented contract — audit ledger LOW, 2026-09-08).
        /// Sorting stabilizes only the generated **text layout** — wire bytes are owned by member order
        /// (`TypeMetadata.GetWireMembers`) and remain unchanged. Helper suffixes are already fixed at graph-collection
        /// time and are independent of emission order.
        /// </summary>
        public IReadOnlyCollection<SerializableTypeModel> ReachableTypes => _reachableTypes;

        public static SerializationGraph Create(TypeMetadata rootType, AttributeReferences references)
        {
            var usedHelperSuffixes = new HashSet<string>();
            var rootModel = new SerializableTypeModel(rootType, SymbolNaming.MakeUniqueSuffix(rootType.Symbol, usedHelperSuffixes));
            var lookup = new Dictionary<ITypeSymbol, SerializableTypeModel>(SymbolEqualityComparer.Default)
            {
                [rootType.Symbol] = rootModel,
            };
            // Collect is an instance method, so collect into a temporary graph, then build the final graph with the sorted array.
            var collector = new SerializationGraph(rootModel, references, lookup, usedHelperSuffixes, Array.Empty<SerializableTypeModel>());
            collector.Collect(rootType);
            // Emission-order stabilization: sort by type name (KI-4 family — removes BCL Dictionary enumeration-order dependence).
            var sorted = lookup.Values
                .OrderBy(static model => model.TypeName, StringComparer.Ordinal)
                .ToArray();
            var graph = new SerializationGraph(rootModel, references, lookup, usedHelperSuffixes, sorted);
            graph.MarkNestingDepthGuards();
            return graph;
        }

        public bool IsMessageType(ITypeSymbol typeSymbol)
        {
            if (typeSymbol is not INamedTypeSymbol namedType)
            {
                return false;
            }

            return namedType.ContainAttribute(_references.MessageAttributeType);
        }

        public bool TryGetSerializableObjectType(ITypeSymbol typeSymbol, out SerializableTypeModel typeModel)
        {
            return _lookup.TryGetValue(typeSymbol, out typeModel);
        }

        /// <summary>Returns the element type of an array or List&lt;T&gt;/IList&lt;T&gt;.</summary>
        public static bool TryGetCollectionElementType(ITypeSymbol typeSymbol, out ITypeSymbol elementType)
        {
            if (typeSymbol is IArrayTypeSymbol arrayType)
            {
                elementType = arrayType.ElementType;
                return true;
            }

            if (typeSymbol is INamedTypeSymbol namedType && namedType.IsGenericType && namedType.ConstructedFrom.Arity == 1)
            {
                string genericTypeName = namedType.ConstructedFrom.ToDisplayString();
                // Ordinal: the default StartsWith is culture-sensitive, so classification would depend on CurrentCulture.
                if (genericTypeName.StartsWith("System.Collections.Generic.List<", System.StringComparison.Ordinal) ||
                    genericTypeName.StartsWith("System.Collections.Generic.IList<", System.StringComparison.Ordinal))
                {
                    elementType = namedType.TypeArguments[0];
                    return true;
                }
            }

            elementType = null!;
            return false;
        }

        /// <summary>
        /// Recognizes the concrete <c>Dictionary&lt;TKey,TValue&gt;</c> member type added in 3.4.0 (ADR-0012). Interface-typed
        /// dictionaries (<c>IDictionary&lt;,&gt;</c>/<c>IReadOnlyDictionary&lt;,&gt;</c>) stay unsupported with MSGPROT006: the write side
        /// would need a copy and the read side an instance, and neither has a defined wire contract yet.
        /// </summary>
        public static bool TryGetDictionaryTypes(ITypeSymbol typeSymbol, out ITypeSymbol keyType, out ITypeSymbol valueType)
        {
            if (typeSymbol is INamedTypeSymbol namedType
                && namedType.IsGenericType
                && namedType.ConstructedFrom.Arity == 2
                && namedType.ConstructedFrom.ToDisplayString() == "System.Collections.Generic.Dictionary<TKey, TValue>")
            {
                keyType = namedType.TypeArguments[0];
                valueType = namedType.TypeArguments[1];
                return true;
            }

            keyType = null!;
            valueType = null!;
            return false;
        }

        /// <summary>Recognizes the concrete <c>HashSet&lt;T&gt;</c> member type added in 3.4.0 (ADR-0012); <c>ISet&lt;T&gt;</c> stays unsupported.</summary>
        public static bool TryGetSetElementType(ITypeSymbol typeSymbol, out ITypeSymbol elementType)
        {
            if (typeSymbol is INamedTypeSymbol namedType
                && namedType.IsGenericType
                && namedType.ConstructedFrom.Arity == 1
                && namedType.ConstructedFrom.ToDisplayString() == "System.Collections.Generic.HashSet<T>")
            {
                elementType = namedType.TypeArguments[0];
                return true;
            }

            elementType = null!;
            return false;
        }

        /// <summary>Recognizes <c>T?</c> for a value type — <c>System.Nullable&lt;T&gt;</c> (ADR-0012). Nullable reference types are not nullable values.</summary>
        public static bool TryGetNullableUnderlying(ITypeSymbol typeSymbol, out ITypeSymbol underlying)
        {
            if (typeSymbol is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            {
                underlying = nullable.TypeArguments[0];
                return true;
            }

            underlying = null!;
            return false;
        }

        /// <summary>
        /// Whether a dictionary/set key can be ordered deterministically. The wire contract sorts entries by key, so a key
        /// type without <c>IComparable</c> has no defined order — rejecting it at build time is the only way to keep the
        /// bytes deterministic (MSGPROT022, ADR-0012).
        /// </summary>
        public static bool IsOrderableKey(ITypeSymbol typeSymbol)
        {
            if (TryGetNullableUnderlying(typeSymbol, out var underlying))
            {
                return IsOrderableKey(underlying);
            }

            if (typeSymbol.TypeKind == TypeKind.Enum)
            {
                return true;
            }

            switch (typeSymbol.SpecialType)
            {
                case SpecialType.System_Boolean:
                case SpecialType.System_Byte:
                case SpecialType.System_SByte:
                case SpecialType.System_Int16:
                case SpecialType.System_UInt16:
                case SpecialType.System_Int32:
                case SpecialType.System_UInt32:
                case SpecialType.System_Int64:
                case SpecialType.System_UInt64:
                case SpecialType.System_Single:
                case SpecialType.System_Double:
                case SpecialType.System_Decimal:
                case SpecialType.System_Char:
                case SpecialType.System_String:
                    return true;
                default:
                    break;
            }

            if (typeSymbol is not INamedTypeSymbol namedType)
            {
                return false;
            }

            foreach (var implemented in namedType.AllInterfaces)
            {
                if (implemented.OriginalDefinition.ContainingNamespace.ToDisplayString() != "System"
                    || implemented.OriginalDefinition.Name != "IComparable")
                {
                    continue;
                }

                // Non-generic IComparable orders anything against anything; IComparable<T> only orders the T it closes over.
                if (implemented.OriginalDefinition.Arity == 0)
                {
                    return true;
                }

                if (implemented.OriginalDefinition.Arity == 1
                    && SymbolEqualityComparer.Default.Equals(implemented.TypeArguments[0], typeSymbol))
                {
                    return true;
                }
            }

            return false;
        }

        void Collect(TypeMetadata typeMeta)
        {
            foreach (var member in TypeMetadata.GetWireMembers(typeMeta))
            {
                Collect(member.Type);
            }
        }

        /// <summary>
        /// Marks the value-type models that need the nesting-depth guard (Known-Issues KI-14).
        /// <para>
        /// A struct cannot contain itself directly, so the original analysis concluded a value-type payload can never recurse.
        /// It can, through a collection: <c>struct TreeNode { public TreeNode[] Children; }</c> makes every element read
        /// re-enter <c>__ReadPayload_TreeNode</c>, so an untrusted frame a few hundred KB long recursed without bound and killed
        /// the process with a stack overflow (uncatchable) instead of raising <c>InvalidDataException</c>. Only structs that can
        /// reach themselves need the guard, so a flat payload keeps its single helper call (no extra depth cost).
        /// </para>
        /// <para>
        /// Edges are value-type → value-type only. A cycle that passes through a class already crosses that class's Enter/Leave
        /// pair on the member-write path, so counting it here would only add guards (and depth) to flat payloads.
        /// </para>
        /// </summary>
        void MarkNestingDepthGuards()
        {
            var valueTypeModels = new List<SerializableTypeModel>();
            foreach (var model in _reachableTypes)
            {
                if (!model.IsReferenceType)
                {
                    valueTypeModels.Add(model);
                }
            }

            if (valueTypeModels.Count == 0)
            {
                return;
            }

            // _reachableTypes is already sorted by type name, so both the adjacency lists and the traversal below are deterministic.
            var adjacency = new Dictionary<SerializableTypeModel, List<SerializableTypeModel>>();
            foreach (var model in valueTypeModels)
            {
                var targets = new List<SerializableTypeModel>();
                foreach (var member in TypeMetadata.GetWireMembers(model.Metadata))
                {
                    CollectValueTypeTargets(member.Type, targets);
                }

                adjacency[model] = targets;
            }

            foreach (var model in valueTypeModels)
            {
                model.RequiresNestingDepthGuard = CanReachItself(model, adjacency);
            }
        }

        /// <summary>
        /// Collects every value-type model a member payload can re-enter, unwrapping nested collections
        /// (<c>List&lt;T[]&gt;</c> re-enters <c>T</c> exactly like <c>T[]</c> does) and, since 3.4.0, dictionaries, sets and
        /// nullable values — a struct can reach itself through any of them. Reference-type targets are skipped: they are
        /// already guarded by the emitter, so they are not edges.
        /// </summary>
        void CollectValueTypeTargets(ITypeSymbol typeSymbol, List<SerializableTypeModel> targets)
        {
            if (TryGetDictionaryTypes(typeSymbol, out var keyType, out var valueType))
            {
                CollectValueTypeTargets(keyType, targets);
                CollectValueTypeTargets(valueType, targets);
                return;
            }

            if (TryGetSetElementType(typeSymbol, out var setElementType))
            {
                CollectValueTypeTargets(setElementType, targets);
                return;
            }

            if (TryGetNullableUnderlying(typeSymbol, out var nullableUnderlying))
            {
                CollectValueTypeTargets(nullableUnderlying, targets);
                return;
            }

            if (TryGetCollectionElementType(typeSymbol, out var elementType))
            {
                CollectValueTypeTargets(elementType, targets);
                return;
            }

            if (_lookup.TryGetValue(typeSymbol, out var model) && !model.IsReferenceType && !targets.Contains(model))
            {
                targets.Add(model);
            }
        }

        /// <summary>Reachability check from a single origin — iterative, so a few dozen nodes per message cost no stack of their own.</summary>
        static bool CanReachItself(SerializableTypeModel origin, Dictionary<SerializableTypeModel, List<SerializableTypeModel>> adjacency)
        {
            var visited = new HashSet<SerializableTypeModel>();
            var pending = new Stack<SerializableTypeModel>();
            pending.Push(origin);

            while (pending.Count > 0)
            {
                if (!adjacency.TryGetValue(pending.Pop(), out var targets))
                {
                    continue;
                }

                foreach (var target in targets)
                {
                    if (ReferenceEquals(target, origin))
                    {
                        return true;
                    }

                    if (visited.Add(target))
                    {
                        pending.Push(target);
                    }
                }
            }

            return false;
        }

        void Collect(ITypeSymbol typeSymbol)
        {
            // 3.4.0 member types (ADR-0012): unwrap to the types whose payloads the frame actually carries, so nested
            // objects inside a Dictionary/HashSet/nullable reach the graph and their helpers are emitted.
            if (TryGetDictionaryTypes(typeSymbol, out var keyType, out var valueType))
            {
                Collect(keyType);
                Collect(valueType);
                return;
            }

            if (TryGetSetElementType(typeSymbol, out var setElementType))
            {
                Collect(setElementType);
                return;
            }

            if (TryGetNullableUnderlying(typeSymbol, out var nullableUnderlying))
            {
                Collect(nullableUnderlying);
                return;
            }

            if (TryGetCollectionElementType(typeSymbol, out var elementType))
            {
                Collect(elementType);
                return;
            }

            if (IsPrimitiveLike(typeSymbol))
            {
                return;
            }

            if (typeSymbol is not INamedTypeSymbol namedType || !IsSerializableObjectType(namedType))
            {
                return;
            }

            if (_lookup.ContainsKey(namedType))
            {
                return;
            }

            var typeModel = new SerializableTypeModel(new TypeMetadata(namedType, _references), SymbolNaming.MakeUniqueSuffix(namedType, _usedHelperSuffixes));
            _lookup[namedType] = typeModel;

            Collect(typeModel.Metadata);
        }

        static bool IsPrimitiveLike(ITypeSymbol typeSymbol)
        {
            if (typeSymbol.TypeKind == TypeKind.Enum)
            {
                return true;
            }

            switch (typeSymbol.SpecialType)
            {
                case SpecialType.System_Boolean:
                case SpecialType.System_Byte:
                case SpecialType.System_SByte:
                case SpecialType.System_Int16:
                case SpecialType.System_UInt16:
                case SpecialType.System_Int32:
                case SpecialType.System_UInt32:
                case SpecialType.System_Int64:
                case SpecialType.System_UInt64:
                case SpecialType.System_Single:
                case SpecialType.System_Double:
                case SpecialType.System_Decimal:
                case SpecialType.System_Char:
                case SpecialType.System_String:
                    return true;
                default:
                    return false;
            }
        }

        static bool IsSerializableObjectType(INamedTypeSymbol namedType)
        {
            if (namedType.TypeKind != TypeKind.Class &&
                namedType.TypeKind != TypeKind.Struct)
            {
                return false;
            }

            if (!namedType.Locations.Any(location => location.IsInSource))
            {
                return false;
            }

            if (namedType.IsAnonymousType)
            {
                return false;
            }

            // A tuple type's symbol carries the source location of its tuple syntax, so the in-source check above lets it
            // through. Tuples have no declared member names (only Item1…) and no place in a wire contract, so they stay
            // unsupported (MSGPROT006) even now that Nullable<T> is supported — the nullable branch would otherwise make
            // `(int A, string B)?` silently serializable as a two-field struct.
            if (namedType.IsTupleType)
            {
                return false;
            }

            // Deserialization creates instances via the default constructor — reference types without an accessible
            // parameterless constructor (abstract classes, positional records, etc.) are filtered out by per-member diagnostics.
            if (namedType.TypeKind == TypeKind.Class && !HasAccessibleParameterlessConstructor(namedType))
            {
                return false;
            }

            return true;
        }

        /// <summary>Generated code is placed inside the root message's partial class, so the constructor must be at least internal.</summary>
        static bool HasAccessibleParameterlessConstructor(INamedTypeSymbol namedType)
        {
            if (namedType.IsAbstract)
            {
                return false;
            }

            foreach (var constructor in namedType.InstanceConstructors)
            {
                if (constructor.Parameters.Length != 0)
                {
                    continue;
                }

                return constructor.DeclaredAccessibility == Accessibility.Public ||
                       constructor.DeclaredAccessibility == Accessibility.Internal;
            }

            return false;
        }
    }
}
