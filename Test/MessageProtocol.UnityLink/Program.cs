using System.Reflection;
using System.Runtime.Loader;
using MessageProtocol.UnityLink;

var assemblyPaths = new List<string>();
string? outputPath = null;
string? checkPath = null;
string? validatePath = null;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--assembly":
            if (i + 1 >= args.Length)
            {
                Console.Error.WriteLine("--assembly requires a path to a built consumer assembly.");
                return 2;
            }

            assemblyPaths.Add(args[++i]);
            break;
        case "--out":
            if (i + 1 >= args.Length)
            {
                Console.Error.WriteLine("--out requires a path.");
                return 2;
            }

            outputPath = args[++i];
            break;
        case "--check":
            if (i + 1 >= args.Length)
            {
                Console.Error.WriteLine("--check requires a path to a link.xml.");
                return 2;
            }

            checkPath = args[++i];
            break;
        case "--validate":
            if (i + 1 >= args.Length)
            {
                Console.Error.WriteLine("--validate requires a path to a link.xml.");
                return 2;
            }

            validatePath = args[++i];
            break;
        default:
            Console.Error.WriteLine($"Unknown option '{args[i]}'.");
            return 2;
    }
}

if (validatePath is not null)
{
    return Validate(Path.GetFullPath(validatePath));
}

if (assemblyPaths.Count == 0)
{
    Console.Error.WriteLine(
        "Usage: MessageProtocol.UnityLink --assembly <consumer.dll> [--assembly <consumer.dll> ...] [--out <link.xml> | --check <link.xml>]");
    Console.Error.WriteLine("       MessageProtocol.UnityLink --validate <link.xml>");
    return 2;
}

var assemblies = new List<Assembly>();
foreach (var path in assemblyPaths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
{
    var assembly = LoadConsumerAssembly(path);
    if (assembly is null)
    {
        return 2;
    }

    assemblies.Add(assembly);
}

if (checkPath is not null)
{
    return Check(Path.GetFullPath(checkPath), assemblies);
}

var xml = UnityLinkManifest.Serialize(assemblies);
var total = assemblies.Sum(assembly => UnityLinkManifest.FindMessageTypes(assembly).Count);

if (outputPath is null)
{
    Console.Out.Write(xml);
    return 0;
}

var fullOutputPath = Path.GetFullPath(outputPath);
var directory = Path.GetDirectoryName(fullOutputPath);
if (!string.IsNullOrEmpty(directory))
{
    Directory.CreateDirectory(directory);
}

File.WriteAllText(fullOutputPath, xml);
Console.WriteLine(FormattableString.Invariant($"Wrote {total} message types from {assemblies.Count} assembl(y/ies) to {fullOutputPath}"));
return 0;

static int Validate(string path)
{
    if (!File.Exists(path))
    {
        Console.Error.WriteLine($"link.xml not found: {path}");
        return 2;
    }

    var errors = UnityLinkManifest.ValidateSchema(File.ReadAllText(path));
    if (errors.Count == 0)
    {
        Console.WriteLine($"link.xml schema OK: {path}");
        return 0;
    }

    foreach (var error in errors)
    {
        Console.Error.WriteLine(error);
    }

    Console.Error.WriteLine(FormattableString.Invariant($"{errors.Count} link.xml schema error(s) in {path}"));
    return 1;
}

static int Check(string path, List<Assembly> assemblies)
{
    if (!File.Exists(path))
    {
        Console.Error.WriteLine($"link.xml not found: {path}");
        return 2;
    }

    var xml = File.ReadAllText(path);
    var errors = UnityLinkManifest.ValidateSchema(xml);
    if (errors.Count > 0)
    {
        foreach (var error in errors)
        {
            Console.Error.WriteLine(error);
        }

        Console.Error.WriteLine(FormattableString.Invariant($"{errors.Count} link.xml schema error(s) in {path}"));
        return 1;
    }

    var coverage = UnityLinkManifest.CheckCoverage(assemblies, xml);
    if (coverage.IsCovered)
    {
        Console.WriteLine(
            FormattableString.Invariant($"link.xml covers all {coverage.Total} message types in {assemblies.Count} assembl(y/ies): {path}"));
        return 0;
    }

    foreach (var missing in coverage.Missing)
    {
        Console.Error.WriteLine($"not rooted by link.xml: {missing}");
    }

    Console.Error.WriteLine(
        FormattableString.Invariant($"{coverage.Missing.Count} of {coverage.Total} message type(s) would be stripped; regenerate with --out."));
    return 1;
}

static Assembly? LoadConsumerAssembly(string path)
{
    if (!File.Exists(path))
    {
        Console.Error.WriteLine($"Consumer assembly not found: {path}");
        return null;
    }

    var directory = Path.GetDirectoryName(path)!;
    AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
        var candidate = Path.Combine(directory, string.Concat(name.Name, ".dll"));
        return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
    };

    try
    {
        return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
    }
    catch (Exception exception) when (exception is BadImageFormatException or FileLoadException)
    {
        Console.Error.WriteLine($"Could not load consumer assembly {path}: {exception.Message}");
        return null;
    }
}
