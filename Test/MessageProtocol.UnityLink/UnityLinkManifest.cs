using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using MessageProtocol.Serialize;

namespace MessageProtocol.UnityLink
{
    /// <summary>
    /// Builds and verifies the Unity <c>link.xml</c> that keeps generated serializers alive under managed stripping.
    /// <para>
    /// Unity's linker consumes the ILLink descriptor format: <c>&lt;assembly fullname="…" preserve="all"/&gt;</c> roots a
    /// whole assembly, per-type entries root exactly what the generator emitted. Names follow IL conventions — nested
    /// types use <c>/</c> and generic type definitions keep their <c>`1</c> arity suffix.
    /// </para>
    /// <para>
    /// Closed generic constructions need no entry of their own: the generated module initializer calls
    /// <c>MessageSerializer.RegisterGenericConstruction&lt;Envelope&lt;Ping&gt;&gt;()</c>, which is a static reference the
    /// linker already sees, so the instantiation stays in the build.
    /// </para>
    /// <para>
    /// Unity reads only files named exactly <c>link.xml</c> below <c>Assets/</c>; a descriptor inside a UPM package is
    /// ignored. The generator therefore writes <c>link.xml</c> and callers copy it into <c>Assets/</c>.
    /// </para>
    /// </summary>
    public static class UnityLinkManifest
    {
        public const string CoreAssemblyName = "MessageProtocol.Core";

        /// <summary>The file name Unity's linker scans for; any other name is ignored.</summary>
        public const string LinkFileName = "link.xml";

        /// <summary>Where a package carries the runtime descriptor that consumers copy into <c>Assets/</c>.</summary>
        public const string PackageEntryName = "unity~/link.xml";

        static readonly string[] PreservationLevels = { "all", "fields", "methods", "nothing" };

        /// <summary>Every type of <paramref name="assembly"/> that implements the message contract marker, ordinal by name.</summary>
        /// <exception cref="UnityLinkLoadException">A type could not be loaded because a dependency is missing.</exception>
        public static IReadOnlyList<Type> FindMessageTypes(Assembly assembly)
        {
            if (assembly is null) throw new ArgumentNullException(nameof(assembly));

            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException exception)
            {
                throw UnityLinkLoadException.ForAssembly(assembly, exception);
            }

            var messageTypes = new List<Type>();
            foreach (var type in types)
            {
                if (type is null)
                {
                    continue;
                }

                bool implementsContract;
                try
                {
                    implementsContract = ImplementsMessageContract(type);
                }
                catch (Exception exception) when (IsTypeLoadFailure(exception))
                {
                    throw UnityLinkLoadException.ForType(assembly, type, exception);
                }

                if (implementsContract)
                {
                    messageTypes.Add(type);
                }
            }

            messageTypes.Sort(static (left, right) => string.CompareOrdinal(left.FullName, right.FullName));
            return messageTypes;
        }

        /// <summary>Type name as link.xml spells it: nested types with <c>/</c>, generic definitions with their arity.</summary>
        public static string FormatTypeName(Type type)
        {
            if (type is null) throw new ArgumentNullException(nameof(type));

            return (type.FullName ?? type.Name).Replace('+', '/');
        }

        /// <summary>True only for the exact file name Unity scans for (<c>link.xml</c>).</summary>
        public static bool IsLinkXmlFileName(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            return string.Equals(Path.GetFileName(path), LinkFileName, StringComparison.Ordinal);
        }

        /// <summary>True when <paramref name="path"/> contains an <c>Assets</c> directory segment, where Unity picks descriptors up.</summary>
        public static bool IsUnityAssetsPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;

