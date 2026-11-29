extern alias generator;

using generator::MessageProtocol.CodeGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using MessageProtocol.Serialize;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// MP-F10: several protocols (modules) in one process, each with its own MessageId space.
/// <para>
/// The fixtures are real protocol assemblies built by the real generator at test time and loaded from memory, because a scope is
/// declared per assembly (<c>[assembly: MessageProtocolScope]</c>) — a type in this test assembly could not be scoped without
/// changing every other test. Both alpha and beta messages carry the SAME wire MessageId; only the scope tells them apart, which is
/// the whole feature. Nothing here is unloadable, so the ids live in a dedicated band (0x7EA6xx) that the rest of the corpus and
/// the other test classes never touch.
/// </para>
/// </summary>
public class ProtocolScopeTests
{
    const uint SharedMessageIdValue = 0x7EA610;   // alpha and beta both register this value
    const uint AlphaOnlyMessageIdValue = 0x7EA611; // alpha only — a frame no other scope can claim
    const uint ScopedEnvelopeMessageIdValue = 0x7EA620; // the generic probe protocol's declaration (two constructions)
    const uint ClaimProbeMessageIdValue = 0x7EA6F0;
    const uint ClaimOtherMessageIdValue = 0x7EA6F1;
    const uint ReflectionMessageIdValue = 0x7EA6F3;

    static readonly Lazy<ProbeProtocols> Protocols = new(EmitProtocols, isThreadSafe: true);

    sealed record ProbeProtocols(
        Assembly Alpha,
        Assembly Beta,
        Assembly Generic,
        string AlphaGenerated,
        string BetaGenerated,
        string GenericGenerated);

    /// <summary>The composed wire id a message id value takes when it is registered (header byte included).</summary>
    static uint WireId(uint messageIdValue)
    {
        return MessageWireFormat.ComposeMessageId(MessageFlag.Standalone, (byte)MessageCategory.Category0, messageIdValue);
    }

    // ---------------- default scope is untouched ----------------

    [Fact]
    public void the_default_scope_is_the_historical_singleton()
    {
        Assert.Equal("default", ProtocolScope.Default.ProtocolId.Value);

        // Looking the default id up by name must reach the one instance the static API forwards to — otherwise a caller that
        // names "default" would get an empty second scope and read a silently empty catalog.
        Assert.Same(ProtocolScope.Default, ProtocolScope.For("default"));
        Assert.Same(ProtocolScope.Default, ProtocolScope.For(MessageProtocolId.Default));

        // A blank id is an argument error at the boundary, not a scope named " ".
        Assert.Throws<ArgumentNullException>(() => ProtocolScope.For((string)null!));
        Assert.Throws<ArgumentException>(() => ProtocolScope.For("   "));
    }

    // ---------------- isolation: same id, different type ----------------

    [Fact]
    public void the_same_message_id_resolves_to_each_scopes_own_type()
    {
        ProbeProtocols protocols = Protocols.Value;
        ProtocolScope alpha = ProtocolScope.For("probe-alpha");
        ProtocolScope beta = ProtocolScope.For("probe-beta");

        Assert.NotEqual(
            AlphaMessageType(protocols).FullName,
            BetaMessageType(protocols).FullName);

        // One frame, two protocols: identical bytes, and the scope decides which CLR type they mean.
        byte[] frame = StandaloneFrame(SharedMessageIdValue, value: 21);

        object decodedByAlpha = alpha.Deserialize(frame);
        object decodedByBeta = beta.Deserialize(frame);

        Assert.Equal(AlphaMessageType(protocols), decodedByAlpha.GetType());
        Assert.Equal(BetaMessageType(protocols), decodedByBeta.GetType());
        Assert.Equal(21, ReadValue(decodedByAlpha));
        Assert.Equal(21, ReadValue(decodedByBeta));

        // The default scope never saw either registration, so the id is unknown there rather than resolving to a guess.
        Assert.False(ProtocolScope.Default.Contains(WireId(SharedMessageIdValue)));
        Assert.True(alpha.Contains(WireId(SharedMessageIdValue)));
        Assert.True(beta.Contains(WireId(SharedMessageIdValue)));
    }

    // ---------------- cross-scope messages are rejected, with a diagnostic code ----------------

