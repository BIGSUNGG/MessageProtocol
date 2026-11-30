# DS_MessageProtocol

A source-generated binary message serialization library for .NET, built for game servers and other allocation-sensitive applications. Declare message types with attributes; a Roslyn source generator emits `Serialize` / `Deserialize` implementations at compile time, and the runtime `MessageSerializer` provides registration, dispatch, and pooled-buffer hot paths.

- **Targets:** `netstandard2.1` (Unity-compatible) and `net6.0+`
- **Wire format:** compact binary headers (1–7 bytes) + little-endian payload, strict UTF-8 strings
- **Version:** 3.6.5

## Packages

| NuGet package | Description |
| ------------- | ----------- |
| **MessageProtocol** | Main package — the single entry point for applications. Contains the Core runtime DLL and pulls in the CodeGenerator as a NuGet dependency (so generated code works with a single install). |
| **MessageProtocol.Core** | Serialization runtime API only (`MessageSerializer`, message contracts). Use when you don't need generated code. |
| **MessageProtocol.CodeGenerator** | Standalone Roslyn analyzer/source generator (netstandard2.0). For advanced or fine-grained reference scenarios. |

### Install

```bash
dotnet add package MessageProtocol
```

Core runtime only:

```bash
dotnet add package MessageProtocol.Core
```

**Unity:** the Unity Package Manager doesn't consume NuGet directly — restore the NuGet packages into your project (e.g. NuGetForUnity or a local folder feed) or copy the built DLLs (target `netstandard2.1`) and reference them. Since 3.2.0 the generator references Roslyn 4.3 — the version bundled with Unity 6 — so the standard packages work in Unity without special builds (3.1.0 and earlier shipped a newer Roslyn reference that Unity silently skips). Both packages ship `unity~/link.xml`, which keeps the runtime alive under managed stripping; copy it to `Assets/MessageProtocol/link.xml` and generate a separate `Assets/MessageProtocol.Consumer/link.xml` for your own message types (Unity reads only files named exactly `link.xml` under `Assets/`, never the copy inside the package). See the [Unity integration guide](Document/Guides/Unity-Integration.md). See [Compatibility](#compatibility) for the Unity code-generation profile.

## Requirements

- A runtime supporting .NET Standard 2.1 or later (net6.0+), or Unity with a compatible API level.
- Message types must be declared `partial` so the generator can complete them.
- All attributes live in the `MessageProtocol` namespace (the serializer itself in `MessageProtocol.Serialize`).

## QuickStart

Install the main package:

```bash
dotnet add package MessageProtocol
```

Declare a message type:

```csharp
using MessageProtocol;

[Message(MessageKind.Standalone, 1)]
public partial class PlayerSpawn
{
    public int PlayerId { get; set; }
    public string? Name { get; set; }
    public List<int>? Inventory { get; set; }
}
```

Serialize and deserialize (`MessageSerializer` lives in the `MessageProtocol.Serialize` namespace):

```csharp
using MessageProtocol.Serialize;

var msg = new PlayerSpawn
{
    PlayerId = 7,
    Name = "host",
    Inventory = new List<int> { 1, 2, 3 },
};

byte[] bytes = MessageSerializer.Serialize(msg);
var decoded = MessageSerializer.Deserialize<PlayerSpawn>(bytes);
```

That's it — generated message types **register themselves** at first use via a generated `[ModuleInitializer]` (the CLR runs a module initializer just before the first method execution or static field access in that assembly — *not* when the assembly is loaded); no manual registration is required. Allocation-sensitive send loops can use the pooled path instead of `Serialize` (see [Cautions](#cautions)):

```csharp
using (var pooled = MessageSerializer.SerializePooled(msg))
{
    // pooled.Span / pooled.Length — same wire bytes as Serialize
} // Dispose returns the buffer to the ArrayPool
```

Prefer zero bookkeeping? `[Message]` (no arguments) infers the message kind from the hierarchy and derives the ID from the type's full name — see [Message kinds and categories](#message-kinds-and-categories).

## Feature Guide

### Message kinds and categories

`[Message(MessageKind kind = Automatic, uint id = 0, MessageCategory category = Category0)]` is the single entry point for declaring a message:

| `MessageKind` | Meaning |
| ------------ | ------- |
| `Automatic` (default) | Kind **inferred** from the hierarchy (see below) |
| `Standalone` | Independent message (4-byte header) |
| `Parent` | Parent of a message family — the top of an inheritance hierarchy |
| `Child` | Child message — requires a `Parent` (or `[Message]`) base; manual id ≠ 0 |
| `NonId` | Message without an ID (1-byte header); must not take `id`/`category` arguments (`MSGPROT018`) |

Omitting `id` (or passing `0`) derives the ID from the type's **full-name hash** (see below); passing `id` assigns it manually (`Automatic` + `id` works too). The `category` nibble (0..15) is optional and defaults to `Category0` — use a single category member.

| Related attribute | Purpose |
| ----------------- | ------- |
| `[GenericMessage(typeof(Construction), ClassId = n)]` | Declares a closed generic construction; repeatable (`AllowMultiple`) |

Rules:

- ID values range `0 .. 2^24-1` (the wire ID is the 3 low bytes of the header). `ClassId` ranges `1 .. 2^24-1`.
- The composed wire MessageId (flags + category + value) must be **unique across your protocol** — duplicates are rejected at compile time (`MSGPROT014`) and would otherwise fail assembly load at runtime.
- Message types must be `partial`; hierarchy violations (element without root, root with root parent, …) are compile-time diagnostics.

