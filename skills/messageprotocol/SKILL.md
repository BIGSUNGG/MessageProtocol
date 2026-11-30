---
name: messageprotocol
description: User guide for the MessageProtocol (DS_MessageProtocol) NuGet library — source-generated binary message serialization for .NET and Unity. Use when writing or debugging code in a project that consumes MessageProtocol: declaring [Message] types, calling MessageSerializer, fixing MSGPROT compile diagnostics or runtime exceptions (InvalidDataException etc.), or using advanced features such as SerializePooled, generic constructions, manual registration, nesting-depth caps, and the Unity/netstandard2.1 profile.
---

# MessageProtocol — Agent User Guide

How an agent should **use** the MessageProtocol library from a consuming project (game server, Unity client, any .NET app). This is not the library's source guide — it is the library user's manual: every public feature, how to call it correctly, what breaks when misused, and which knobs exist beyond the basics.

## Overview

MessageProtocol is a source-generated binary message serialization library for allocation-sensitive applications (game servers, real-time networking).

- **Model**: you declare message types with attributes; a Roslyn source generator emits `Serialize` / `Deserialize` implementations at compile time. The runtime `MessageSerializer` class provides registration, dispatch, and pooled-buffer hot paths.
- **Packages** (NuGet):
  - `MessageProtocol` — main package; the single entry point for applications. Contains the Core runtime DLL and pulls in the CodeGenerator.
  - `MessageProtocol.Core` — runtime API only (`MessageSerializer`, message contracts). Use when you don't need generated code.
  - `MessageProtocol.CodeGenerator` — standalone Roslyn analyzer/source generator for advanced/fine-grained reference scenarios. Its entry type `MessageCodeGenerator` is an `IIncrementalGenerator` — reference it manually only when you are not consuming the generator through the main package.
- **Targets**: `netstandard2.1` (Unity-compatible) and `net6.0+`.
- **Wire format**: compact binary headers (1–7 bytes) + little-endian payload, strict UTF-8 strings.
- **Namespaces**: attributes and enums live in `MessageProtocol`; the serializer lives in `MessageProtocol.Serialize`.

Use it when you control both peers of a protocol and want the fastest, lowest-allocation serialization with a built-in message header (framing + type check). Do **not** expect schema evolution — all rejected at compile time by design.

## Quick Start

```bash
dotnet add package MessageProtocol
```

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

```csharp
using MessageProtocol.Serialize;

var msg = new PlayerSpawn { PlayerId = 7, Name = "host", Inventory = new List<int> { 1, 2, 3 } };

byte[] bytes = MessageSerializer.Serialize(msg);                    // byte[] path
var decoded = MessageSerializer.Deserialize<PlayerSpawn>(bytes);    // generic path

using (var pooled = MessageSerializer.SerializePooled(msg))         // pooled hot path
{
    // pooled.Span / pooled.Length — same wire bytes as Serialize
} // Dispose returns the buffer to the ArrayPool
```

Generated message types **register themselves** at first use via a generated `[ModuleInitializer]` — no manual registration is needed. `[Message]` with no arguments infers the message kind from the hierarchy and derives the ID from the type's full-name hash.

## Declaring Messages

### The `[Message]` attribute (`MessageAttribute`)

`[Message(MessageKind kind = Automatic, uint id = 0, MessageCategory category = Category0)]` is the single entry point for kind, ID, and category:

| `MessageKind` | Meaning |
| -------------- | ------- |
| `Automatic` (default) | Kind inferred from the hierarchy: `Child` if an ancestor is a message, `Parent` if it has `[Message]`-derived types in the same compilation, `Standalone` otherwise |
| `Standalone` | Independent message — 4-byte header |
| `Parent` | Top of an inheritance hierarchy |
| `Child` | Requires a `Parent` (or `[Message]`) base; manual id must not be 0 |
| `NonId` | Message without an ID — 1-byte header; must not take `id`/`category` arguments (MSGPROT018) |

Rules:

- **ID**: `0 .. 2^24-1`. Omitting `id` (or passing 0) derives it from the FNV-1a 24-bit hash (`MessageIdHash`) of the type's full name. A manual 0 is impossible — 0 means "omitted".
- **Category**: the header's low nibble, `MessageCategory.Category0`..`Category15`. Always pass a **single named member** — see Cautions for the flags trap.
- **`partial` is mandatory** (MSGPROT001, MSGPROT002 for containing types).
- Hierarchy rules: every element must have a root (MSGPROT003); a root must not inherit another root (MSGPROT004).
- The composed wire MessageId (flags + category + value) must be **unique across your protocol** (MSGPROT014).

```csharp
[Message(MessageKind.Parent, 10, MessageCategory.Category3)]
public partial class ShapeRoot { public string? Name { get; set; } }

[Message(MessageKind.Child, 11)]
public partial class Circle : ShapeRoot { public double Radius { get; set; } }
```

### `[GenericMessage]` (`GenericMessageAttribute`) — closing generic messages

A generic message class is itself not serializable; declare the closed constructions you need. Repeatable, attachable to the declaration or any carrier type:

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

