using System.Runtime.CompilerServices;
using System.Text;
using MessageProtocol;
using MessageProtocol.ContractSnapshot;
using MessageProtocol.Serialize;
using MessageProtocol.Tests.Fixtures;
using Xunit;

namespace MessageProtocol.Tests.Contracts
{
    /// <summary>
    /// Contract drift gate (ADR-0010): the checked-in golden file is the reviewed contract, and any change to a
    /// registered MessageId, kind, category, type name or wire layout fails the build here — with the MessageId and
    /// the changed field named, so the diff a reviewer reads is the contract change itself.
    /// </summary>
    public sealed class MessageCatalogTests
    {
        static readonly string GoldenPath = Path.Combine(AppContext.BaseDirectory, "Contracts", "message-catalog.json");

        static MessageCatalogTests()
        {
            // The cross-project fixture assembly registers its contracts from a module initializer that would
            // otherwise run only when a fixture-dependent test happens to execute first.
            RuntimeHelpers.RunModuleConstructor(typeof(MessageProtocol.NetStandardFixtures.FallbackCollections).Module.ModuleHandle);
        }

        [Fact]
        public void Snapshot_Matches_Golden_Contract_File()
        {
            string expected = File.ReadAllText(GoldenPath).Replace("\r\n", "\n");

            // A protocol assembly registered at runtime by the receive-side tests adds its contract to the catalog, so the
            // gate compares only the contracts compiled into the shipped assemblies.
            IReadOnlyList<MessageContract> actualContracts = ReviewedContracts.Filter(MessageCatalog.Snapshot());
            string actual = ContractSnapshotFile.Serialize(actualContracts);

            if (expected == actual)
            {
                return;
            }

            var message = new StringBuilder();
            message.AppendLine("The registered message contracts no longer match Contracts/message-catalog.json.");
            message.AppendLine("Differences:");
            foreach (string difference in MessageCatalog.Verify(ContractSnapshotFile.Parse(expected)))
            {
                message.Append("  - ").AppendLine(difference);
            }

            message.AppendLine("If the change is intended, review the diff and run scripts/update-contract-snapshot --update.");
            Assert.Fail(message.ToString());
        }

        [Fact]
        public void Snapshot_IsOrderedById_And_EveryContract_IsFingerprinted()
        {
            IReadOnlyList<MessageContract> snapshot = MessageCatalog.Snapshot();
            Assert.NotEmpty(snapshot);

            uint previous = 0;
            foreach (MessageContract contract in snapshot)
            {
                if (previous != 0)
                {
                    Assert.True(previous < contract.MessageId, $"Snapshot is not sorted by MessageId: 0x{previous:X8} came before 0x{contract.MessageId:X8}.");
                }

                previous = contract.MessageId;
                Assert.False(string.IsNullOrEmpty(contract.TypeName), $"MessageId 0x{contract.MessageId:X8} has no type name.");
                Assert.True(
                    contract.LayoutFingerprint.Length == 16 && contract.LayoutFingerprint.Trim().Length == 16,
                    $"MessageId 0x{contract.MessageId:X8} ({contract.TypeName}) has no 16-hex layout fingerprint — is the code generator running?");
                Assert.Equal((byte)(contract.MessageId >> 24) & 0x0F, (byte)contract.Category);
            }
        }

        [Fact]
        public void Contains_And_GetTypeName_Report_TheSameContractsAsTheSnapshot()
        {
            foreach (MessageContract contract in MessageCatalog.Snapshot())
            {
                Assert.True(MessageCatalog.Contains(contract.MessageId), $"Contains(0x{contract.MessageId:X8}) returned false for a registered message.");
                Assert.Equal(contract.TypeName, MessageCatalog.GetTypeName(contract.MessageId));
            }

            Assert.False(MessageCatalog.Contains(0x00FF_FFFF));
            Assert.Null(MessageCatalog.GetTypeName(0x00FF_FFFF));
        }