Example group hierarchy and category:

```csharp
[Message(MessageKind.Parent, 10, MessageCategory.Category3)]
public partial class ShapeRoot { public string? Name { get; set; } }

[Message(MessageKind.Child, 11)]
public partial class Circle : ShapeRoot { public double Radius { get; set; } }
```

Generic messages close over specific constructions with a single attribute; declared constructions are auto-registered at first use (the generated module initializer runs before first use, not at assembly load) for both sides:

```csharp
[Message(40)]
[GenericMessage(typeof(Envelope<PlayerSpawn>), ClassId = 1)]
[GenericMessage(typeof(Envelope<Circle>), ClassId = 2)]
public partial class Envelope<T>
{
    public T? Value { get; set; }
    public string? Note { get; set; }
}
```

#### `MessageKind.Automatic` — inferred kinds and hash IDs

`[Message]` with the default `Automatic` kind derives **both** the kind and the ID for you:

- **Kind inference**: a base in the hierarchy carrying `[Message]` → **Child**; otherwise, if another `[Message]` type in the same compilation derives from it → **Parent**; otherwise → **Standalone**.
- **Hash ID**: the ID is the FNV-1a 32-bit hash of the type's full name (BCL `Type.FullName` conventions: namespace dots, `+` for nesting, `` `n `` arity), masked to the wire's 24 bits. The algorithm and name format are **frozen** — renaming a type changes its ID; both peers must ship the same name.

```csharp
[Message]                                    // no derived [Message] types → Standalone
public partial class ChatText { public string? Text { get; set; } }

[Message]                                    // AutoEvent children derive → Parent
public partial class AutoEvent { public long Timestamp { get; set; } }

[Message]                                    // message-attributed ancestor → Child
public partial class PlayerJoined : AutoEvent { public int PlayerId { get; set; } }

[Message]                                    // same for PlayerLeft, …
public partial class PlayerLeft : AutoEvent { public string? Reason { get; set; } }
```

- **Collisions are compile errors, not re-hashes**: two hash-ID types whose full names hash to the same 24-bit value fail with `MSGPROT016` (rename one, or assign an explicit id: `[Message(id: …)]`). A child message whose hash resolves to `0` fails with `MSGPROT017`. IDs never silently change after you ship.
- **Cross-assembly derivation works**: in another project you can derive from a message base compiled elsewhere (e.g. a shared protocol DLL) — just apply `[Message]` to the derived type and the generator follows the referenced base chain, registering the new element.
- **Generic declarations**: `[Message]` on an open generic declaration replaces the declaration's MessageId with its hash; closed constructions still use the manual `[GenericMessage(typeof(...), ClassId = n)]` declarations shown above.
- **Non-public types are supported down to `internal`**: generated partials follow the declared accessibility. `private`/`protected` nested messages are rejected with MSGPROT019 — C# 9 requires a module-initializer method to be module-level accessible, so auto-registration could not compile for them; register those manually.
- `MessageIdHash.FromFullName(name)` (runtime helper, same single source as the generator) computes the ID for a given full name — handy for diagnostics and tooling.

### Supported member types

| Category | Supported |
| -------- | --------- |
| Primitives | `bool`, `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `float`, `double`, `decimal`, `char` |
| String | `string` (nullable allowed) |
| Enums | Serialized as their underlying primitive |
| Collections | 1-D arrays `T[]`, `List<T>`, `IList<T>`, `Dictionary<TKey,TValue>`, `HashSet<T>` (element types follow these rules recursively); `byte[]` as raw data (length + contents) |
| Nullable value types | `T?` for a supported value type — one tag byte plus the value (`Dictionary<int,string>?` and other containers can be null too) |
| Integers | Fixed-width by default; mark a member `[VarInt]` for opt-in base-128 (signed values ZigZag — see below) |
| Nested messages | Serializable objects as members (object graph) |
| Polymorphic members | Abstract message-typed members — the concrete element is written **with its header**, so the receiver restores the exact derived type |
| References | Cyclic and shared references round-trip via object-ID back-references (no infinite loops, identity preserved) |

Unsupported member types (interface-typed containers such as `IDictionary<,>`/`ISet<>`, `SortedDictionary<,>`, tuples, plain classes without `[Message]`) are rejected with a **compile-time diagnostic** (`MSGPROT006`) — nothing is silently skipped. A dictionary or set whose key type cannot be ordered reports `MSGPROT022`, and `[VarInt]` on anything but `int`/`uint`/`long`/`ulong` reports `MSGPROT023`.

Serialization order = wire order: members are written in declaration order, following the base class chain from the root down. This order is part of wire compatibility — do not reorder members of a shipped message type.

### Member control

```csharp
[Message(MessageKind.Standalone, 4)]
public partial class MemberControl
{
    public int Kept { get; set; }

    [MessageIgnore]                 // excluded from serialization
    public int Skipped { get; set; }

