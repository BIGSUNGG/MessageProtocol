using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using MessageProtocol;
using MessageProtocol.ContractSnapshot;

var update = false;
string? assemblyPath = null;
string? snapshotPath = null;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--update":
            update = true;
            break;
        case "--assembly":
            if (i + 1 >= args.Length)
            {
                Console.Error.WriteLine("--assembly requires a path to the built fixture assembly.");
                return 2;
            }

            assemblyPath = args[++i];
            break;
        default:
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                Console.Error.WriteLine($"Unknown option '{args[i]}'.");
                return 2;
            }

            snapshotPath = args[i];
            break;
    }
}

if (assemblyPath is null)
{
    Console.Error.WriteLine("Usage: MessageProtocol.ContractSnapshot --assembly <MessageProtocol.Tests.dll> [--update] [snapshotPath]");
    return 2;
}

// Message contracts are registered by the generated module initializers of the assemblies that
// declare the message types, so those assemblies have to be loaded before the catalog is read.
LoadContractAssemblies(Path.GetFullPath(assemblyPath));

var path = Path.GetFullPath(snapshotPath ?? ContractSnapshotFile.DefaultRelativePath);
var snapshot = MessageCatalog.Snapshot();

if (update)
{
    var directory = Path.GetDirectoryName(path);
    if (!string.IsNullOrEmpty(directory))
    {
        Directory.CreateDirectory(directory);
    }

    File.WriteAllText(path, ContractSnapshotFile.Serialize(snapshot));
    Console.WriteLine(FormattableString.Invariant($"Wrote {snapshot.Count} message contracts to {path}"));
    return 0;
}

if (!File.Exists(path))
{
    Console.Error.WriteLine($"Snapshot not found: {path}. Run with --update to create it.");
    return 1;
}

var differences = MessageCatalog.Verify(ContractSnapshotFile.Parse(File.ReadAllText(path)));
if (differences.Count == 0)
{
    Console.WriteLine(FormattableString.Invariant($"Contract snapshot matches {snapshot.Count} registered messages."));
    return 0;
}

foreach (var difference in differences)
{
    Console.Error.WriteLine(difference);
}

Console.Error.WriteLine(FormattableString.Invariant($"{differences.Count} contract difference(s); re-run with --update once the change is intended."));
return 1;

static void LoadContractAssemblies(string path)
{
    if (!File.Exists(path))
    {
        throw new FileNotFoundException($"Fixture assembly not found: {path}", path);
    }

    var directory = Path.GetDirectoryName(path)!;
    AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
        var candidate = Path.Combine(directory, string.Concat(name.Name, ".dll"));
        return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
    };

    var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
    foreach (var reference in assembly.GetReferencedAssemblies())
    {
        if (reference.Name is null || !reference.Name.StartsWith("MessageProtocol.", StringComparison.Ordinal))
        {
            continue;
        }

        try
        {
            Assembly.Load(reference);
        }
        catch (FileNotFoundException)
        {
            // A reference that is not beside the fixture assembly contributes no contracts.
        }
    }

    foreach (var loaded in AssemblyLoadContext.Default.Assemblies.ToArray())
    {
        var name = loaded.GetName().Name;
        if (name is not null && name.StartsWith("MessageProtocol.", StringComparison.Ordinal))
        {
            RuntimeHelpers.RunModuleConstructor(loaded.ManifestModule.ModuleHandle);
        }
    }
}