    [Fact]
    public void a_frame_from_another_scope_is_rejected_with_the_frame_diagnostic_code()
    {
        _ = Protocols.Value; // the alpha/beta registrations are what make the lookup below able to name an owner
        byte[] alphaOnlyFrame = StandaloneFrame(AlphaOnlyMessageIdValue, value: 7);

        // The default scope is not a fallback for a scoped frame.
        var rejectedByDefault = Assert.Throws<ProtocolScopeMismatchException>(() => MessageSerializer.Deserialize(alphaOnlyFrame));
        Assert.Equal(ProtocolScopeMismatchException.FrameOwnershipCode, rejectedByDefault.DiagnosticCode);
        Assert.Contains("probe-alpha", rejectedByDefault.Message);
        Assert.Contains("default", rejectedByDefault.Message);

        // Nor is an unrelated scope: the rejection names the protocol that would have understood the frame.
        ProtocolScope other = ProtocolScope.For("probe-gamma");
        var rejectedByOther = Assert.Throws<ProtocolScopeMismatchException>(() => other.Deserialize(alphaOnlyFrame));
        Assert.Equal(ProtocolScopeMismatchException.FrameOwnershipCode, rejectedByOther.DiagnosticCode);
        Assert.Contains("probe-alpha", rejectedByOther.Message);
        Assert.Contains("probe-gamma", rejectedByOther.Message);

        // Same published exception contract as an unknown id (callers catch KeyNotFoundException), and nothing was registered by
        // the failed lookups.
        Assert.IsAssignableFrom<KeyNotFoundException>(rejectedByOther);
        Assert.False(other.Contains(WireId(AlphaOnlyMessageIdValue)));
        Assert.True(ProtocolScope.For("probe-alpha").Contains(WireId(AlphaOnlyMessageIdValue)));

        // Sanity: inside its own scope the same frame decodes.
        Assert.Equal(7, ReadValue(ProtocolScope.For("probe-alpha").Deserialize(alphaOnlyFrame)));
    }

    // ---------------- a type belongs to exactly one scope ----------------

    [Fact]
    public void registering_a_type_into_a_second_scope_is_rejected_and_changes_nothing()
    {
        ProbeProtocols protocols = Protocols.Value;
        ProtocolScope alpha = ProtocolScope.For("probe-alpha");
        ProtocolScope beta = ProtocolScope.For("probe-beta");
        ProtocolScope fresh = ProtocolScope.For("probe-delta");

        Type alphaMessage = AlphaMessageType(protocols);

        // Object dispatch would happily serialize an alpha message into the beta table; the ownership check is what stops two
        // scopes from holding the same CLR type with two different ids.
        var rejected = Assert.Throws<ProtocolScopeMismatchException>(() => fresh.RegisterType(alphaMessage));
        Assert.Equal(ProtocolScopeMismatchException.TypeOwnershipCode, rejected.DiagnosticCode);
        Assert.Contains("probe-alpha", rejected.Message);

        // Rollback probe: the refusal must leave every table as it was — no half-registration in the refused scope, and the owner
        // still routes its own frames.
        Assert.False(fresh.Contains(WireId(SharedMessageIdValue)));
        Assert.False(fresh.Contains(WireId(AlphaOnlyMessageIdValue)));
        Assert.Empty(MessageCatalog.Snapshot(fresh));
        Assert.True(alpha.Contains(WireId(SharedMessageIdValue)));
        Assert.Equal(
            21,
            ReadValue(alpha.Deserialize(StandaloneFrame(SharedMessageIdValue, value: 21))));

        // Writing into beta for a beta type still works — the refusal was about the type, not about the scope being closed.
        Assert.True(beta.Contains(WireId(SharedMessageIdValue)));
    }

    [Fact]
    public void a_failed_registration_releases_the_type_claim_so_the_retry_succeeds()
    {
        ProtocolScope alpha = ProtocolScope.For("probe-alpha");

        // The id is already taken in this scope by the generated alpha message, so this registration fails after the type claim.
        Assert.Throws<InvalidOperationException>(() =>
            alpha.RegisterHasIdMessage<ScopeClaimProbeMessage>(
                ScopeClaimProbeMessage.Serialize,
                ScopeClaimProbeMessage.Deserialize,
                WireId(SharedMessageIdValue)));

        // A leaked claim would make this retry fail with MSGPROT101 ("owned by probe-alpha") even though the first attempt never
        // registered anything — the failed attempt must release its claim.
        alpha.RegisterHasIdMessage<ScopeClaimProbeMessage>(
            ScopeClaimProbeMessage.Serialize,
            ScopeClaimProbeMessage.Deserialize,
            WireId(ClaimProbeMessageIdValue));

        Assert.True(alpha.Contains(WireId(ClaimProbeMessageIdValue)));
        Assert.Same(alpha, ProtocolScope.FindOwner(typeof(ScopeClaimProbeMessage)));

        // And the registration is live, not just recorded: same frame shape, this protocol's scope decodes it to this type.
        var decoded = Assert.IsType<ScopeClaimProbeMessage>(
            alpha.Deserialize(StandaloneFrame(ClaimProbeMessageIdValue, value: 5)));
        Assert.Equal(5, decoded.Value);
    }