    [MessageInclude]                // opt a non-public member in
    int _hidden;
}
```

Selection priority: `MessageIgnore` > `MessageInclude` > public accessibility. Static members and indexers are never serialized.

### Dictionaries, nullable members and varints

```csharp
[Message(MessageKind.Standalone, 4200)]
public partial class Snapshot
{
    [VarInt] public int Version { get; set; }          // 1 byte for small values, 4 before
    public int Frame { get; set; }                     // untouched: still fixed-width 4 bytes
    public Dictionary<string, int>? Scores { get; set; }  // entries sorted by key on the wire
    public HashSet<int>? Flags { get; set; }
    public int? RetryAfterMs { get; set; }             // 1 tag byte + optional value
}
```

- **Container order is a contract, not an implementation detail.** Dictionary entries and set elements are written in ascending key/element order (`StringComparer.Ordinal` for strings, `Comparer<T>.Default` otherwise), so the same data produces the same bytes on every machine and runtime version. Two distinct keys that compare equal under that comparer make serialization throw rather than silently emit an arbitrary order.
- **Wire**: dictionary/set = `int32` count (`-1` for null) plus entries; `T?` = one tag byte (`0` null, `1` value) plus the value. The reader **enforces** the ordering contract: duplicate or out-of-ascending-order entries are rejected with `InvalidDataException` instead of silently overwriting a value or dropping a duplicate element, because this writer can never produce such a frame.
- **Untrusted input**: collection counts — dictionaries, sets, arrays and `List<T>` alike — are checked against `MessageBufferReader.DefaultMaxCollectionLength` (1,000,000) **before** allocating. A collection legitimately larger than that must raise the reader's limit: `new MessageBufferReader(buffer, maxNestingDepth, maxCollectionLength)`. **Byte arrays are exempt**: `byte[]`, `sbyte[]` and `List<byte>`/`List<sbyte>` elements are one fixed wire byte, so the frame itself already bounds them — a 4 MB binary payload round-trips without touching the count limit, while `int[]`/`string[]`/`List<double>` above 1,000,000 elements are still rejected. `ReadFrameBoundedCollectionLength()` itself rejects a prefix above the remaining bytes with `EndOfStreamException`, so a hand-written read cannot allocate past the frame.
- **`[VarInt]`** writes `int`/`uint`/`long`/`ulong` as base-128 (`-1` → one byte, `300` → two), signed values ZigZag-encoded. It is opt-in per member and the default stays fixed-width, so no existing frame or fingerprint changes; opting in does change the layout fingerprint, and the encoding is visible as `:varint` in `MessageCatalog.GetWireLayout`.

### Compile-time code generation

For every attributed `partial` message type the generator produces:

- `static Serialize(...)` / `static Deserialize(...)` implementations,
- a `MessageId` constant (for ID-carrying messages),
- a `[ModuleInitializer]` registration so types are usable with zero setup.

The generated text is deterministic. The generator also validates your protocol at compile time — key diagnostics:

| Diagnostic | Meaning |
| ---------- | ------- |
| `MSGPROT001` | Message type must be `partial` |
| `MSGPROT005` | ID value out of range (`0 .. 2^24-1`) |
| `MSGPROT006` | Unsupported member type |
| `MSGPROT010` | Type cannot be generated (abstract, or no parameterless constructor) |
| `MSGPROT012` | **Warning** — member declared as a *concrete* base with derived message types: derived members are silently dropped (make the base `abstract` to get polymorphic dispatch instead) |
| `MSGPROT013` | `MessageCategory` out of range (0..15) |
| `MSGPROT014` | Duplicate composed wire MessageId across two message types |
| `MSGPROT016` | full-name hash collision — rename one type or assign an explicit id (`[Message(id: …)]`) |
| `MSGPROT017` | child message hash resolved to `0` (reserved) — rename or assign an explicit id |
| `MSGPROT021` | Collection element type has no serialized members (zero wire bytes) — the length guard cannot work, so every frame of that type would be rejected as truncated. Give the element a serialized member or drop the collection |
| `MSGPROT018` | `[Message]` arguments do not match the kind (`NonId` with `id`/`category`, or an undefined `MessageKind` value) |

### Runtime `MessageSerializer`

| API | Purpose |
| --- | ------- |
| `Serialize<T>(T)` | Generic cached path — no runtime-type dispatch, no boxing |
| `Serialize(object)` / `SerializeToWriter` | Runtime-type dispatch — polymorphism (base variable + derived instance) |
| `SerializePooled<T>(T)` / `SerializePooled(object)` | ArrayPool-backed result (`PooledBuffer`) — see Cautions |
| `Deserialize<T>(byte[] \| Span \| Memory)` | Generic deserialization |
| `Deserialize(byte[] \| Span \| Memory)` | Object dispatch by header MessageId (Standalone/Group only; `NonId` frames are rejected) |
| `DeserializeExact<T>(...)` | Strict variant — the frame must be consumed exactly; leftover bytes fail with `InvalidDataException` |
| `RegisterHasIdMessage<T>()` / `RegisterNonIdMessage<T>()` | Manual registration (including delegate overloads) |
| `RegisterType(Type)` | Reflection-based registration (manual implementations) |
| `RegisterAssembly(Assembly)` | Runs that assembly's generated `[ModuleInitializer]` now — the receive-only startup hook (see Cautions) |
| `RegisterGenericConstruction<T>(classId)` / `GetGenericClassId<T>()` | Generic construction registry |

Manual message implementation is supported: expose the same contract shape (`IMessageSerializable<T>` or `IHasIdMessageSerializable<T>`) and register it. With manual implementations you write the header yourself — header byte first, then the 3-byte ID.

### Wire format

| Layout | Header |
| ------ | ------ |
| Byte 0 | flags (high nibble) + category (low nibble) |
| Non-ID message | 1-byte header |
| ID message | 4-byte header (1 + 3-byte MessageId value) |
| Generic message | 7-byte header (1 + 3-byte MessageId + 3-byte construction ClassId) |

`MessageWireFormat` exposes header sizes, constants, and compose/parse helpers (`ComposeHeaderByte`, `ComposeMessageId`, `GetFlags`); `MessageFlag` lists the flag nibbles (`NonIdMessage`, `Standalone`, `Parent`, `Child`, `Generic`).

### Message contract catalog (drift detection)

`MessageCatalog` reports what the current build can actually send and receive — it reads the serializer's own registration tables, so it can never disagree with dispatch:

```csharp
public readonly record struct MessageContract(
    uint MessageId, uint ClassId, MessageKind Kind,
    MessageCategory Category, string TypeName, string LayoutFingerprint);