            var segments = Path.GetFullPath(path)
                .Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            return segments.Any(static segment => string.Equals(segment, "Assets", StringComparison.Ordinal));
        }

        /// <summary>
        /// The consumer-side link.xml for <paramref name="assemblies"/>: Core rooted whole (its reflection fallback must
        /// survive) plus one <c>preserve="all"</c> type entry per message type of each assembly that declares messages.
        /// The result is self-sufficient, so it can be written to <c>Assets/…/link.xml</c> alone.
        /// </summary>
        public static string Serialize(IReadOnlyList<Assembly> assemblies)
        {
            if (assemblies is null) throw new ArgumentNullException(nameof(assemblies));

            var groups = assemblies
                .Select(static assembly => assembly.GetName().Name)
                .Where(static name => !string.IsNullOrEmpty(name))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static name => name, StringComparer.Ordinal)
                .Select(name => new
                {
                    Name = name!,
                    Assembly = assemblies.First(assembly => string.Equals(assembly.GetName().Name, name, StringComparison.Ordinal)),
                })
                .Select(group => new { group.Name, Types = FindMessageTypes(group.Assembly) })
                .Where(static group => group.Types.Count > 0)
                .ToArray();

            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
            sb.Append("<!-- Generated by MessageProtocol.UnityLink. Save as link.xml inside Assets/ so managed stripping\n");
            sb.Append("     keeps every generated serializer (see Document/Guides/Unity-Integration.md). -->\n");
            sb.Append("<linker>\n");
            AppendAttribute(sb, "  <assembly fullname=\"", CoreAssemblyName, "\" preserve=\"all\" />\n");

            foreach (var group in groups)
            {
                AppendAttribute(sb, "  <assembly fullname=\"", group.Name, "\">\n");
                foreach (var type in group.Types)
                {
                    AppendAttribute(sb, "    <type fullname=\"", FormatTypeName(type), "\" preserve=\"all\" />\n");
                }

                sb.Append("  </assembly>\n");
            }

            sb.Append("</linker>\n");
            return sb.ToString();
        }

        /// <summary>Structural check of a link.xml: <c>linker</c> root, known elements, names present, preservation level valid.</summary>
        public static IReadOnlyList<string> ValidateSchema(string xml)
        {
            if (xml is null) throw new ArgumentNullException(nameof(xml));

            var errors = new List<string>();
            XDocument document;
            try
            {
                document = XDocument.Parse(xml);
            }
            catch (XmlException exception)
            {
                return new[] { $"link.xml is not well-formed XML: {exception.Message}" };
            }

            var root = document.Root!;
            if (root.Name != XName.Get("linker"))
            {
                errors.Add($"root element must be <linker>, found <{root.Name.LocalName}>");
                return errors;
            }

            foreach (var element in root.Elements())
            {
                switch (element.Name.LocalName)
                {
                    case "assembly":
                        ValidateName(element, "assembly", errors);
                        ValidatePreservation(element, errors);
                        foreach (var child in element.Elements())
                        {
                            if (child.Name.LocalName == "type")
                            {
                                ValidateType(child, errors);
                            }
                            else
                            {
                                errors.Add($"unsupported element <{child.Name.LocalName}> under <assembly>");
                            }
                        }

                        break;
                    case "type":
                        errors.Add(
                            "unsupported element <type> under <linker>: a type entry must be nested inside its " +
                            "<assembly fullname=\"…\"> container");
                        break;
                    default:
                        errors.Add($"unsupported element <{element.Name.LocalName}> under <linker>");
                        break;
                }
            }

            return errors;
        }

        /// <summary>
        /// Schema check plus the runtime guarantee: <c>MessageProtocol.Core</c> must be rooted whole by its exact name.
        /// This is the check for the package-provided runtime descriptor.
        /// </summary>
        public static IReadOnlyList<string> ValidateRuntimeManifest(string xml)
        {
            var errors = ValidateSchema(xml).ToList();
            if (errors.Count == 0 && !CheckCoverage(Array.Empty<Assembly>(), xml).RuntimeRooted)
            {
                errors.Add(
                    $"manifest must root {CoreAssemblyName} whole: <assembly fullname=\"{CoreAssemblyName}\" preserve=\"all\" />");
            }

            return errors;
        }

        /// <summary>
        /// Checks that every message type of <paramref name="assemblies"/> is rooted by <paramref name="xml"/> — either by a
        /// whole-assembly entry (<c>preserve="all"</c>, or a bare assembly element without children) or by an
        /// <c>preserve="all"</c> type entry inside that assembly's container.
        /// </summary>
        public static UnityLinkCoverage CheckCoverage(IReadOnlyList<Assembly> assemblies, string xml)
        {
            if (assemblies is null) throw new ArgumentNullException(nameof(assemblies));
            if (xml is null) throw new ArgumentNullException(nameof(xml));

            var document = XDocument.Parse(xml);
            var rootedAssemblies = new HashSet<string>(StringComparer.Ordinal);
            var rootedTypes = new HashSet<string>(StringComparer.Ordinal);
            var runtimeRooted = false;

            foreach (var element in document.Root!.Elements("assembly"))
            {
                var assemblyName = SimpleAssemblyName((string?)element.Attribute("fullname"));
                if (assemblyName is null)
                {
                    continue;
                }

                if (IsWholeAssemblyRoot(element))
                {
                    rootedAssemblies.Add(assemblyName);
                    if (string.Equals(assemblyName, CoreAssemblyName, StringComparison.Ordinal))
                    {
                        runtimeRooted = true;
                    }
                }

                foreach (var type in element.Elements("type"))
                {
                    if (!IsFullyPreservedTypeEntry(type))
                    {
                        continue;
                    }

                    var typeName = (string?)type.Attribute("fullname");
                    if (!string.IsNullOrWhiteSpace(typeName))
                    {
                        rootedTypes.Add(TypeKey(assemblyName, typeName));
                    }
                }
            }

            var total = 0;
            var missing = new List<string>();
            foreach (var assembly in assemblies)
            {
                var assemblyName = assembly.GetName().Name ?? string.Empty;
                foreach (var type in FindMessageTypes(assembly))
                {
                    total++;
                    if (rootedAssemblies.Contains(assemblyName))
                    {
                        continue;
                    }

                    var typeName = FormatTypeName(type);
                    if (!rootedTypes.Contains(TypeKey(assemblyName, typeName)))
                    {
                        missing.Add($"{assemblyName}: {typeName}");
                    }
                }
            }

            missing.Sort(StringComparer.Ordinal);
            return new UnityLinkCoverage(total, missing, runtimeRooted);
        }

        /// <summary>
        /// Validates every <c>unity~/link.xml</c> carried by the given nupkg paths. Missing/misnamed entries, schema errors,
        /// and a missing Core root are all errors.
        /// </summary>
        public static IReadOnlyList<string> ValidatePackage(string packagePath)
        {
            if (packagePath is null) throw new ArgumentNullException(nameof(packagePath));
            if (!File.Exists(packagePath))
            {
                return new[] { $"package not found: {packagePath}" };
            }

            using var archive = ZipFile.OpenRead(packagePath);
            var entry = archive.GetEntry(PackageEntryName);
            if (entry is null)
            {
                return new[] { $"package does not contain {PackageEntryName}" };
            }

            using var reader = new StreamReader(entry.Open());
            return ValidateRuntimeManifest(reader.ReadToEnd());
        }

        /// <summary>
        /// Applies five known-bad mutations to <paramref name="xml"/> and verifies that the checker rejects each one.
        /// This is the regression probe for the review's false-pass set.
        /// </summary>
        public static IReadOnlyList<UnityLinkMutation> VerifyMutations(IReadOnlyList<Assembly> assemblies, string xml)
        {
            if (assemblies is null) throw new ArgumentNullException(nameof(assemblies));
            if (xml is null) throw new ArgumentNullException(nameof(xml));

            var baselineErrors = ValidateRuntimeManifest(xml);
            var baselineCoverage = CheckCoverage(assemblies, xml);
            if (baselineErrors.Count > 0 || !baselineCoverage.IsCovered)
            {
                throw new InvalidOperationException(
                    $"baseline manifest is not valid/covered ({baselineErrors.Count} schema error(s), " +
                    $"{baselineCoverage.Missing.Count} missing type(s), runtimeRooted={baselineCoverage.RuntimeRooted})");
            }

            var firstType = assemblies.SelectMany(FindMessageTypes).FirstOrDefault();
            if (firstType is null)
            {
                throw new InvalidOperationException("verify-mutations needs at least one message type in the consumer assemblies.");
            }

            var assemblyName = firstType.Assembly.GetName().Name ?? string.Empty;
            var typeName = FormatTypeName(firstType);

            return new[]
            {
                Evaluate("preserve-nothing", MutatePreserveNothing(xml), assemblies,
                    static (schema, coverage) => schema.Count == 0 && !coverage.IsCovered),
                Evaluate("wrong-container-name", MutateWrongContainer(xml, assemblyName), assemblies,
                    static (schema, coverage) => schema.Count == 0 && !coverage.IsCovered),
                Evaluate("root-level-type", MutateRootType(xml, assemblyName, typeName), assemblies,
                    static (schema, _) => schema.Any(static error =>
                        error.Contains("under <linker>", StringComparison.Ordinal))),
                Evaluate("core-assembly-name", MutateCoreAssemblyName(xml), assemblies,
                    static (schema, coverage) => schema.Count == 0 && !coverage.RuntimeRooted),
                Evaluate("missing-type", MutateMissingType(xml, assemblyName, typeName), assemblies,
                    static (schema, coverage) => schema.Count == 0 && !coverage.IsCovered),
            };
        }

        static bool ImplementsMessageContract(Type type)
        {
            foreach (var contract in type.GetInterfaces())
            {
                if (contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IMessageSerializable<>))
                {
                    return true;
                }
            }

            return false;
        }

        static bool IsTypeLoadFailure(Exception exception) =>
            exception is TypeLoadException or FileNotFoundException or FileLoadException or
                BadImageFormatException or ReflectionTypeLoadException;

        static bool IsWholeAssemblyRoot(XElement element)
        {
            var preserve = (string?)element.Attribute("preserve");
            if (string.Equals(preserve, "all", StringComparison.Ordinal))
            {
                return true;
            }

            // Bare <assembly fullname="X"/> means "preserve everything". With child members it is a container: the
            // descriptor lists exactly what survives, which is the whole point of a per-type manifest.
            return preserve is null && !element.Elements().Any();
        }

        static bool IsFullyPreservedTypeEntry(XElement type)
        {
            var preserve = (string?)type.Attribute("preserve");
            if (preserve is not null)
            {
                return string.Equals(preserve, "all", StringComparison.Ordinal);
            }

            // ILLink's default for <type> is preserve="all"; an explicit lower level is the weakening we reject.
            return !type.HasElements;
        }

        static string? SimpleAssemblyName(string? fullName)
        {
            if (string.IsNullOrWhiteSpace(fullName))
            {
                return null;
            }

            var name = fullName.Split(',')[0].Trim();
            return name.Length == 0 ? null : name;
        }

        static string TypeKey(string assemblyName, string typeName) => assemblyName + "\0" + typeName;

        static void ValidateType(XElement type, List<string> errors)
        {
            ValidateName(type, "type", errors);
            ValidatePreservation(type, errors);
        }

        static void ValidateName(XElement element, string kind, List<string> errors)
        {
            var name = (string?)element.Attribute("fullname");
            if (string.IsNullOrWhiteSpace(name))
            {
                errors.Add($"<{kind}> is missing a non-empty fullname attribute");
            }
        }

        static void ValidatePreservation(XElement element, List<string> errors)
        {
            var preserve = (string?)element.Attribute("preserve");
            if (preserve is not null && Array.IndexOf(PreservationLevels, preserve) < 0)
            {
                errors.Add(
                    $"preserve=\"{preserve}\" is not a link.xml preservation level ({string.Join(", ", PreservationLevels)})");
            }
        }

        static void AppendAttribute(StringBuilder sb, string prefix, string value, string suffix)
        {
            sb.Append(prefix)
              .Append(value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;"))
              .Append(suffix);
        }

        static UnityLinkMutation Evaluate(
            string name,
            XDocument mutation,
            IReadOnlyList<Assembly> assemblies,
            Func<IReadOnlyList<string>, UnityLinkCoverage, bool> rejected)
        {
            var text = mutation.ToString();
            var schema = ValidateSchema(text);
            var coverage = CheckCoverage(assemblies, text);
            var observed =
                $"schema errors={schema.Count}, missing={coverage.Missing.Count}, runtimeRooted={coverage.RuntimeRooted}";
            return new UnityLinkMutation(name, text, rejected(schema, coverage), observed);
        }

        static XDocument MutatePreserveNothing(string xml)
        {
            var document = XDocument.Parse(xml);
            foreach (var type in document.Descendants("type"))
            {
                type.SetAttributeValue("preserve", "nothing");
            }

            return document;
        }

        static XDocument MutateWrongContainer(string xml, string assemblyName)
        {
            var document = XDocument.Parse(xml);
            var container = FindContainer(document, assemblyName);
            container?.SetAttributeValue("fullname", "Renamed.Consumer.Assembly");
            return document;
        }

        static XDocument MutateRootType(string xml, string assemblyName, string typeName)
        {
            var document = XDocument.Parse(xml);
            var container = FindContainer(document, assemblyName);
            var entry = container?.Elements("type")
                .FirstOrDefault(type => string.Equals((string?)type.Attribute("fullname"), typeName, StringComparison.Ordinal));
            if (entry is null)
            {
                return document;
            }

            entry.Remove();
            document.Root!.AddFirst(
                new XElement("type", new XAttribute("fullname", typeName), new XAttribute("preserve", "all")));
            return document;
        }

        static XDocument MutateCoreAssemblyName(string xml)
        {
            var document = XDocument.Parse(xml);
            var core = document.Root!.Elements("assembly").FirstOrDefault(element =>
                string.Equals(SimpleAssemblyName((string?)element.Attribute("fullname")), CoreAssemblyName, StringComparison.Ordinal));
            core?.SetAttributeValue("fullname", "MessageProtocol.Runtime");
            return document;
        }

        static XDocument MutateMissingType(string xml, string assemblyName, string typeName)
        {
            var document = XDocument.Parse(xml);
            var container = FindContainer(document, assemblyName);
            container?.Elements("type")
                .FirstOrDefault(type => string.Equals((string?)type.Attribute("fullname"), typeName, StringComparison.Ordinal))
                ?.Remove();
            return document;
        }

        static XElement? FindContainer(XDocument document, string assemblyName) =>
            document.Root?.Elements("assembly").FirstOrDefault(element =>
                string.Equals(SimpleAssemblyName((string?)element.Attribute("fullname")), assemblyName, StringComparison.Ordinal));
    }

    /// <summary>Result of <see cref="UnityLinkManifest.CheckCoverage"/>: how many message types exist and which are not rooted.</summary>
    public sealed class UnityLinkCoverage
    {
        public UnityLinkCoverage(int total, IReadOnlyList<string> missing, bool runtimeRooted)
        {
            Total = total;
            Missing = missing;
            RuntimeRooted = runtimeRooted;
        }

        public int Total { get; }

        public IReadOnlyList<string> Missing { get; }

        /// <summary>True when <see cref="UnityLinkManifest.CoreAssemblyName"/> is rooted whole by its exact name.</summary>
        public bool RuntimeRooted { get; }

        public bool IsCovered => Missing.Count == 0 && RuntimeRooted;
    }

    /// <summary>One mutation probe: the mutated descriptor and whether the checker rejected it.</summary>
    public sealed class UnityLinkMutation
    {
        public UnityLinkMutation(string name, string xml, bool rejected, string observed)
        {
            Name = name;
            Xml = xml;
            Rejected = rejected;
            Observed = observed;
        }

        public string Name { get; }

        public string Xml { get; }

        public bool Rejected { get; }

        public string Observed { get; }
    }

    /// <summary>
    /// Raised instead of a raw <see cref="ReflectionTypeLoadException"/>: the tool cannot judge a consumer assembly whose
    /// dependencies are incomplete, so it reports that and the CLI exits with <c>cannot verify</c>.
    /// </summary>
    public sealed class UnityLinkLoadException : Exception
    {
        public UnityLinkLoadException(string message, IReadOnlyList<string> diagnostics, Exception? inner = null)
            : base(message, inner)
        {
            Diagnostics = diagnostics;
        }

        public IReadOnlyList<string> Diagnostics { get; }

        public static UnityLinkLoadException ForAssembly(Assembly assembly, ReflectionTypeLoadException exception)
        {
            var diagnostics = (exception.LoaderExceptions ?? Array.Empty<Exception>())
                .Where(static loader => loader is not null)
                .Select(static loader => loader!.Message)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static message => message, StringComparer.Ordinal)
                .ToArray();

            var name = assembly.GetName().Name ?? assembly.FullName ?? "<unknown>";
            return new UnityLinkLoadException(
                $"one or more types of '{name}' could not be loaded because a referenced assembly is missing",
                diagnostics,
                exception);
        }

        public static UnityLinkLoadException ForType(Assembly assembly, Type type, Exception exception)
        {
            var assemblyName = assembly.GetName().Name ?? assembly.FullName ?? "<unknown>";
            return new UnityLinkLoadException(
                $"type '{type.FullName}' of '{assemblyName}' could not be loaded because a referenced assembly is missing",
                new[] { exception.Message },
                exception);
        }
    }
}