    [Fact]
    public void a_failed_registration_releases_the_type_claim_for_another_scope()
    {
        ProtocolScope first = ProtocolScope.For("probe-release-first");
        ProtocolScope second = ProtocolScope.For("probe-release-second");

        // Validation rejects a NonId-flagged id on a HasId registration, and it runs *after* the type claim: the attempt fails
        // without publishing anything, so the claim is the only trace it leaves.
        Assert.Throws<InvalidOperationException>(() =>
            first.RegisterHasIdMessage<ScopeClaimOtherProbeMessage>(
                ScopeClaimOtherProbeMessage.Serialize,
                ScopeClaimOtherProbeMessage.Deserialize,
                MessageWireFormat.ComposeMessageId(MessageFlag.NonIdMessage, (byte)MessageCategory.Category0, 0)));

        // Retrying in the same scope cannot observe a leaked claim — the scope that leaked it is already the owner, and
        // ClaimTypeOwnership treats "this scope already owns it" as success. A different scope can: a leaked claim would refuse
        // this registration with MSGPROT101 naming probe-release-first even though nothing was ever published for the type.
        second.RegisterHasIdMessage<ScopeClaimOtherProbeMessage>(
            ScopeClaimOtherProbeMessage.Serialize,
            ScopeClaimOtherProbeMessage.Deserialize,
            WireId(ClaimOtherMessageIdValue));

        Assert.Same(second, ProtocolScope.FindOwner(typeof(ScopeClaimOtherProbeMessage)));
        Assert.False(first.Contains(WireId(ClaimOtherMessageIdValue)));
        Assert.Empty(MessageCatalog.Snapshot(first));
        Assert.Equal(9, ReadValue(second.Deserialize(StandaloneFrame(ClaimOtherMessageIdValue, value: 9))));
    }

    // ---------------- scoped generic constructions (ADR-0013 §6) ----------------

    [Fact]
    public void a_scoped_generic_construction_round_trips_through_its_scope()
    {
        ProbeProtocols protocols = Protocols.Value;
        ProtocolScope scope = ProtocolScope.For("probe-generic");
        Type intConstruction = ScopedEnvelopeType(protocols, typeof(int));

        // The construction was registered into probe-generic only. The generated write path read the construction ClassId from the
        // default scope, where it is 0, so serializing threw "not registered" on the first byte of every scoped generic message.
        // A generic declaration keys its frames by its declared id (it is not composed with a flag byte), unlike a standalone message.
        Assert.True(scope.Contains(ScopedEnvelopeMessageIdValue));
        Assert.False(ProtocolScope.Default.Contains(ScopedEnvelopeMessageIdValue));

        byte[] frame = scope.Serialize(CreateEnvelope(intConstruction, value: 17));

        // 4-byte wire header, then the 3-byte construction ClassId this assembly registered (1).
        Assert.Equal(0x00, frame[0]);
        Assert.Equal(0x7E, frame[1]);
        Assert.Equal(0xA6, frame[2]);
        Assert.Equal(0x20, frame[3]);
        Assert.Equal(17, ReadValue(scope.Deserialize(frame)));

        // A second construction of the same declaration lives beside the first, with its own class id and payload.
        Type longConstruction = ScopedEnvelopeType(protocols, typeof(long));
        byte[] longFrame = scope.Serialize(CreateEnvelope(longConstruction, value: 23));
        Assert.Equal(0x02, longFrame[6]);
        Assert.Equal(longConstruction, scope.Deserialize(longFrame).GetType());
        Assert.Equal(23, ReadValue(scope.Deserialize(longFrame)));
    }

    [Fact]
    public void a_frame_of_another_construction_of_the_same_declaration_is_rejected()
    {
        ProbeProtocols protocols = Protocols.Value;
        ProtocolScope scope = ProtocolScope.For("probe-generic");
        Type intConstruction = ScopedEnvelopeType(protocols, typeof(int));
        Type longConstruction = ScopedEnvelopeType(protocols, typeof(long));

        // Same MessageId, same payload shape: only the 3-byte construction ClassId tells these two apart.
        byte[] longFrame = scope.Serialize(CreateEnvelope(longConstruction, value: 4));
        Assert.Equal(longConstruction, scope.Deserialize(longFrame).GetType());

        // Object dispatch routes on (MessageId, ClassId) and is safe by construction. A direct typed read has no routing to do that
        // for it, so the header check is the only gate (KI-5) — and while the expected ClassId came from the default scope it was 0,
        // which disables the check and silently reinterprets the long construction's frame as the int construction.
        var rejected = Assert.Throws<TargetInvocationException>(() => DeserializeAs(intConstruction, longFrame));
        var invalid = Assert.IsType<InvalidDataException>(rejected.InnerException);
        Assert.Contains("0x000002", invalid.Message);
        Assert.Contains("0x000001", invalid.Message);
        Assert.Contains("ScopedEnvelope", invalid.Message);
    }