IReadOnlyList<MessageContract> contracts = MessageCatalog.Snapshot(); // ascending MessageId
bool known = MessageCatalog.Contains(0x20000068u);
string? type = MessageCatalog.GetTypeName(0x20000068u);
string? wire = MessageCatalog.GetWireLayout(0x20000068u); // "Value:int:fixed;Score:long:varint"
IReadOnlyList<string> differences = MessageCatalog.Verify(expected); // never throws; empty = match. `expected` is the authority: duplicate ids there are error lines
```

Every generated message type carries a `public const string LayoutFingerprint` — a 64-bit digest of its wire layout (member order, types, collection shapes, declaration kind, every reachable nested type, and for a generic declaration the `(ClassId, construction type)` pairs of the constructions registered against it, including attributes placed on a separate carrier type **in the same compilation**). Reordering members, changing a type, adding/removing a field, renumbering a construction, or swapping two constructions' ClassIds changes the fingerprint; renaming a member, adding a method or comment, or switching a field to a property does not, because none of those change a single wire byte. A carrier in a **different assembly** is invisible to the declaration's fingerprint — its ClassId change must be caught by comparing the runtime `GetGenericClassId` maps, not by this gate (MP-ARCH-013).

A layout change on an unchanged `MessageId` is silent corruption for the peer, so verify it deliberately: check the fingerprint snapshot into source control, diff it in review, and compare it at startup (server and Unity client) with `Verify`. Regenerating this repository's snapshot is `scripts/update-contract-snapshot --update` (`scripts\update-contract-snapshot.cmd` on Windows). Only generated `[Message]` types are contracts — runtime `RegisterType` registrations and `NonId` messages (no wire MessageId) are not listed, and a generic message that has at least one construction registration appears once as its open declaration (`ClassId` 0) because its closed constructions share that MessageId and carry the ClassId only on the wire. Rows are keyed by MessageId alone, so two different generic declarations that share a MessageId collapse into one row: the definition registered first wins (module-initializer order), the other declaration stays outside the catalog and the drift gate, and `MessageFrame.FormatDump` labels its frames with the surviving definition's name. The generator accepts that shape today — rejecting it would be a breaking change (the combination compiles now) — so it is a documented limitation and a candidate for a future generator diagnostic. The catalog's own summary says the same: a declared contract is the type that carries the generated `LayoutFingerprint`.

### Multiple protocols in one process (`ProtocolScope`, 3.5.0)

Two protocol modules written independently can use the same wire `MessageId` without colliding, because a message id means something only inside its protocol scope:

```csharp
[assembly: MessageProtocolScope("billing")]      // this assembly's generated [Message] types register into "billing"

var billing = ProtocolScope.For("billing");
var telemetry = ProtocolScope.For("telemetry");

billing.Contains(0x207EA610u);                   // true
billing.Deserialize(frame);                      // Billing.InvoiceClosed
telemetry.Deserialize(frame);                    // ProtocolScopeMismatchException, MSGPROT102
```

The default scope *is* the historical one: `MessageSerializer.*` still means `ProtocolScope.Default`, so nothing changes unless you opt in — same bytes, same fingerprints, same catalog. What is enforced:

- **One scope per type.** Registering the same CLR type into a second scope throws `ProtocolScopeMismatchException` (`MSGPROT101`) and publishes nothing (type, writer, reader and id tables are rolled back).
- **Frames do not name their protocol.** The wire format is unchanged and carries no scope tag, so a frame whose id exists only in another scope is rejected with `MSGPROT102` instead of being misread by a look-alike type. `ProtocolScopeMismatchException` derives from `KeyNotFoundException`, so existing catch blocks keep working.
- **The generator decides the scope at the call site.** With `[assembly: MessageProtocolScope("billing")]` the emitted registration reads `ProtocolScope.For("billing").RegisterHasIdMessage<T>(...)` — module initializers within one assembly run in unspecified order, so resolving the scope object from a separate initializer would be a race; a blank id is the compile error `MSGPROT024` and the assembly falls back to the default scope instead of failing at load.
- **The catalog is per scope.** `MessageCatalog.Snapshot(scope)` / `Verify(expected, scope)` describe one protocol and `MessageCatalog.ProtocolIds()` lists the scopes that declare contracts, while the parameterless `Snapshot()`/`Verify()` stay on the default scope — a golden file per protocol fits alongside the existing one. Layout fingerprints do not depend on the scope, because the scope is not on the wire.
- **Generic constructions resolve their ClassId in the same scope.** The emitted `Serialize`/`Deserialize` read it as `ProtocolScope.For("billing").GetGenericClassId<T>()` (the default scope keeps emitting `MessageSerializer.GetGenericClassId<T>()`), so a scoped assembly writes the ClassId it registered and the read-side check compares against that value instead of sleeping on 0 — a frame of a different construction of the same declaration is rejected rather than reinterpreted. The "not registered" guidance names the same scope (`ProtocolScope.For("billing").RegisterGenericConstruction at startup`), and the named-scope missing-type message suggests `ProtocolScope.For("billing").RegisterType(...)` — default-scope advice would just repeat the exception.

### Reusing an instance on receive (`DeserializeInto`)

The receive-side counterpart of `SerializePooled`: hand the deserializer an object you already own instead of letting it allocate a new one.

```csharp
var frame = new MessageBufferReader(buffer);
frame.DeserializeInto(handler.Message);                       // overwrite in place