        [Fact]
        public void Verify_NamesEveryMissingUnexpectedAndChangedField()
        {
            IReadOnlyList<MessageContract> snapshot = MessageCatalog.Snapshot();
            var mutated = new List<MessageContract>(snapshot);

            // A changed fingerprint, a dropped contract and an id this process never registered.
            MessageContract changed = mutated[0];
            mutated[0] = changed with { LayoutFingerprint = "0000000000000000" };
            MessageContract removed = mutated[1];
            mutated.RemoveAt(1);
            mutated.Add(new MessageContract(0x0FFFFFF0, 0, MessageKind.Standalone, MessageCategory.Category0, "Fixture.Ghost", "1111111111111111"));

            IReadOnlyList<string> differences = MessageCatalog.Verify(mutated);

            Assert.Contains(differences, line => line.Contains($"0x{changed.MessageId:X8}", StringComparison.Ordinal) && line.Contains("LayoutFingerprint", StringComparison.Ordinal));
            Assert.Contains(differences, line => line.Contains($"0x{removed.MessageId:X8}", StringComparison.Ordinal) && line.Contains("missing from the expected snapshot", StringComparison.Ordinal));
            Assert.Contains(differences, line => line.Contains("0x0FFFFFF0", StringComparison.Ordinal) && line.Contains("not registered", StringComparison.Ordinal));
            Assert.Equal(3, differences.Count);
        }

        [Fact]
        public void Verify_ReturnsEmpty_ForTheCurrentSnapshot()
        {
            Assert.Empty(MessageCatalog.Verify(MessageCatalog.Snapshot()));
        }

        [Fact]
        public void A_HandWritten_Runtime_Registration_Dispatches_But_Stays_Out_Of_The_Catalog()
        {
            ManualRuntimeMessage.EnsureRegistered();
            uint messageId = ManualRuntimeMessage.MessageId;

            byte[] frame = ManualRuntimeMessage.Serialize(new ManualRuntimeMessage { Value = 7 });
            Assert.Equal(7, MessageSerializer.Deserialize<ManualRuntimeMessage>(frame).Value);

            // Declared contract = type carrying the generated LayoutFingerprint (ADR-0010 §6); a RegisterType message
            // is dispatch-only, so the catalog and the drift check must both stay silent about it.
            Assert.False(MessageCatalog.Contains(messageId));
            Assert.Null(MessageCatalog.GetTypeName(messageId));
            Assert.DoesNotContain(MessageCatalog.Snapshot(), contract => contract.MessageId == messageId);
            Assert.Empty(MessageCatalog.Verify(MessageCatalog.Snapshot()));
        }

        [Fact]
        public void A_Generic_Message_Definition_Is_One_Declared_Contract_For_All_Constructions()
        {
            // MP-ARCH-007: the declaration is the generated, fingerprinted type (ADR-0010 §6), so it is a declared
            // contract even though only its closed constructions dispatch; ClassId lives on the wire, not in the key.
            uint messageId = GenericEnvelope<FlatMessage>.MessageId;

            Assert.True(MessageCatalog.Contains(messageId));
            Assert.Equal(typeof(GenericEnvelope<>).FullName, MessageCatalog.GetTypeName(messageId));

            MessageContract contract = Assert.Single(MessageCatalog.Snapshot(), candidate => candidate.MessageId == messageId);
            Assert.Equal(0u, contract.ClassId);
            Assert.Equal(typeof(GenericEnvelope<>).FullName, contract.TypeName);
            Assert.Equal(GenericEnvelope<FlatMessage>.LayoutFingerprint, contract.LayoutFingerprint);
        }

        [Fact]
        public void Verify_Reports_ADuplicate_MessageId_In_The_Expected_Snapshot()
        {
            IReadOnlyList<MessageContract> snapshot = MessageCatalog.Snapshot();
            var expected = new List<MessageContract>(snapshot) { snapshot[0] };

            string line = Assert.Single(MessageCatalog.Verify(expected));

            Assert.Contains($"0x{snapshot[0].MessageId:X8}", line);
            Assert.Contains("more than once", line);
        }
    }
}