    [Fact]
    public void the_catalog_answers_per_scope_and_the_default_catalog_is_unchanged()
    {
        ProbeProtocols protocols = Protocols.Value;
        ProtocolScope alpha = ProtocolScope.For("probe-alpha");
        ProtocolScope beta = ProtocolScope.For("probe-beta");

        IReadOnlyList<MessageContract> alphaContracts = MessageCatalog.Snapshot(alpha);
        Assert.Equal(
            new[] { WireId(SharedMessageIdValue), WireId(AlphaOnlyMessageIdValue) }.OrderBy(static id => id),
            alphaContracts.Select(static c => c.MessageId));
        Assert.All(alphaContracts, static contract => Assert.False(string.IsNullOrEmpty(contract.LayoutFingerprint)));

        IReadOnlyList<MessageContract> betaContracts = MessageCatalog.Snapshot(beta);
        MessageContract betaShared = Assert.Single(betaContracts);
        Assert.Equal(WireId(SharedMessageIdValue), betaShared.MessageId);

        // Same id, different protocols, different types: the catalog keeps them apart by scope instead of merging or rejecting.
        MessageContract alphaShared = Assert.Single(alphaContracts, static c => c.MessageId == WireId(SharedMessageIdValue));
        Assert.NotEqual(alphaShared.TypeName, betaShared.TypeName);

        // The no-argument overload still answers for the default scope, so the golden file and every existing Verify caller are
        // untouched by scoped protocols in the process.
        Assert.DoesNotContain(MessageCatalog.Snapshot(), static c => c.MessageId == WireId(AlphaOnlyMessageIdValue));
        string golden = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Contracts", "message-catalog.json")).Replace("\r\n", "\n");
        string reviewed = MessageProtocol.ContractSnapshot.ContractSnapshotFile.Serialize(
            Contracts.ReviewedContracts.Filter(MessageCatalog.Snapshot()));
        Assert.Equal(golden, reviewed);

        // Verify works per scope: a peer's snapshot is checked against the tables that will route its frames.
        Assert.Empty(MessageCatalog.Verify(alphaContracts, alpha));
        Assert.NotEmpty(MessageCatalog.Verify(alphaContracts, beta));

        // Only scopes that actually hold declared contracts are protocols of this process.
        IReadOnlyList<MessageProtocolId> protocolIds = MessageCatalog.ProtocolIds();
        Assert.Contains(protocolIds, static id => id.Value == "probe-alpha");
        Assert.Contains(protocolIds, static id => id.Value == "probe-beta");
        Assert.DoesNotContain(protocolIds, static id => id.Value == "probe-delta");
        Assert.Equal(protocolIds.OrderBy(static id => id.Value, StringComparer.Ordinal), protocolIds);
    }

    // ---------------- generator ----------------

    [Fact]
    public void a_scoped_assembly_registers_into_its_scope_and_leaves_the_default_output_byte_identical()
    {
        ProbeProtocols protocols = Protocols.Value;

        // Scoped: the registration names the scope at the call site, so it cannot depend on module-initializer ordering.
        Assert.Contains("ProtocolScope.For(\"probe-alpha\").RegisterHasIdMessage<", protocols.AlphaGenerated);
        Assert.DoesNotContain("MessageSerializer.RegisterHasIdMessage<", protocols.AlphaGenerated);
        Assert.Contains("ProtocolScope.For(\"probe-beta\").RegisterHasIdMessage<", protocols.BetaGenerated);

        // Default: the same message in an assembly without the attribute emits exactly the historical call.
        string unscoped = EmitProtocol("ScopeProbeUnscoped", """
            using MessageProtocol;

            namespace ProbeNs
            {
                [Message(MessageKind.Standalone, 0x7EA620)]
                public partial class UnscopedMessage
                {
                    public int Value { get; set; }
                }
            }
            """).Generated;

        Assert.Contains("MessageSerializer.RegisterHasIdMessage<UnscopedMessage>(", unscoped);
        Assert.DoesNotContain("ProtocolScope.For(", unscoped);
    }