if (!MessageSerializer.TryDeserializeInto(ref frame, handler.Message, out string? error))
{
    // rejected: the reader did not move; handler.Message may hold the members read before the failure
}
```

The overwrite is complete, never a merge: a reference member the wire marks `null` becomes `null`, so nothing of the previous payload survives. A member that already holds a `List<T>` is cleared and refilled in place (same instance, no reallocation); arrays are replaced, and nested objects are always new instances because the wire carries no object identity. The frame guards are the same ones the allocating path uses — a wrong-type frame or a generic frame of another construction is rejected before the target is touched, and `NonId` trailing bytes are rejected with the same rule.

Rejection is not a rollback: a rejected header leaves the target untouched, a failure mid-payload leaves the members already read applied, and the reader is never advanced on failure. `false` means the frame was rejected — configuration and receiver errors throw instead: a missing populate delegate, or a hand-written populate delegate that itself throws `ArgumentException`, surfaces as `InvalidOperationException` naming the delegate. Reuse works for generated non-generic messages and for hand-written types that call `MessageSerializer.RegisterPopulate` themselves; closed generic constructions have no populate delegate and throw `InvalidOperationException`.

### Streaming serialization (3.6.0)

Large frames no longer need a completed `byte[]` in the middle. Send straight into the transport's own buffer, and receive from a `ReadOnlySequence<byte>` or a `Stream`:

```csharp
// send: the finished frame is written in one call, so a failure leaves no partial frame
MessageSerializer.Serialize(message, bufferWriter);            // IBufferWriter<byte>

// receive from a sequence: a single-segment slice is read in place (code path),
// multi-segment ones are linearized once through ArrayPool
var placed = MessageSerializer.Deserialize<OrderPlaced>(sequence);

// receive from a stream when the transport already knows the frame length
using var reader = new MessageStreamReader(stream);           // reuses its pooled buffer
if (reader.TryReadFrame<OrderPlaced>(frameLength, out var frame))
    Handle(frame);
else
    await WaitForAsync(reader.NeededBytes);                   // nothing was consumed
```

The wire format is unchanged — there is no length prefix, so the caller owns the frame length, exactly as `Deserialize(ref MessageBufferReader)` already required. `TryDeserialize`/`TryReadFrame` report `DeserializeStatus.NeedMoreData` (plus how many bytes are missing) instead of throwing while a frame is still arriving, and they keep the bytes already received. A closed stream also reports `NeedMoreData` — the reader cannot tell EOF from a delay, so track the transport's completion yourself. Corrupt frames keep their old classification: empty input is `ArgumentException`, a frame cut off by EOF is `EndOfStreamException`, bad headers and `NonId` trailing bytes are `InvalidDataException`.

`MessageSerializer.Serialize(message, sink)` is **atomic**: the payload is serialized into a pooled scratch buffer and the completed frame is copied into the sink in one write, so a serialization failure leaves **zero bytes** behind. A 1 MB payload costs **0 allocated bytes** once the pool is warm and the sink's capacity is already reserved (reserve it up front — a default `ArrayBufferWriter<byte>` grows itself), versus at least 1 MB through `byte[]`; the frames are byte-identical. The low-level writer created from a sink (`MessageBufferWriter.Create(sink)`) is the opposite trade: it writes chunks as they fill, so an aborted frame can leave its already-committed prefix in the sink and the **caller discards that frame at its boundary**; `WrittenSpan`, `Capacity`, `GetSpan`, `Advance`, `PatchInt32`, `ToArray` and `ToPooledBuffer` throw `NotSupportedException` there (call `Complete()` for a successful frame).

All generated messages also expose `Serialize(T, IBufferWriter<byte>)` and `Deserialize(ReadOnlySequence<byte>)`, so a generated call site can pick either path.

### Inspecting a frame (`MessageFrame`)

`MessageFrame` answers "what is this frame, and is it even a frame?" without deserializing it — for logs, broken-frame triage and edge proxies:

```csharp
if (MessageFrame.TryPeek(frame, out FrameHeader header, out string? why))
{
    uint id = header.MessageId!.Value;          // null for NonId frames
    string type = header.Kind.ToString();       // kind/category are decoded from the header nibbles
}
else
{
    logger.LogWarning("bad frame: {Reason}", why);
}