- `ClassId` is required, range `1 .. 2^24-1`, written as 3 bytes after the header MessageId (7-byte header total).
- Declared constructions auto-register under their `(MessageId, ClassId)` key at first use, so object dispatch works on both sides.
- Serializing an **undeclared** construction throws at runtime.
- Duplicate `(MessageId, ClassId)` keys across declarations are a compile error (MSGPROT015).

### `[MessageInclude]` / `[MessageIgnore]` (`MessageIncludeAttribute` / `MessageIgnoreAttribute`)

- `[MessageIncludeAttribute]` — include a **non-public** member in serialization.
- `[MessageIgnoreAttribute]` — exclude a member from serialization.

### Supported member types

| Category | Supported |
| -------- | --------- |
| Primitives | `bool`, `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `float`, `double`, `decimal`, `char` |
| String | `string` (nullable allowed) |
| Enums | Serialized as their underlying primitive |
| Collections | 1-D `T[]`, `List<T>`, `IList<T>`, `Dictionary<TKey,TValue>`, `HashSet<T>` (element types follow these rules recursively); `byte[]` as raw length + contents |
| Nullable value types | `T?` for a supported value type — one tag byte (0 null / 1 value) plus the value |
| Integer encoding | Fixed-width by default; `[VarInt]` on `int`/`uint`/`long`/`ulong` opts into base-128 (signed values ZigZag) |
| Nested messages | Serializable objects as members (object graph) |
| Polymorphic members | **Abstract** message-typed members — the concrete element is written with its header, so the receiver restores the exact derived type |
| References | Cyclic and shared references round-trip via object-ID back-references (no infinite loops, identity preserved) |

Anything else (interface-typed containers `IDictionary<,>`/`ISet<>`, `SortedDictionary<,>`, `SortedSet<>`, `Memory<byte>`/`ReadOnlyMemory<byte>`, tuples, plain classes) is rejected with MSGPROT006 — nothing is silently skipped. Members must have a setter the generator can call (get-only / init-only / read-only fail with MSGPROT011) and the message type must be concrete with a parameterless constructor (abstract types and positional records fail with MSGPROT010).

**Dictionary/set ordering is a contract**: entries are written in ascending key/element order (`StringComparer.Ordinal` for strings, `Comparer<T>.Default` otherwise), so identical data yields identical bytes regardless of insertion history. Two distinct keys that compare equal under that comparer make serialization throw `InvalidOperationException` instead of emitting an arbitrary order. **Reading enforces that contract too**: an entry that is not strictly greater than the previous one (duplicate key/element, or descending order) is rejected with `InvalidDataException` — this writer cannot produce such a frame, so it is corrupt or third-party, and silently keeping the last value (dictionary) or dropping the duplicate (set) would hide data loss. Counts are validated against `MessageBufferReader.DefaultMaxCollectionLength` (1,000,000) before allocating for every collection shape whose elements are not one fixed wire byte (dictionaries, sets, `string[]`, `int[]`, `List<double>`, …) — raise per reader with `new MessageBufferReader(buffer, maxNestingDepth, maxCollectionLength)`. **Byte collections are exempt** (`byte[]`, `sbyte[]`, `List<byte>`/`List<sbyte>`): the frame's remaining bytes already bound them, so a multi-megabyte binary payload round-trips regardless of the count limit (`ReadFrameBoundedCollectionLength()`), which itself rejects a prefix above the remaining bytes with `EndOfStreamException`, while the same count in `int[]`/`string[]` is still rejected.

**`[VarInt]`** changes the layout fingerprint (a `:varint` token) and shows up in `MessageCatalog.GetWireLayout(id)`; leaving it off keeps the old bytes exactly. Verify the encoding you ship with `MessageCatalog.GetWireLayout` or `WireLayout` in a test.

**Serialization order = wire order**: members are written in declaration order, base-class chain first (root down). This order is part of wire compatibility — never reorder members of a shipped message type.

## Runtime API (`MessageSerializer`)

| API | Purpose |
| --- | ------- |
| `Serialize<T>(T)` | Generic cached path — no runtime-type dispatch, no boxing. Hot path. |
| `Serialize<T>(T, ref MessageBufferWriter)` | Serialize into an existing writer. |
| `Serialize(object)` / `SerializeToWriter(object, ref …)` | Runtime-type dispatch — use for polymorphism (base variable holding a derived instance). |
| `SerializePooled<T>(T)` / `SerializePooled(object)` | ArrayPool-backed result (`PooledBuffer`) — lowest allocation. See Advanced. |
| `Deserialize<T>(byte[] \| ReadOnlySpan<byte> \| ReadOnlyMemory<byte>)` | Generic typed deserialization. |
| `Deserialize<T>(ref MessageBufferReader)` | Deserialize from a reader mid-stream. |
| `Deserialize(byte[] \| ReadOnlySpan<byte> \| ReadOnlyMemory<byte>)` | Object dispatch by header MessageId. ID-carrying messages only — `NonId` frames are rejected with `InvalidDataException`. |
| `DeserializeExact<T>(...)` / `DeserializeExact(ReadOnlySpan<byte>)` | Strict variants — leftover bytes after the message fail with `InvalidDataException` instead of being tolerated as transport padding. |
| `DeserializeFromReader(ref MessageBufferReader)` | Object dispatch from a reader. |
| `Serialize<T>(T, IBufferWriter<byte>)` / `Serialize(object, IBufferWriter<byte>)` | Atomic sink path (3.6.0): the frame is staged in a pooled scratch buffer and copied into the sink in one write, so a failure leaves **no bytes** in the sink. Zero GC allocation once the pool is warm and the sink's capacity is reserved. |
| `MessageBufferWriter.Create(IBufferWriter<byte>)` | Low-level sink-mode writer for hand-written serializers (`IsStreaming` to detect). It is **not atomic**: chunks reach the sink as they fill, so an aborted frame can leave its committed prefix behind — the caller discards that frame at its boundary. Frame-buffer-only members (`WrittenSpan`, `Capacity`, `GetSpan`, `Advance`, `PatchInt32`, `ToArray`, `ToPooledBuffer`) throw `NotSupportedException` in that mode. |
| `Deserialize<T>(ReadOnlySequence<byte>)` / `Deserialize(ReadOnlySequence<byte>)` | Sequence receive: single-segment data is read in place, multi-segment is linearized once via `ArrayPool`. Treats the whole sequence as one frame. |
| `TryDeserialize<T>(sequence, frameLength, out value, out bytesNeeded)` (+object) | Non-throwing partial read: `DeserializeStatus.NeedMoreData` when fewer than `frameLength` bytes are present, and parsing does not start. |
| `DeserializeFromStream<T>(Stream[, frameLength])` (+object) | Reads exactly one frame; without a length it reads to EOF. A stream that ends mid-frame throws `EndOfStreamException`. |
| `MessageStreamReader` (`TryReadFrame<T>(frameLength, out value)`) | Reusable pooled-buffer stream reader: returns `NeedMoreData` (keeping arrived bytes, exposing `BufferedBytes`/`NeededBytes`) instead of throwing while a frame is still arriving. |
| `RegisterHasIdMessage<T>()` / `RegisterNonIdMessage<T>()` | Manual registration, including delegate overloads for hand-written serializers. |
| `RegisterType(Type)` | Reflection-based registration for manual implementations. |
| `RegisterAssembly(Assembly)` | Runs that assembly's generated `[ModuleInitializer]` immediately (`RuntimeHelpers.RunModuleConstructor`). Idempotent, and the startup hook for **receive-only** processes — see Exceptions/Auto-registration. |
| `RegisterGenericConstruction<T>(classId)` / `GetGenericClassId<T>()` | Generic construction registry (manual scenarios / lookup; 0 = unregistered). Inside a `[assembly: MessageProtocolScope]` assembly the generated lookup is scope-qualified, so a construction writes the ClassId it registered and the reader compares against that same value — register it in that scope, not the default one. |

Choose the **generic** path when the static type is known (fastest, no boxing); choose the **object** path only when you genuinely need runtime-type dispatch (base-typed variables, routing by wire ID).

**Streaming (3.6.0).** The wire format has no length prefix, so the caller owns the frame length: pass it to `TryDeserialize`, `DeserializeFromStream`, or `MessageStreamReader.TryReadFrame`. `MessageSerializer.Serialize(message, sink)` is the everyday send path and is atomic — build the frame first, copy once, nothing on failure. Reach for `MessageBufferWriter.Create(sink)` only when assembling a frame by hand: it commits chunks as they fill (`Complete()` for success), so if serialization fails mid-frame the committed prefix stays in the sink and **you** must discard that frame by its boundary before writing the next one. `NeedMoreData` is a normal state ("not yet"), not an error — errors keep the old classification (corrupt frames `InvalidDataException`, truncated `EndOfStreamException`, empty input `ArgumentException`, an over-cap `frameLength` `ArgumentOutOfRangeException`). A closed stream also reports `NeedMoreData`: this reader cannot distinguish EOF from a delay, so track transport completion yourself. The synchronous entry points are all that exists — `PipeWriter` and async APIs are out of scope. The sink writer cannot patch recorded bytes (`PatchInt32` is unavailable): use the `byte[]` path when you must back-patch a length. `DeserializeFromStream<T>(stream)` without a length reads to EOF, so it silently consumes any following frames — use it only on file/archive streams that end at the frame boundary.

## Contracts & drift detection (`MessageCatalog`)

`MessageCatalog` is a read-only view over the serializer's own registration tables (no second registry), so it can never disagree with dispatch.

| API | Returns | Purpose |
| --- | ------- | ------- |
| `MessageContract` (readonly record struct) | — | `MessageId`, `ClassId`, `Kind`, `Category`, `TypeName`, `LayoutFingerprint` |
| `MessageCatalog.Snapshot()` | `IReadOnlyList<MessageContract>` | Every declared contract, ascending by `MessageId` |
| `MessageCatalog.Contains(id)` / `GetTypeName(id)` | `bool` / `string?` | Is this id a declared contract / what type is it |
| `MessageCatalog.GetWireLayout(id)` | `string?` | Per-member integer encoding, e.g. `"Value:int:fixed;Score:long:varint"` (generated `WireLayout` constant); `null` when the id is not a declared contract |
| `MessageCatalog.Verify(expected)` | `IReadOnlyList<string>` | Human-readable differences vs. an expected snapshot — **never throws**; empty list = match. `expected` is the authority for declared contracts: an id it lists twice is reported as an error line |

**Layout fingerprint.** The generator emits `public const string LayoutFingerprint = "<16 hex>";` on every generated message type — SHA-256 (first 8 bytes) of a canonical string over the root type plus every reachable graph type, in declaration kind + wire member order, plus the `constructions:<ClassId>:<construction type>[,…]` pairs for a generic declaration (carrier-placed attributes in the same compilation included). A member reorder, type change, field add/remove, construction renumber, or ClassId swap between two constructions changes it; a comment, extra method, renamed member, or field↔property swap does **not** (wire identical). A carrier placed in another assembly is outside the declaration's compilation, so its ClassId change does not move this constant — compare runtime `GetGenericClassId` maps for that split. Since 3.4.0 each member token also carries its container shape (`dictionary`/`set`/`nullable`) and `:varint` when the member opted into varint, so an encoding or container change moves the fingerprint while the default fixed-width layout of older messages stays byte-identical. Spec: `Document/05-Decisions/ADR-0010-Layout-Fingerprint.md`.

**Only declared contracts appear**: generated `[Message]` types (those carrying the constant). Types registered at runtime through `RegisterType` and `NonId` messages (no wire MessageId) are not contracts. A generic message **with at least one construction registration** appears once as its open declaration (`ClassId` 0); its closed constructions share that MessageId and add no row — the ClassId exists only on the wire. Rows are keyed by MessageId alone, so two different generic declarations sharing a MessageId collapse into one row: the definition registered first wins (module-initializer order), the other declaration stays outside the catalog and the drift gate, and `MessageFrame.FormatDump` labels its frames with the surviving definition's name. The generator accepts that shape today — a guard would make currently compiling code fail to build, so it is a documented limitation and a candidate for a future diagnostic.

**Drift gate (this repo).** `Test/MessageProtocol.Tests/Contracts/message-catalog.json` is the checked-in golden; the test compares it byte-for-byte against `Snapshot()` serialization and names the MessageId and field that changed. Regenerate only with `scripts/update-contract-snapshot --update` and review the diff — that diff is the contract change. Never hand-edit the JSON.

**Handshake (out of scope for the library).** Ship the JSON (or a `MessageContract[]`) with the build and call `Verify` on startup to compare a client and a server; the library itself performs no runtime handshake.

## Multiple protocols in one process (`ProtocolScope`, 3.5.0)

A scope is a private MessageId space. The default scope is the historical behaviour — every `MessageSerializer.*` member forwards to `ProtocolScope.Default`, so bytes, fingerprints and the catalog are unchanged for existing code.

| API | Use |
| --- | --- |
| `ProtocolScope.Default` / `For("billing")` / `For(MessageProtocolId)` | Get or create a scope (created on first request, never removed). `For("default")` returns `Default` itself |
| `scope.RegisterHasIdMessage<T>(...)` / `RegisterNonIdMessage<T>(...)` / `RegisterGenericConstruction<T>(classId)` / `RegisterType(Type)` | Same registrations as on `MessageSerializer` (delegate overloads included), published into that scope |
| `scope.Serialize(object)` / `SerializePooled(object)` / `SerializeToWriter(object, ref ...)` | Object dispatch against that scope's writer table |
| `scope.Deserialize(...)` / `DeserializeExact(...)` / `DeserializeFromReader(ref ...)` | Object dispatch against that scope's reader table |
| `scope.Contains(id)` / `TryGetRegisteredType(id, out Type)` | Whether the id is a type of this scope |
| `[assembly: MessageProtocolScope("billing")]` | Every generated registration in the assembly targets that scope, emitted inline as `ProtocolScope.For("billing").RegisterHasIdMessage<T>(...)` — including the generic ClassId lookup (`ProtocolScope.For("billing").GetGenericClassId<T>()`) and the "not registered" guidance, which names that scope's `RegisterGenericConstruction` / `RegisterType` |
| `MessageCatalog.Snapshot(scope)` / `Verify(expected, scope)` / `ProtocolIds()` | Scope-scoped catalog, verification and scope list; the parameterless forms stay on the default scope |

Guarantees: one CLR type belongs to exactly one scope (a second scope throws `ProtocolScopeMismatchException` with `MSGPROT101` and publishes nothing); a frame whose id exists only in another scope is rejected with `MSGPROT102` because the wire carries no protocol tag — the receiver decides the scope; the exception derives from `KeyNotFoundException`; a blank assembly attribute id is the compile error `MSGPROT024`; layout fingerprints do not depend on the scope. `ProtocolScopeMismatchException.DiagnosticCode` carries the code. A registration that fails rolls back its type claim, so the same type can still be registered elsewhere — verify that from *another* scope, because a retry inside the same scope succeeds regardless (the claimant is already the owner).

## Instance reuse (`DeserializeInto`)

| Call | Use |
| ---- | --- |
| `reader.DeserializeInto(target)` | Fill an object you already own. The reader struct is passed by value — your position does not move |
| `MessageSerializer.TryDeserializeInto(ref reader, target, out string? error)` | Same, non-throwing; the reader advances only when the frame is accepted. `false` is frame rejection only — including truncation inside nested runtime dispatch (short id/header or empty nested frame is `InvalidDataException`); a missing populate delegate, or a hand-written one throwing `ArgumentException`, throws `InvalidOperationException` |
| `MessageSerializer.RegisterPopulate<T>(populate)` | Hand-written type: supply the populate delegate yourself (`TypedPopulateRefAction<T>(ref MessageBufferReader, T)`). Order-independent with the other registration APIs — a later delegate registration keeps it |

- Complete overwrite, never a merge: a `null` reference member becomes `null`; nothing of the previous payload survives.
- A member already holding a `List<T>` is cleared and refilled in place (same instance, no reallocation). Arrays are replaced; nested objects are always new instances — the wire carries no object identity.
- Same guards as `Deserialize<T>`: header/type mismatch and generic ClassId mismatch are rejected before the target is touched; `NonId` trailing bytes throw the same `InvalidDataException`.
- A rejection is not a rollback: header rejection leaves the target untouched, a mid-payload failure leaves the members already read applied, and the reader never advances on failure (the same bytes can be reported or retried).
- Closed generic constructions emit no module initializer, so they have no populate delegate — `DeserializeInto` throws `InvalidOperationException` (their `Deserialize<T>` still works). Value-type roots are not reusable.

## Frame inspection (`MessageFrame`)

Diagnostics that never throw, even on random bytes:

| Call | Use |
| ---- | --- |
| `MessageFrame.TryPeek(frame, out FrameHeader header, out string? error)` | What is this frame? `PayloadOffset` 1 = NonId (`MessageId` null), 4 = ID message, 7 = generic (`ClassId` set) |
| `MessageFrame.TryValidate(frame, out string? error)` | Is this structurally a frame: header present, flag nibble a single defined kind, header bytes complete for that kind. Payload length is not a separate rule — the frame is as long as it holds |
| `MessageFrame.FormatDump(frame)` | 2-line log dump: header summary + type name from `MessageCatalog`, else from the registration table marked `(not a declared contract)` (hand-written `RegisterType` / closed generic construction), else the numeric id as `(unregistered)`; then a 32-byte hex preview of the raw payload |
| `MessageWireFormat.TryReadKind/TryReadCategory/TryReadMessageId/TryReadClassId/TryReadHeader` | Raw header decode (`ReadOnlySpan<byte>` in, `bool` out) — shared with dispatch |

- `TryValidate` is deliberately type-agnostic: a wrong-type frame (KI-5), NonId trailing bytes and payload rules (KI-36 reference tags, UTF-8, lengths) need the target type and stay in `Deserialize`.
- The dump prints the category as a number (`15 (0xF)`), because `MessageCategory` carries a `CategoryMask` alias for `0x0F` and `ToString()` may return that alias.

## Exceptions & Errors

### Compile-time diagnostics (MSGPROT001–024)

The generator reports misuse at compile time. Codes 007 and 009 are unassigned. All are errors except MSGPROT012 (warning). Since 3.6.0 the squiggle points at the thing you must change: MSGPROT005/013/018 underline the offending `[Message]` constructor argument (named `id: …` included), MSGPROT001 the type identifier, and MSGPROT002 the non-`partial` containing type; MSGPROT001/002 messages also spell out the fix.

| Code | Cause | Fix |
| ---- | ----- | --- |
| MSGPROT001 | Message type is not `partial` | Add `partial` |
| MSGPROT002 | A containing (nested) type is not `partial` | Make all enclosing types `partial` |
| MSGPROT003 | Element message has no root message in its hierarchy | Inherit a `[Message]` root |
| MSGPROT004 | Root message inherits another root | Only one root per hierarchy |
| MSGPROT005 | Attribute value out of range | `id`/`ClassId` must be `0 .. 2^24-1` (16777215) |
| MSGPROT006 | Unsupported member type (e.g. `IDictionary<,>`, `SortedDictionary<,>`, tuple, plain class) | Change the member type (concrete `Dictionary<,>`/`HashSet<T>` work) or `[MessageIgnore]` it |
| MSGPROT008 | Invalid `[GenericMessage]` declaration | Check `typeof(...)` construction and `ClassId` |
| MSGPROT010 | Type not constructible (abstract, positional record, or `ref struct`) | Use a concrete non-ref type with a parameterless constructor |
| MSGPROT011 | Member has no assignable setter (get-only/init-only/read-only) | Add a setter; use a settable property or field |
| MSGPROT012 ⚠ | Member's static type is a **non-abstract** message type with derived types — derived-only members are **silently dropped** when serializing through the base type | Declare the base `abstract` (runtime dispatch), declare the member as the concrete type, or send via `Serialize(object)` |
| MSGPROT013 | `MessageCategory` value outside 0–15 (would be silently masked and change the wire ID) | Use a valid `Category0..Category15` member |
| MSGPROT014 | Duplicate wire MessageId (flags + category + 24-bit value all contribute) | Change the id or category so the composed wire ID is unique |
| MSGPROT015 | Duplicate generic runtime key `(MessageId, ClassId)` | Use a different `ClassId` or a different `MessageId` |
| MSGPROT016 | Two types' full-name hashes collide on the same wire MessageId | Rename one type or assign an explicit `[Message(id: …)]` |
| MSGPROT017 | A child's full-name hash resolved to 0 (reserved) | Rename the type or assign an explicit id |
| MSGPROT018 | `[Message]` arguments don't match the kind (e.g. `NonId` with `id`/`category`) | Remove the extra arguments |
| MSGPROT019 | The type (or a containing type) is `private`/`protected`, so the generated `[ModuleInitializer]` would be a CS8814 error inside code you cannot edit | Make the type and its containers `public`, `internal` or `protected internal` — or register manually with `RegisterType` / `RegisterGenericConstruction` |
| MSGPROT021 | A collection member's element type has no serialized members (zero wire bytes) — the length guard cannot bound anything, so every frame of that type would be rejected as truncated | Give the element type a serialized member, or drop the collection member |
| MSGPROT020 | A user member's name collides with a member the generator also declares (`MessageId`, `LayoutFingerprint`, `WireLayout`, `Initialize`, `Serialize`, `Deserialize`, or one of the four helper prefixes `__WritePayload_`, `__PopulatePayload_`, `__ReadPayload_`, `__CreateInstance_`) with a matching signature | Rename the member |
| MSGPROT022 | A `Dictionary`/`HashSet` key (element) type cannot be ordered, so the wire order would be nondeterministic | Make the key `IComparable<T>`/an ordering primitive/enum, or `[MessageIgnore]` the member |
| MSGPROT023 | `[VarInt]` on a member that is not `int`/`uint`/`long`/`ulong` (enums are not implicitly widened) | Remove `[VarInt]` or change the member type |
| MSGPROT024 | `[assembly: MessageProtocolScope(...)]` id is empty or whitespace — the generated module initializer would throw while the assembly loads | Pass a non-empty id, e.g. `[assembly: MessageProtocolScope("billing")]`. Emission falls back to the default scope so the build error is the only symptom |

### Runtime exceptions

| Exception | Thrown when | Fix |
| --------- | ----------- | --- |
| `InvalidDataException` | Deserializing hostile/corrupt data: a non-empty buffer shorter than the id/generic header, boolean bytes other than 0/1, collection length prefixes other than -1 or >=0, foreign-type bytes, forged headers, a generic frame whose **construction ClassId** does not match the requested construction (same declaration MessageId, registered ClassId mismatch), out-of-range reference tags, invalid UTF-8, negative string-length prefixes (other than the `-1` null marker), invalid `decimal` flags, nesting depth exceeded on read, trailing bytes with `DeserializeExact` or on a whole-frame `NonId` read (a `NonId` frame has no type identity, so its length is the contract), or a `NonId` frame passed to object dispatch | Treat as protocol corruption — validate transport framing; for `NonId` use `Deserialize<T>`; for expected trailing padding use plain `Deserialize` |
| `InvalidOperationException` | Nesting depth exceeded on **write**; duplicate registration of the same type (`RegisterType`/manual registration); serializing an **undeclared generic construction**; invalid attribute constructor arguments (e.g. `ClassId = 0`, id > 2^24-1); a manually registered type missing its contract members | Raise the depth cap on the writer; register the construction with `[GenericMessage]`; fix the attribute arguments |
| `KeyNotFoundException` | Object dispatch (`Deserialize(byte[])`) on a header MessageId that is not registered (message from another protocol/version, type never registered, or **the protocol assembly's module initializer has not run yet**) | Call `MessageSerializer.RegisterAssembly(typeof(SomeProtocolMessage).Assembly)` once at startup in receive-only processes (it is idempotent), then ensure both sides register the type; check protocol version match. In a named `ProtocolScope`, a frame whose id belongs to another scope arrives as `ProtocolScopeMismatchException` (`MSGPROT102`) — a subtype, so this catch still fires |
| `EndOfStreamException` | Buffer ends mid-message, or a collection length prefix exceeds the remaining buffer (truncated frame), or a varint is truncated | Fix transport framing / message-length prefixing |
| `ArgumentException` / `ArgumentNullException` / `ArgumentOutOfRangeException` | Null message or buffer arguments, or an empty buffer (both the library entry points and the generated `T.Deserialize(byte[])`); invalid capacity/depth values passed to writers/readers | Fix the call arguments |
| `TypeInitializationException` (at first serializer use) | Module-load auto-registration failed — most commonly a cross-assembly duplicate wire MessageId that compile-time analysis could not see | Reconcile ids across assemblies; the inner exception names the colliding type |

**Security posture**: deserialization rejects untrusted input at the entry point by design — it throws rather than quietly reinterpreting bytes. Do not catch-and-ignore `InvalidDataException` from peers; treat it as a protocol violation.

## Cautions — misuse patterns

- **`SerializePooled` returns a pooled buffer you must dispose.** `PooledBuffer` owns a rented buffer; call `Dispose` after use or the buffer leaks from the pool. `Dispose` is idempotent and safe on struct copies (copies share one ownership holder — the pool return happens exactly once). Do not keep the buffer alive past the send.
- **Category is a single nibble, not real flags.** `MessageCategory` is `[Flags]`-style, but `Category1 | Category4` is interpreted as *a different single category* on the wire. Always pass one named member.
- **MSGPROT012 is a silent data-loss trap.** A member typed as a concrete (non-abstract) message base writes the declared base only — derived members vanish without any exception. Heed the warning.
- **No schema evolution.** Member layout is frozen once shipped: both peers must agree on member set *and order* (base chain first, then declaration order). Adding/removing/reordering members desynchronizes peers. If you need trailing bytes to fail loudly during migration testing, use `DeserializeExact`.
- **`NonId` messages cannot be routed by object deserialization.** `MessageSerializer.Deserialize(bytes)` handles ID-carrying messages only; use `Deserialize<T>` for `NonId` frames. A `NonId` frame carries no type identity, so the whole-frame entries (generated `Deserialize(byte[])`, `MessageSerializer.Deserialize<T>(byte[]|ReadOnlySpan<byte>|ReadOnlyMemory<byte>)` and `DeserializeExact<T>`) reject trailing bytes with `InvalidDataException` — the frame must be exactly the declared length. Two `NonId` types with the same payload length are still indistinguishable (only a wire change could separate them). `Deserialize<T>(ref MessageBufferReader)` stays lenient because the caller owns the frame boundary.
- **Don't combine the depth cap asymmetrically.** If you raise the nesting-depth cap for legitimately deep graphs, raise it on **both** peers — writes throw `InvalidOperationException`, reads throw `InvalidDataException` when the shared cap is exceeded.
- **Never reorder members of a shipped message** (see wire order above); treat declaration order as part of the protocol.

## Advanced

### Pooled hot path (`SerializePooled` + `PooledBuffer`)

`SerializePooled<T>` returns a `PooledBuffer` (ArrayPool-backed `IDisposable` struct). Same wire bytes as `Serialize`, but ~32 B allocated instead of ~104 B (it also skips the exact-size result copy on large payloads). Members: `Span` access, `Length`, `ToArray()`, `FromRented(...)`, idempotent `Dispose()` (`Empty` exists but is obsolete — prefer `Span`/`ToArray`). Pattern:

```csharp
using (var pooled = MessageSerializer.SerializePooled(msg))
{
    transport.Send(pooled.Span.Slice(0, pooled.Length));
}
```

Use it in allocation-sensitive send loops; use plain `Serialize<T>` everywhere else (it returns an exactly-sized `byte[]` you own).

### Nesting-depth caps (writer and reader)

Object graphs have a per-buffer nesting cap — default **64** on both read and write (`MessageBufferReader.DefaultMaxNestingDepth`). It guards against stack overflows from deep or cyclic graphs. For legitimately deep graphs, raise the cap on **both sides**:

```csharp
var reader = new MessageBufferReader(buffer, maxNestingDepth);              // read side
var writer = MessageBufferWriter.Create(initialCapacity, maxNestingDepth);  // write side
```

Exceeding the cap throws `InvalidDataException` on read, `InvalidOperationException` on write.

### Raw reader/writer streaming

For custom framing, write/read payloads directly:

- `MessageBufferWriter` (obtain via `MessageBufferWriter.Create(initialCapacity)`): `Write*` per primitive, `WriteString`, `PatchInt32(offset, value)` for back-patching lengths, then `ToPooledBuffer()`, `ToArray()`, or `Dispose()`.
- `MessageBufferReader` (a `ref struct` over `ReadOnlySpan<byte>`): `Read*` per primitive, `ReadString()`, `ReadBytes(length)`, `Skip(count)`, `Position`, `Remaining`, `UnreadSpan`, `EnterNestedObject()` / `LeaveNestedObject()` for depth tracking.

### Generic constructions — manual control

Beyond `[GenericMessage]`: `RegisterGenericConstruction<T>(classId)` registers a closed construction at runtime, `GetGenericClassId<T>()` looks up the ClassId (0 = unregistered). A registered construction requires `public static uint MessageId` and `public static T Deserialize(ref MessageBufferReader)` on the type — the generator normally emits both. Object dispatch keys constructions by `(MessageId, ClassId)`, and the generated reader re-verifies the 3-byte ClassId against that registration, so a frame of a *different* construction of the same declaration is rejected with `InvalidDataException` instead of being reinterpreted (dormant while the construction has no ClassId — 0). In a scoped assembly both the write-side ClassId and this re-verification read `ProtocolScope.For("billing")`, so a construction registered only in the default scope stays unregistered there (ClassId 0) — register it in the scope that serializes it.

### Manual message implementations (no generator)

You can hand-write a serializable type and register it — useful when the generator is unavailable or for interop:

1. Implement the contract shape on the type: `public static void Serialize(T, ref MessageBufferWriter)`, `public static byte[] Serialize(T)`, `public static T Deserialize(ref MessageBufferReader)`, `public static T Deserialize(byte[])` — plus `public static uint MessageId { get; }` for ID messages. Mark the type `IMessageSerializable<T>` (or `IHasIdMessageSerializable<T>` for ID messages). The interface is an empty marker (no static abstracts) so it works on netstandard2.1.
2. Register: `RegisterHasIdMessage<T>()`, `RegisterNonIdMessage<T>()`, or reflection-based `RegisterType(Type)`. Delegate overloads of `RegisterHasIdMessage<T>` accept your delegates directly.
3. **You write the header yourself** in manual implementations: header byte first (`MessageWireFormat.ComposeHeaderByte`), then the 3-byte **big-endian** (most-significant byte first) MessageId value.

Duplicate registration of the same type throws `InvalidOperationException`.

### Serialization contexts (custom serializers)

Inside hand-written `Serialize`/`Deserialize` implementations, `SerializeContext` and `DeserializeContext` carry the shared/cyclic reference bookkeeping: `SerializeContext.TryGetObjectId(object, out int)` / `RegisterObject(object)` and `DeserializeContext.RegisterNewObject(object)` / `GetObject(int)`. `MessageSerializer.ReferenceKind` enumerates the reference tags written for shared vs. new objects. Use them exactly symmetrically or references will not round-trip.

### Low-level wire types

Touch these only for custom framing tools, wire inspectors, or manual implementations:

- `MessageWireFormat` — header sizes (`NonIdHeaderSize` 1, `IdHeaderSize` 4, `GenericIdHeaderSize` 7), masks, and helpers: `ComposeHeaderByte(flags, category)`, `ComposeMessageId(flags, category, value)`, `GetFlags`, `GetCategory`, `HasEmbeddedMessageId`, `IsGenericMessage`. Reverse: `TryReadKind`, `TryReadCategory`, `TryReadMessageId`, `TryReadClassId`, `TryReadHeader` (all `bool`, no exceptions).
- `MessageFlag` — the header's high-nibble flags: `NonIdMessage`, `Standalone`, `Parent`, `Child`, `IdMessage` (the three ID-bearing kinds), `Generic` (reserved flag-nibble value 0 — `MessageWireFormat.IsGenericMessage(headerByte)` recognizes generic messages by it, then the 3 ClassId bytes select the construction).
- `MessageIdHash` — the FNV-1a 24-bit hash (constants `OffsetBasis`, `Prime`) that derives IDs from full names.

Header layouts: byte 0 = flags (high nibble) + category (low nibble); ID messages append a 3-byte **big-endian** MessageId value; generic messages append a further 3-byte **big-endian** ClassId. Payload is little-endian; strings are strict UTF-8 with a signed length prefix (`-1` = null).

### Auto-registration mechanics

Generated code emits a `[ModuleInitializer]` per assembly that registers every declared message and construction — the polyfill `ModuleInitializerAttribute` ships in the Core package for older toolchains. The CLR runs a module initializer **at first use, not at assembly load**: just before the first method execution or static field access in that assembly. Consequences: no registration code is needed in normal apps; a bad registration (e.g. cross-assembly duplicate wire ID) surfaces as `TypeInitializationException` on first use, not at the call site; and a **receive-only process** that references protocol types only through `typeof` (a typical handler table) sees an empty dispatch table on its first frame — it gets `KeyNotFoundException` whose message names the cause, and the fix is `MessageSerializer.RegisterAssembly(typeof(SomeProtocolMessage).Assembly)` once at startup (idempotent; on netstandard2.1 and net6.0 it runs `RuntimeHelpers.RunModuleConstructor`).

### Unity / netstandard2.1 profile

- Unity Package Manager doesn't consume NuGet directly — restore via NuGetForUnity / a local feed, or copy the built `netstandard2.1` DLLs.
- Since 3.2.0 the generator references Roslyn 4.3 (bundled with Unity 6), so standard packages work in Unity without special builds.
- On runtimes without `CollectionsMarshal`, the generator emits a fallback path (slower but allocation-equivalent). `Serialize`/`Deserialize`/`SerializePooled` behave identically; only raw throughput differs slightly.
- **IL2CPP / managed stripping (3.6.1):** both `MessageProtocol` and `MessageProtocol.Core` packages ship `unity~/link.xml`, which roots `MessageProtocol.Core` whole — the runtime keeps reflection fallbacks (`RegisterType`, `CreateDelegate`, `RegisterAssembly`) that the linker cannot see. Copy it to `Assets/MessageProtocol/link.xml` when stripping is enabled. Unity reads only files named exactly `link.xml` under `Assets/`; a copy inside `Packages/` (or any other filename) is ignored, so the copy into `Assets/` is yours to make. If you already have a `link.xml`, put this one in a different folder under `Assets/` — Unity merges all of them.
- **Your message types are not rooted by that file.** Generate a manifest of every consumer `IMessageSerializable<>` implementation from a built assembly: `MessageProtocol.UnityLink --assembly <your.dll> --out Assets/MessageProtocol.Consumer/link.xml`, then verify with `--check Assets/MessageProtocol.Consumer/link.xml`. `--out` rejects any filename other than `link.xml`. The checker fails on `preserve="nothing"`, a wrong container assembly, a root-level `<type>`, a Core assembly-name mismatch, or a missing type, and reports an unloadable consumer assembly as `cannot verify` (exit 3) rather than passing. The tool ships in the repository (`Test/MessageProtocol.UnityLink`), not in the NuGet package.
- Full procedure (UPM-compatible layout, two-file workflow, stripping symptoms): `Document/Guides/Unity-Integration.md`.
