using System.Globalization;
using System.Text;
using System.Text.Json;
using MessageProtocol;

namespace MessageProtocol.ContractSnapshot
{
    /// <summary>
    /// The golden-file format for <see cref="MessageCatalog.Snapshot"/> (ADR-0010).
    /// <para>
    /// Hand-written rather than <c>JsonSerializer</c>-driven: the file is a review artifact, so its byte shape must
    /// be stable across runtimes and SDK versions (LF newlines, two-space indent, fixed property order). A
    /// serializer upgrade must never show up as a contract diff.
    /// </para>
    /// </summary>
    public static class ContractSnapshotFile
    {
        public const string DefaultRelativePath = "Test/MessageProtocol.Tests/Contracts/message-catalog.json";

        public static string Serialize(IReadOnlyList<MessageContract> contracts)
        {
            if (contracts is null) throw new ArgumentNullException(nameof(contracts));

            var sb = new StringBuilder();
            sb.Append("[\n");
            for (int i = 0; i < contracts.Count; i++)
            {
                MessageContract contract = contracts[i];
                sb.Append("  {\n");
                AppendNumber(sb, "messageId", contract.MessageId);
                AppendNumber(sb, "classId", contract.ClassId);
                AppendString(sb, "kind", contract.Kind.ToString());
                AppendString(sb, "category", contract.Category.ToString());
                AppendString(sb, "typeName", contract.TypeName);
                AppendString(sb, "layoutFingerprint", contract.LayoutFingerprint, isLast: true);
                sb.Append(i == contracts.Count - 1 ? "  }\n" : "  },\n");
            }

            sb.Append("]\n");
            return sb.ToString();
        }

        public static IReadOnlyList<MessageContract> Parse(string json)
        {
            if (json is null) throw new ArgumentNullException(nameof(json));

            using var document = JsonDocument.Parse(json);
            var contracts = new List<MessageContract>();
            foreach (JsonElement row in document.RootElement.EnumerateArray())
            {
                contracts.Add(new MessageContract(
                    row.GetProperty("messageId").GetUInt32(),
                    row.GetProperty("classId").GetUInt32(),
                    Enum.Parse<MessageKind>(row.GetProperty("kind").GetString()!),
                    Enum.Parse<MessageCategory>(row.GetProperty("category").GetString()!),
                    row.GetProperty("typeName").GetString()!,
                    row.GetProperty("layoutFingerprint").GetString()!));
            }

            contracts.Sort(static (left, right) => left.MessageId.CompareTo(right.MessageId));
            return contracts;
        }

        static void AppendNumber(StringBuilder sb, string name, uint value)
        {
            sb.Append("    \"").Append(name).Append("\": ")
              .Append(value.ToString(CultureInfo.InvariantCulture))
              .Append(",\n");
        }

        static void AppendString(StringBuilder sb, string name, string value, bool isLast = false)
        {
            sb.Append("    \"").Append(name).Append("\": \"").Append(value).Append('"');
            sb.Append(isLast ? "\n" : ",\n");
        }
    }
}