    [Fact]
    public void the_generated_generic_class_id_lookup_follows_the_assembly_scope()
    {
        ProbeProtocols protocols = Protocols.Value;

        // Both the write path (class id to write) and the read path (expected class id for the KI-5 gate) name the scope the
        // assembly registered into. A default-scope lookup gives 0 there, which throws on write and sleeps the gate on read.
        Assert.Contains("ProtocolScope.For(\"probe-generic\").GetGenericClassId<ScopedEnvelope<T>>()", protocols.GenericGenerated);
        Assert.DoesNotContain("MessageSerializer.GetGenericClassId<", protocols.GenericGenerated);

        // The guidance the write path throws must name a call that fills the same registry, or a scoped user follows it into the
        // default scope and meets the identical exception. It is emitted as a C# string literal, so its inner quotes are escaped.
        Assert.Contains(
            "ProtocolScope.For(\\\"probe-generic\\\").RegisterGenericConstruction at startup",
            protocols.GenericGenerated);

        // Default scope: the historical receiver, unchanged.
        string unscoped = EmitProtocol("ScopeProbeGenericUnscoped", """
            using MessageProtocol;

            namespace ProbeNs
            {
                [Message(MessageKind.Standalone, 0x7EA623)]
                [GenericMessage(typeof(UnscopedEnvelope<int>), ClassId = 1)]
                public partial class UnscopedEnvelope<T>
                {
                    public int Value { get; set; }
                }
            }
            """).Generated;

        Assert.Contains("MessageSerializer.GetGenericClassId<UnscopedEnvelope<T>>()", unscoped);
        Assert.Contains("or call MessageSerializer.RegisterGenericConstruction at startup.", unscoped);
        Assert.DoesNotContain("ProtocolScope.For(", unscoped);
    }

    [Fact]
    public void the_layout_fingerprint_does_not_depend_on_the_scope()
    {
        const string Message = """
            namespace ProbeNs
            {
                [Message(MessageKind.Standalone, 0x7EA621)]
                public partial class FingerprintMessage
                {
                    public int Value { get; set; }
                }
            }
            """;

        string scoped = EmitProtocol("ScopeProbeFingerprintScoped", "using MessageProtocol;\n\n[assembly: MessageProtocolScope(\"probe-fingerprint\")]\n\n" + Message).Generated;
        string unscoped = EmitProtocol("ScopeProbeFingerprintUnscoped", "using MessageProtocol;\n\n" + Message).Generated;

        // The fingerprint describes the wire layout, and the wire carries no protocol tag: a scoped message must hash the same as
        // its default-scope twin, otherwise the same message in two protocols would look like contract drift.
        Assert.Equal(FingerprintOf(scoped), FingerprintOf(unscoped));
        Assert.NotEmpty(FingerprintOf(scoped));
    }

    [Fact]
    public void an_invalid_protocol_scope_id_is_a_build_error_instead_of_a_load_time_crash()
    {
        // The registration runs in a module initializer: accepting a blank id would make ProtocolScope.For throw while the
        // consumer's assembly loads (TypeInitializationException), far from the declaration that caused it.
        var result = CompileProtocol("ScopeProbeInvalidScope", """
            using MessageProtocol;

            [assembly: MessageProtocolScope("")]
            namespace ProbeNs
            {
                [Message(MessageKind.Standalone, 0x7EA622)]
                public partial class InvalidScopeMessage
                {
                    public int Value { get; set; }
                }
            }
            """);

        var diagnostic = Assert.Single(result.Diagnostics, static d => d.Id == "MSGPROT024");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("non-empty protocol name", diagnostic.GetMessage());

        // Entity name is a source-location report, not a crash report: it points at the offending attribute.
        Assert.NotNull(diagnostic.Location.SourceTree);

        // The fallback keeps the emitted registration valid (default scope) so the diagnostic is the only thing the build sees.
        Assert.Contains("MessageSerializer.RegisterHasIdMessage<InvalidScopeMessage>(", result.Generated);
    }

    // ---------------- delegated entry points ----------------

    [Fact]
    public void an_id_owned_by_two_other_scopes_is_unknown_rather_than_a_guess()
    {
        ProbeProtocols protocols = Protocols.Value;
        ProtocolScope third = ProtocolScope.For("probe-two-owner");
        byte[] shared = StandaloneFrame(SharedMessageIdValue, value: 3);

        // alpha and beta both route this id (that is the feature), so naming one of them as the owner would be a guess. The frame
        // stays an unknown id — the published KeyNotFoundException, not the frame-ownership diagnostic — and nothing registers.
        Assert.True(ProtocolScope.For("probe-alpha").Contains(WireId(SharedMessageIdValue)));
        Assert.True(ProtocolScope.For("probe-beta").Contains(WireId(SharedMessageIdValue)));

        var rejected = Assert.Throws<KeyNotFoundException>(() => third.Deserialize(shared));
        Assert.False(rejected is ProtocolScopeMismatchException);
        Assert.Contains(WireId(SharedMessageIdValue).ToString(), rejected.Message);
        Assert.DoesNotContain("belongs to that protocol", rejected.Message);
        Assert.False(third.Contains(WireId(SharedMessageIdValue)));
        Assert.Empty(MessageCatalog.Snapshot(third));
        Assert.Equal(21, ReadValue(ProtocolScope.For("probe-alpha").Deserialize(StandaloneFrame(SharedMessageIdValue, value: 21))));
        _ = protocols;
    }