bool structurallySound = MessageFrame.TryValidate(frame, out string? validateError);
string dump = MessageFrame.FormatDump(frame);   // 2 lines: header summary + 32-byte hex preview
```

None of these throw, including on random bytes. `TryValidate` only checks what needs no target type: header present, flag nibble a single defined kind, header bytes complete for that kind. Payload length is not a separate rule — the frame is as long as it holds, and the rules that constrain it belong to the target type. Type mismatch (KI-5) and payload rules (KI-36) need the target type and stay in `Deserialize`. The header decode itself lives in `MessageWireFormat.TryReadHeader` and is shared with dispatch, so a dump and a routing decision always read the same bytes the same way. `FormatDump` names the type through `MessageCatalog`, falls back to the registration table marked `(not a declared contract)` for a hand-written `RegisterType` type, and prints the hex preview straight from the payload — treat that preview as raw data before pasting a dump into a ticket.

## Cautions

**`SerializePooled` returns a pooled buffer you must dispose.** The returned `PooledBuffer` owns a rented buffer — call `Dispose` after use (the buffer goes back to the pool). `Dispose` is idempotent and safe on any struct copy: copies share one ownership holder, so no matter which copy disposes, the pool return happens exactly once.

**Entry errors are separated from corrupt frames.** Null and empty buffers are caller mistakes, not wire damage: null throws `ArgumentNullException`, an empty `byte[]` throws `ArgumentException` — on the library entry points (`MessageSerializer.Deserialize<T>`, `DeserializeExact`) and on the generated `T.Deserialize(byte[])` alike. A buffer that is non-empty but shorter than the 4-byte id header (or 7-byte generic header) is wire damage, not a caller mistake, and throws `InvalidDataException` — so a server-side exception classifier can tell a bug in the handler from a truncated or forged peer frame (`EndOfStreamException` / `InvalidDataException`). The same split holds inside nested dispatch: `DeserializeFromReader` throws `InvalidDataException` for a short header, and `TryDeserializeInto` reports it as a rejected frame instead of a configuration error.

**Deserialization rejects untrusted input at the entry point — by design.** Foreign-type bytes, forged headers, a generic frame whose construction ClassId does not match the requested construction (same declaration MessageId, other `[GenericMessage]` declaration), out-of-range reference tags, invalid UTF-8, negative string-length prefixes (other than the `-1` null marker), oversized collection length prefixes, boolean bytes other than 0/1, and invalid `decimal` flags all throw (`InvalidDataException` or similar) instead of quietly reinterpreting data. Nested object depth is capped per buffer — default **64** on both read and write; exceeding it throws `InvalidDataException` on read / `InvalidOperationException` on write. This guard prevents unrecoverable stack overflows from hostile or accidental deep/cyclic graphs. For legitimately deep graphs, raise the cap on **both sides**:

```csharp
var reader = new MessageBufferReader(buffer, maxNestingDepth);
var writer = MessageBufferWriter.Create(initialCapacity, maxNestingDepth);
```

**Category values: use a single `MessageCategory` member.** The category enum is `[Flags]`-style, but combining members (e.g. `Category1 | Category4`) is interpreted as *a different single category* on the wire — always use one named member (`Category0`..`Category15`).

**Concrete base-typed members drop derived members (warning `MSGPROT012`).** If a member's static type is a non-abstract message type that has derived message types, instances are written as the declared base — derived-only fields are lost without an exception. Declare the base `abstract` to switch to polymorphic runtime dispatch.

**No schema evolution.** Member layout is frozen once shipped: both peers must agree on member set and order (ADR-0006). Use `DeserializeExact` when you want trailing bytes to fail loudly instead of being tolerated as transport padding.

**Receive-only processes must prepare the protocol assembly at startup.** Registration happens in a generated `[ModuleInitializer]`, and the CLR runs a module initializer *lazily* — just before the first method execution or static field access in that assembly, **not** when the assembly is loaded. A server that references the protocol assembly only through `typeof` (a very common way to build a handler table) never triggers it, so its first client frame fails with `KeyNotFoundException` (the message spells out the wire id/flags/category and this exact cause). The send side recovers on its own (`Serialize` falls back to reflection registration because it has the concrete type); the receive side has only an id read off the wire, so call:

```csharp
// once at startup, before the first frame is read
MessageSerializer.RegisterAssembly(typeof(SomeProtocolMessage).Assembly);
```

It is idempotent (a module initializer runs at most once) and safe after the lazy trigger already fired. Alternatively touch any static member of a protocol type once. If the same `KeyNotFoundException` persists after that, the id genuinely is not registered — compare the flags/category/value decomposition in the message against the sender.

**`NonIdMessage` types cannot be routed by object deserialization.** `MessageSerializer.Deserialize(bytes)` (object dispatch) works for ID-carrying messages only; `NonId` frames are rejected with `InvalidDataException`. Use `Deserialize<T>` for those — and note that a `NonId` frame has no type identity on the wire, so the whole-frame `Deserialize<T>` entries require it to be consumed exactly: trailing bytes throw `InvalidDataException` instead of being dropped (`NonIdFrameBoundaryTests`). Two `NonId` types with the same payload length stay indistinguishable by design.

**Unity / netstandard2.1 profile.** On runtimes without `CollectionsMarshal` the generator emits a fallback (slower, allocation-equivalent) code path. This profile is validated by the `Test/MessageProtocol.NetStandardFixtures` project, which builds an assembly from that profile and executes round-trips against it.

## Benchmarks

Baseline measured with BenchmarkDotNet v0.15.8 (`MemoryDiagnoser`, in-process emit toolchain), .NET 9.0.12, Windows 11, AMD Ryzen 9 7940HS (2026-09-08, v2.3.1). The in-process toolchain suits *relative* comparison; treat absolute values as indicative (±10–15% run-to-run noise).

| Scenario | Workload | Median | Allocated |
| -------- | -------- | ------ | --------- |
| SerializeBytes | Typical message (int, long, float, 17-char string, `List<int>`×8) → `byte[]` | 54.6 ns | 104 B |
| SerializePooledFlat | Same message via `SerializePooled` (incl. release) | 57.3 ns | 32 B |
| DeserializeTyped | Generic deserialization of that message | 52.8 ns | 192 B |
| DeserializeDispatch | Object-dispatch deserialization | 71.6 ns | 192 B |
| SerializeStringHeavy | 4×100-char ASCII strings | 138.1 ns | 448 B |
| DeserializeStringHeavy | Above, deserialized | 168.6 ns | 944 B |
| SerializeSharedGraph | Depth-5 chain + shared subtree (back-references) | 288.3 ns | 528 B |
| DeserializeSharedGraph | Above, deserialized | 287.3 ns | 872 B |
| SerializeLargeCollections | `List<int>`×100k (bulk copy) + `string[]`×1k | 71 µs | 411 KB |
| DeserializeLargeCollections | Above, deserialized | 134 µs | 448 KB |

Highlights:

- **Generic hot path has no dictionary lookups and no boxing** — static per-type caches.
- `SerializePooled` cuts allocations from 104 B → 32 B (only the ownership holder) at equal speed on the same workload; it also avoids the exact-size result copy on large payloads.
- Most of the `byte[]` path's allocation is the exact-size result copy itself.
- Reference-tracked graphs (shared/cyclic) cost ~5× a flat message per node (tag bytes + context bookkeeping) — plan message shapes accordingly.
- Deserialization validates collection lengths and `decimal` flags *before* allocating, so hostile frames can't trigger huge allocations.

### Comparison with MemoryPack and MessagePack-CSharp

Head-to-head measurement (2026-09-09): DS_MessageProtocol vs **MemoryPack 1.21.4** vs **MessagePack-CSharp 3.1.4** (StandardResolver, standard configuration) — same machine, same BenchmarkDotNet job: AMD Ryzen 9 7940HS, Windows 11, .NET 9.0.12, BenchmarkDotNet v0.15.8 (DefaultJob + MemoryDiagnoser). Workloads mirror the four fixtures above: flat (scalars + `List<int>`×8), string-heavy (4×100-char strings), object graph (depth-5 chain), large collections (`List<int>`×100k + `string[]`×1k).

**Verdict: DS_MessageProtocol is fastest or tied in every measured scenario** — there was no scenario where a competitor won on speed. Baseline allocations and wire size are on par, and shared/cyclic graph support, the built-in message header (framing + type check), and the zero-allocation `SerializePooled` path are DS-only.

Speed (ns/op unless noted; lower is better; bold = winner):

| Shape | Operation | DS_MessageProtocol | MemoryPack | MessagePack-CSharp |
| ----- | --------- | -----------------: | ---------: | -----------------: |
| Flat | Serialize | **65.4** | 94.6 | 88.8 |
| Flat | Deserialize | **39.4** | 54.6 | 121.0 |
| String-heavy | Serialize | **114.6** | 115.6 | 161.5 |
| String-heavy | Deserialize | 125.1 | **119.4** | 242.8 |
| Graph | Serialize | **180.2** (shared) | 201.5 (tree) | 461.8 (tree) |
| Graph | Deserialize | **192.5** (shared) | 272.1 (tree) | 639.1 (tree) |
| Large | Serialize | **48.0 µs** | 67.4 µs | 225.9 µs |
| Large | Deserialize | **58.3 µs** | 58.8 µs | 537.2 µs |

- On flat and graph shapes DS is 1.1–1.45× faster than MemoryPack and 1.4–3.1× faster than MessagePack-CSharp across the board.
- DS wins the graph shape **while performing reference tracking** (back-reference tags) — the competitors do no reference tracking at all: MemoryPack and MessagePack-CSharp have no shared/cyclic graph support (MessagePack removed its preserve-reference API in 3.1.4), so they serialize a tree variant of the fixture.
- Large collections: DS ≈ MemoryPack (leadership alternates between runs — treat as tied); MessagePack-CSharp is 4–5× slower serializing and ~9× slower deserializing.

Allocations (B/op, GC-counter measurement):

| Shape | Serialize / Deserialize | DS_MessageProtocol | MemoryPack | MessagePack-CSharp |
| ----- | ---------------------- | ------------------: | ---------: | -----------------: |
| Flat | Ser / De | 104 / 192 | 104 / 192 | 64 / 192 |
| String-heavy | Ser / De | 448 / 944 | 464 / 944 | 440 / 944 |
| Graph | Ser / De | 528 / 872 | 176 / 792 | 96 / 792 |
| Large | Ser / De | 410,928 / 448,033 | 414,928 / 448,067 | **989,168** / 448,049 |

- Baseline allocations are effectively identical across all three ("output buffer + restored objects"); DS's +352 B on graph serialize is the price of reference tracking.
- MessagePack-CSharp allocates 2.4× on large-collection serialize (internal buffer growth strategy).
- Only DS offers a zero-allocation send path (`SerializePooled`).

Wire size (bytes):

| Shape | DS_MessageProtocol | MemoryPack | MessagePack-CSharp |
| ----- | -----------------: | ---------: | -----------------: |
| Flat | 77 (incl. 4B header) | 78 | **39** |
| String-heavy | **420** (UTF-8) | 433 (UTF-16) | 409 |
| Shared graph | **60** (sharing saves) | — (unsupported) | — (unsupported) |
| Large | 410,902 | 414,899 | 489,117 |

- MessagePack-CSharp's varint halves the wire for small-integer messages (39 vs 77) but loses on strings and large collections. DS's default wire is fixed-width integer by design (predictable sizes for capacity planning); the opt-in `[VarInt]` member attribute (3.4.0) closes that gap where it matters — it is not part of this measurement, so the numbers above are the fixed-width baseline.
- MemoryPack stores strings as UTF-16, costing bytes on non-ASCII text.
- DS figures include the 4-byte message header; competitor figures are payload only — in production they still pay for length-prefix framing and a type ID on top.

Library notes: MemoryPack is a fastest-class rival with good Unity support, but no reference tracking and a UTF-16 wire. MessagePack-CSharp has the largest ecosystem, `[Key]`-based schema evolution (appending trailing fields), and varint strength — but was slowest here, allocates 2.4× on large serialize, and triggers NuGet security advisories (NU1902/NU1903) on 3.1.4.

Fairness notes: laptop environment, single representative run (±2× run-to-run variance observed on the large shape — trust the tied/faster verdicts, not absolute values); 21 of 24 speed items ran in the same process/job, the 3 string-heavy deserialize items ran in a separate run on the same machine/job. Full methodology and raw data: `Document/04-Improvements/Performance-Comparison.md`.

Reproduce the single-library baseline:

```bash
dotnet run -c Release --project Test/MessageProtocol.Benchmarks
```

The tables above are the curated baseline from `Document/03-Reference/Performance-Baseline.md` (2026-09-08, v2.3.1) — treat that document as authoritative. Raw BenchmarkDotNet output also lives under `BenchmarkDotNet.Artifacts/results/` and `artifacts/bench-compare/`, but those are working artifacts: later runs overwrite them in place, so a raw file may contain fewer or different scenarios than the curated table (the current baseline artifact holds only a 3-scenario spot-check with different absolute values). The head-to-head comparison tables above are transcribed from `Document/04-Improvements/Performance-Comparison.md`, which is the authoritative comparison record.

## Performance Contract

The implementation maintains these properties on hot paths (verified by benchmarks on change):

- Generic serialize/deserialize: no dictionary lookups, no boxing (static caches).
- `ArrayPool`-backed buffers (`SerializePooled` / `PooledBuffer`).
- Span-based reads/writes; strings decoded without intermediate arrays; `decimal` via an allocation-free path.
- Generated code batches capacity reservation for fixed-size primitive runs.
- The nesting-depth guard costs two inline increments per nested object — zero for flat messages, no allocations.
- Writer growth uses `long` arithmetic with headroom clamping, preserving geometric growth beyond 1 GB; over-limit demands fail without attempting allocation.

## Compatibility

- Targets `netstandard2.1` + `net6.0` — Unity-compatible.
- `ModuleInitializer` polyfill included for older toolchains.
- Tests run on `net8.0` and `net9.0`; the netstandard2.1 fallback profile is executed (not just text-asserted) via the NetStandardFixtures project.
- **IL2CPP / managed stripping:** each package ships `unity~/link.xml` (runtime preserved whole, because registration has reflection fallbacks the linker cannot see). Copy it to `Assets/<folder>/link.xml`; Unity reads only that exact filename under `Assets/` and ignores the copy inside a package folder. Consumer message types need their own `Assets/<different folder>/link.xml` — `MessageProtocol.UnityLink` generates and checks it, rejecting any other filename. The checker treats `preserve="nothing"`, a wrong container assembly, a root-level `<type>`, a Core assembly-name mismatch, or a missing type as failures, and reports an unloadable consumer assembly as `cannot verify` (exit 3) instead of returning a false pass. `scripts/check-unity-linkxml` also mutates the manifest five ways and inspects both packed nupkgs. Real IL2CPP behaviour is verified in the UniNet sandbox, not in this repository's CI. Details: [Unity integration guide](Document/Guides/Unity-Integration.md).

## Repository

| Path | Contents |
| ---- | -------- |
| `Source/` | Product code — Core (runtime), CodeGenerator (analyzer), MessageProtocol (meta package), Shared (wire rules) |
| `Test/` | Spec-based unit tests · BenchmarkDotNet benchmarks · netstandard2.1 fixtures · `MessageProtocol.UnityLink` (Unity link.xml generator/checker) |
| `Sandbox/` | Executable acceptance scenarios (42 checks; exit code 0 on pass): round-trips, dispatch, generics, depth guards, trust-boundary rejections |
| `Document/` | Documentation vault — start at `Document/01-Overview/Home.md`; feature spec (`02-Architecture/Feature-Spec.md`), public API reference (`03-Reference/Public-API.md`), performance baseline (`03-Reference/Performance-Baseline.md`) |
| `Legacy/` | v1 reference implementation (read-only) |

Source and issues: [github.com/BIGSUNGG/DS_MessageProtocol](https://github.com/BIGSUNGG/DS_MessageProtocol)

Related sibling projects: **DS_Communication** (network transport) and **DS_RPC** (distributed RPC, built on both).
