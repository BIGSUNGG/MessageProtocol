using MessageProtocol;

namespace MessageProtocol.Tests.Fixtures;

// ---------- MP-F08: collection and nullable member types (ADR-0012) ----------

// Every composite member shape the generator now accepts, in one root so the wire order and the nesting guards are
// exercised together: dictionary/set keys and values, a nullable value list, a List<T[]>, and collections of
// collections (a dictionary value that is an array, a list of dictionaries, a list of sets).
[Message(MessageKind.Standalone, 170)]
public partial class CollectionMemberMessage
{
    public Dictionary<int, string>? Map { get; set; }
    public Dictionary<string, int>? ByName { get; set; }
    public Dictionary<Level, int>? ByLevel { get; set; }
    public Dictionary<int, int[]>? ArraysByKey { get; set; }
    public HashSet<int>? Ids { get; set; }
    public HashSet<string>? Labels { get; set; }
    public List<int?>? Nullables { get; set; }
    public List<int[]>? Chunks { get; set; }
    public List<Dictionary<int, string>>? NestedMaps { get; set; }
    public List<HashSet<int>>? NestedSets { get; set; }
}

[Message(MessageKind.Standalone, 171)]
public partial class NullableMemberMessage
{
    public int? Count { get; set; }
    public long? Big { get; set; }
    public bool? Flag { get; set; }
    public Level? Level { get; set; }
    // A nullable value-type message: the tag wraps the nested-object helper call.
    public PointMessage? Point { get; set; }
    // Nullable *reference*: unchanged pre-3.4.0 behaviour, kept here as the control case.
    public string? Text { get; set; }
}

// Dictionary/set keys must be orderable so the wire order is deterministic (ADR-0012). A user struct implements
// IComparable<T> and is serialized as an in-graph struct, exactly like any other nested POCO.
public struct ComparableKey : IComparable<ComparableKey>
{
    public int Rank;

    public int CompareTo(ComparableKey other) => Rank.CompareTo(other.Rank);
}

[Message(MessageKind.Standalone, 172)]
public partial class ComparableKeyMessage
{
    public Dictionary<ComparableKey, int>? Ranks { get; set; }
    public HashSet<ComparableKey>? Keys { get; set; }
}

// Recursion through a dictionary value: the value-type nesting guard must wrap this helper call, and the read side
// must still fail on a hostile depth instead of overflowing the stack.
[Message(MessageKind.Standalone, 173)]
public partial struct SelfMapNode
{
    public int Id { get; set; }
    public Dictionary<int, SelfMapNode>? Children { get; set; }
}

[Message(MessageKind.Standalone, 175)]
public partial class DictionaryOnlyMessage
{
    public Dictionary<int, int>? Map { get; set; }
}

// Set-only root for the residual-buffer guard test: the mixed fixture would need four null members first, which couples
// the corruption test to the declaration order.
[Message(MessageKind.Standalone, 180)]
public partial class SetOnlyMessage
{
    public HashSet<int>? Values { get; set; }
}

// Nullable key: a 0 tag is legal wire content, but a dictionary key may not be null (ADR-0012 §4.4).
// Dictionary<TKey,TValue> constrains TKey to notnull, so the fixture itself is a CS8714 warning; the generator accepts the
// shape and this test pins the read-side rejection of a null key from a corrupt frame, so the warning is suppressed here.
#pragma warning disable CS8714
[Message(MessageKind.Standalone, 181)]
public partial class NullableKeyMessage
{
    public Dictionary<int?, int>? Map { get; set; }
}
#pragma warning restore CS8714

// [MessageIgnore] must keep excluding the new member shapes, and [MessageInclude] must keep pulling a private one in.
[Message(MessageKind.Standalone, 176)]
public partial class CompositeIgnoreMessage
{
    public int Id { get; set; }

    [MessageIgnore]
    public Dictionary<int, string>? IgnoredMap { get; set; }

    [MessageIgnore]
    public int? IgnoredNullable { get; set; }

    [MessageInclude]
    private HashSet<int>? _includedIds;

    // The public accessor is ignored so the private field above is the only member on the wire.
    [MessageIgnore]
    public HashSet<int>? IncludedIds
    {
        get => _includedIds;
        set => _includedIds = value;
    }
}

// String keys are the culture-sensitive trap: the wire order is StringComparer.Ordinal, never Comparer<string>.Default.
[Message(MessageKind.Standalone, 179)]
public partial class StringKeyMessage
{
    public Dictionary<string, int>? Map { get; set; }
}

// Two distinct keys that compare equal: the wire ordering cannot be made deterministic, so serialization fails loudly
// instead of emitting a frame that depends on insertion order.
public struct AmbiguousKey : IComparable<AmbiguousKey>
{
    public int Rank;
    public int Id;

    public int CompareTo(AmbiguousKey other) => Rank.CompareTo(other.Rank);
}

[Message(MessageKind.Standalone, 177)]
public partial class AmbiguousKeyMessage
{
    public Dictionary<AmbiguousKey, int>? Map { get; set; }
}

// ---------- MP-F09: opt-in varint encoding (ADR-0011) ----------

[Message(MessageKind.Standalone, 174)]
public partial class VarIntMessage
{
    [VarInt]
    public int Small { get; set; }

    [VarInt]
    public int Negative { get; set; }

    [VarInt]
    public uint Unsigned { get; set; }

    [VarInt]
    public long Long { get; set; }

    [VarInt]
    public ulong ULong { get; set; }

    // Control member: same type as Small, no attribute, so the frame pins fixed-width for unmarked members.
    public int Fixed { get; set; }
}

// Varint members inside a nested struct: the attribute is handled per member, so the payload helper inherits it.
[Message(MessageKind.Standalone, 178)]
public partial class VarIntNestedMessage
{
    public VarIntStruct Inner { get; set; }
}

public struct VarIntStruct
{
    [VarInt]
    public int Code { get; set; }
}