    [Fact]
    public void an_unregistered_type_names_a_registration_call_on_the_scope_it_will_be_used_in()
    {
        ProtocolScope named = ProtocolScope.For("probe-guidance");

        // No scope owns this type, so the named-scope path reaches the guidance instead of the ownership diagnostic.
        var namedRejected = Assert.Throws<InvalidOperationException>(() => named.Serialize(new ScopeUnregisteredProbeMessage()));
        Assert.Contains("is not registered for serialization", namedRejected.Message);
        Assert.Contains("ProtocolScope.For(\"probe-guidance\").RegisterType(typeof(ScopeUnregisteredProbeMessage))", namedRejected.Message);
        Assert.DoesNotContain("call MessageSerializer.RegisterType", namedRejected.Message);
    }

    [Fact]
    public void the_scope_delegated_entry_points_route_into_the_scope()
    {
        ProbeProtocols protocols = Protocols.Value;
        ProtocolScope alpha = ProtocolScope.For("probe-alpha");
        Type alphaMessageType = AlphaMessageType(protocols);
        object message = Activator.CreateInstance(alphaMessageType)!;
        alphaMessageType.GetProperty("Value")!.SetValue(message, 33);

        using (PooledBuffer pooled = alpha.SerializePooled(message))
        {
            Assert.Equal(33, ReadValue(alpha.Deserialize(pooled.ToArray())));
        }

        var writer = MessageBufferWriter.Create();
        try
        {
            alpha.SerializeToWriter(message, ref writer);
            byte[] frame = writer.ToArray();

            // Full-consumption entry: the same frame decodes, one extra byte is a trailing-byte rejection.
            Assert.Equal(33, ReadValue(alpha.DeserializeExact(frame)));
            Assert.Throws<InvalidDataException>(() => alpha.DeserializeExact(frame.Concat(new byte[] { 0 }).ToArray()));

            // Nested dispatch by the header at the reader's position, resolved in this scope.
            var reader = new MessageBufferReader(frame);
            Assert.Equal(33, ReadValue(alpha.DeserializeFromReader(ref reader)));
        }
        finally
        {
            writer.Dispose();
        }
    }

    [Fact]
    public void the_reflection_registration_overloads_publish_into_their_own_scope()
    {
        ProtocolScope scope = ProtocolScope.For("probe-reflection");

        // No delegates supplied: the parameterless overload reads the type's own static contract — the path a manually
        // implemented message takes — and it must publish into the scope it was called on.
        scope.RegisterHasIdMessage<ScopeReflectionProbeMessage>();
        Assert.True(scope.Contains(WireId(ReflectionMessageIdValue)));
        Assert.Equal(11, ReadValue(scope.Deserialize(StandaloneFrame(ReflectionMessageIdValue, value: 11))));

        // NonId has no id to route by, so only the writer invoker is published: the scope can write such a frame, but a reader has to
        // be handed the type. What this checks is that the writer registration landed in the scope it was called on.
        scope.RegisterNonIdMessage<ScopeReflectionNonIdProbeMessage>();
        var nonId = new ScopeReflectionNonIdProbeMessage { Value = 12 };
        byte[] frame = scope.SerializePooled(nonId).ToArray();
        Assert.Equal(0x10, frame[0]);
        var reader = new MessageBufferReader(frame);
        Assert.Equal(12, ScopeReflectionNonIdProbeMessage.Deserialize(ref reader).Value);
    }

    // ---------------- fixtures ----------------

    static ProbeProtocols EmitProtocols()
    {
        var alpha = EmitProtocol("ScopeProbeAlpha", """
            using MessageProtocol;

            [assembly: MessageProtocolScope("probe-alpha")]

            namespace ScopeProbeAlpha
            {
                [Message(MessageKind.Standalone, 0x7EA610)]
                public partial class AlphaMessage
                {
                    public int Value { get; set; }
                }

                [Message(MessageKind.Standalone, 0x7EA611)]
                public partial class AlphaOnlyMessage
                {
                    public int Value { get; set; }
                }
            }
            """);

        var beta = EmitProtocol("ScopeProbeBeta", """
            using MessageProtocol;

            [assembly: MessageProtocolScope("probe-beta")]

            namespace ScopeProbeBeta
            {
                [Message(MessageKind.Standalone, 0x7EA610)]
                public partial class BetaMessage
                {
                    public int Value { get; set; }
                }
            }
            """);

        // The generic declaration gets its own scope: the catalog files a generic declaration under its declared id, so folding it
        // into alpha would silently change alpha's contract rows instead of testing the scoped lookup this protocol is here for.
        var generic = EmitProtocol("ScopeProbeGeneric", """
            using MessageProtocol;

            [assembly: MessageProtocolScope("probe-generic")]

            namespace ScopeProbeGeneric
            {
                [Message(MessageKind.Standalone, 0x7EA620)]
                [GenericMessage(typeof(ScopedEnvelope<int>), ClassId = 1)]
                [GenericMessage(typeof(ScopedEnvelope<long>), ClassId = 2)]
                public partial class ScopedEnvelope<T>
                {
                    public int Value { get; set; }
                }
            }
            """);

        return new ProbeProtocols(
            LoadProtocol(alpha.Image),
            LoadProtocol(beta.Image),
            LoadProtocol(generic.Image),
            alpha.Generated,
            beta.Generated,
            generic.Generated);
    }

    static Type AlphaMessageType(ProbeProtocols protocols)
    {
        return protocols.Alpha.GetType("ScopeProbeAlpha.AlphaMessage", throwOnError: true)!;
    }

    static Type BetaMessageType(ProbeProtocols protocols)
    {
        return protocols.Beta.GetType("ScopeProbeBeta.BetaMessage", throwOnError: true)!;
    }

    /// <summary>The closed construction of the generic probe protocol's declaration.</summary>
    static Type ScopedEnvelopeType(ProbeProtocols protocols, Type argument)
    {
        return protocols.Generic
            .GetType("ScopeProbeGeneric.ScopedEnvelope`1", throwOnError: true)!
            .MakeGenericType(argument);
    }

    static object CreateEnvelope(Type closedConstruction, int value)
    {
        object message = Activator.CreateInstance(closedConstruction)!;
        closedConstruction.GetProperty("Value")!.SetValue(message, value);
        return message;
    }

    /// <summary>Calls the generated <c>Deserialize(byte[])</c> of a closed construction, unwrapping the reflection wrapper.</summary>
    static object DeserializeAs(Type closedConstruction, byte[] frame)
    {
        return closedConstruction.GetMethod("Deserialize", new[] { typeof(byte[]) })!.Invoke(null, new object[] { frame })!;
    }

    static int ReadValue(object message)
    {
        return (int)message.GetType().GetProperty("Value")!.GetValue(message)!;
    }

    /// <summary>A Standalone frame: the 4 wire header bytes followed by the message's single int32 payload.</summary>
    static byte[] StandaloneFrame(uint messageIdValue, int value)
    {
        uint wireId = MessageWireFormat.ComposeMessageId(MessageFlag.Standalone, (byte)MessageCategory.Category0, messageIdValue);
        byte[] frame = new byte[8];
        frame[0] = (byte)(wireId >> 24);
        frame[1] = (byte)(wireId >> 16);
        frame[2] = (byte)(wireId >> 8);
        frame[3] = (byte)wireId;
        BitConverter.TryWriteBytes(frame.AsSpan(4), value);
        return frame;
    }

    /// <summary>
    /// Runs the real generator over <paramref name="source"/>. The assembly-level attribute needs the top-level source, so
    /// <see cref="GeneratorProbe"/> (which wraps the source in a namespace) cannot be used here.
    /// </summary>
    static (string Generated, byte[] Image) EmitProtocol(string assemblyName, string source)
    {
        var result = CompileProtocol(assemblyName, source);
        Assert.True(result.Image.Length > 0, "the protocol assembly did not emit");
        return (result.Generated, result.Image);
    }

    static (ImmutableArray<Diagnostic> Diagnostics, string Generated, byte[] Image) CompileProtocol(string assemblyName, string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(static p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToList();
        references.Add(MetadataReference.CreateFromFile(typeof(MessageSerializer).Assembly.Location));

        var compilation = CSharpCompilation.Create(
            assemblyName,
            new[] { CSharpSyntaxTree.ParseText(source) },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        CSharpGeneratorDriver driver = CSharpGeneratorDriver.Create(new MessageCodeGenerator().AsSourceGenerator());
        driver = (CSharpGeneratorDriver)driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

        Assert.DoesNotContain(diagnostics, static d => d.Id == "AD0001");

        string generated = string.Concat(
            driver.GetRunResult().Results.SelectMany(static r => r.GeneratedSources).Select(static s => s.SourceText.ToString()));

        // A reported MSGPROT diagnostic is the point of one test, so the emit step is what must stay silent: errors in generated
        // code would otherwise be swallowed by an empty image.
        var emitErrors = updated.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (emitErrors.Length > 0)
        {
            Assert.True(
                diagnostics.Any(static d => d.Severity == DiagnosticSeverity.Error),
                string.Join(Environment.NewLine, emitErrors.Select(static d => d.ToString())));
            return (diagnostics, generated, Array.Empty<byte>());
        }

        using var peStream = new MemoryStream();
        var emitResult = updated.Emit(peStream);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics.Select(static d => d.ToString())));
        return (diagnostics, generated, peStream.ToArray());
    }

    /// <summary>Loads the image and runs its module initializers, which is what performs the scoped registrations.</summary>
    static Assembly LoadProtocol(byte[] image)
    {
        Assembly assembly = Assembly.Load(image);
        MessageSerializer.RegisterAssembly(assembly);
        return assembly;
    }

    static string FingerprintOf(string generated)
    {
        const string marker = "LayoutFingerprint = \"";
        int start = generated.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        int end = generated.IndexOf('"', start);
        return generated.Substring(start, end - start);
    }
}

/// <summary>
/// Hand-written id-bearing message used to probe registration failure and rollback inside a scope: it is never generated, so the
/// test controls exactly when and into which scope it registers. The delegates are real (a 4-byte header plus an int32 payload),
/// so a successful registration is proven by decoding a frame, not only by table inspection.
/// </summary>
public sealed class ScopeClaimProbeMessage : IHasIdMessageSerializable<ScopeClaimProbeMessage>
{    public int Value { get; set; }

    public static uint MessageId => MessageWireFormat.ComposeMessageId(MessageFlag.Standalone, (byte)MessageCategory.Category0, 0x7EA6F0);

    public static void Serialize(ScopeClaimProbeMessage message, ref MessageBufferWriter writer)
    {
        uint wireId = MessageId;
        writer.WriteByte((byte)(wireId >> 24));
        writer.WriteByte((byte)(wireId >> 16));
        writer.WriteByte((byte)(wireId >> 8));
        writer.WriteByte((byte)wireId);
        writer.WriteInt32(message.Value);
    }

    public static ScopeClaimProbeMessage Deserialize(ref MessageBufferReader reader)
    {
        reader.ReadByte();
        reader.ReadByte();
        reader.ReadByte();
        reader.ReadByte();
        return new ScopeClaimProbeMessage { Value = reader.ReadInt32() };
    }
}

/// <summary>
/// Second registration probe: never owned by any scope until its test registers it, so a claim leaked by a failed attempt is
/// observable from a *different* scope (the same-scope retry cannot see the leak).
/// </summary>
public sealed class ScopeClaimOtherProbeMessage : IHasIdMessageSerializable<ScopeClaimOtherProbeMessage>
{
    public int Value { get; set; }

    public static uint MessageId => MessageWireFormat.ComposeMessageId(MessageFlag.Standalone, (byte)MessageCategory.Category0, 0x7EA6F1);

    public static void Serialize(ScopeClaimOtherProbeMessage message, ref MessageBufferWriter writer)
    {
        uint wireId = MessageId;
        writer.WriteByte((byte)(wireId >> 24));
        writer.WriteByte((byte)(wireId >> 16));
        writer.WriteByte((byte)(wireId >> 8));
        writer.WriteByte((byte)wireId);
        writer.WriteInt32(message.Value);
    }

    public static ScopeClaimOtherProbeMessage Deserialize(ref MessageBufferReader reader)
    {
        reader.ReadByte();
        reader.ReadByte();
        reader.ReadByte();
        reader.ReadByte();
        return new ScopeClaimOtherProbeMessage { Value = reader.ReadInt32() };
    }
}

/// <summary>Hand-written id-bearing message used only by the parameterless reflection registration overload.</summary>
public sealed class ScopeReflectionProbeMessage : IHasIdMessageSerializable<ScopeReflectionProbeMessage>
{
    public int Value { get; set; }

    public static uint MessageId => MessageWireFormat.ComposeMessageId(MessageFlag.Standalone, (byte)MessageCategory.Category0, 0x7EA6F3);

    public static void Serialize(ScopeReflectionProbeMessage message, ref MessageBufferWriter writer)
    {
        uint wireId = MessageId;
        writer.WriteByte((byte)(wireId >> 24));
        writer.WriteByte((byte)(wireId >> 16));
        writer.WriteByte((byte)(wireId >> 8));
        writer.WriteByte((byte)wireId);
        writer.WriteInt32(message.Value);
    }

    public static ScopeReflectionProbeMessage Deserialize(ref MessageBufferReader reader)
    {
        reader.ReadByte();
        reader.ReadByte();
        reader.ReadByte();
        reader.ReadByte();
        return new ScopeReflectionProbeMessage { Value = reader.ReadInt32() };
    }
}

/// <summary>Hand-written NonId message: a 1-byte header (0x10) and no type identity, for the NonId reflection overload.</summary>
public sealed class ScopeReflectionNonIdProbeMessage : IMessageSerializable<ScopeReflectionNonIdProbeMessage>
{
    public int Value { get; set; }

    public static void Serialize(ScopeReflectionNonIdProbeMessage message, ref MessageBufferWriter writer)
    {
        writer.WriteByte(0x10);
        writer.WriteInt32(message.Value);
    }

    public static ScopeReflectionNonIdProbeMessage Deserialize(ref MessageBufferReader reader)
    {
        reader.ReadByte();
        return new ScopeReflectionNonIdProbeMessage { Value = reader.ReadInt32() };
    }
}

/// <summary>Never registered anywhere: the control for the unregistered-type guidance.</summary>
public sealed class ScopeUnregisteredProbeMessage
{
    public int Value { get; set; }
}
