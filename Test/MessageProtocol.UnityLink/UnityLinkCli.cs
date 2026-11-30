using System.Reflection;
using System.Runtime.Loader;

namespace MessageProtocol.UnityLink;

/// <summary>
/// Command-line surface of <c>MessageProtocol.UnityLink</c>. Kept separate from top-level statements so tests can drive
/// the same exit codes and diagnostics the scripts use.
/// </summary>
public static class UnityLinkCli
{
    public const int Success = 0;
    public const int VerificationFailed = 1;
    public const int UsageError = 2;
    public const int CannotVerify = 3;

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args is null) throw new ArgumentNullException(nameof(args));
        if (stdout is null) throw new ArgumentNullException(nameof(stdout));
        if (stderr is null) throw new ArgumentNullException(nameof(stderr));

        var assemblyPaths = new List<string>();
        var packagePaths = new List<string>();
        string? outputPath = null;
        string? checkPath = null;
        string? validatePath = null;
        string? verifyMutationsPath = null;
        string? mutationsOutPath = null;

        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--assembly":
                    if (!TryValue(args, ref index, stderr, out var assemblyPath)) return UsageError;
                    assemblyPaths.Add(assemblyPath!);
                    break;
                case "--package":
                    if (!TryValue(args, ref index, stderr, out var packagePath)) return UsageError;
                    packagePaths.Add(packagePath!);
                    break;
                case "--out":
                    if (!TryValue(args, ref index, stderr, out outputPath)) return UsageError;
                    break;
                case "--check":
                    if (!TryValue(args, ref index, stderr, out checkPath)) return UsageError;
                    break;
                case "--validate":
                    if (!TryValue(args, ref index, stderr, out validatePath)) return UsageError;
                    break;
                case "--verify-mutations":
                    if (!TryValue(args, ref index, stderr, out verifyMutationsPath)) return UsageError;
                    break;
                case "--mutations-out":
                    if (!TryValue(args, ref index, stderr, out mutationsOutPath)) return UsageError;
                    break;
                case "--help":
                case "-h":
                    PrintUsage(stdout);
                    return Success;
                default:
                    stderr.WriteLine($"unknown argument: {args[index]}");
                    PrintUsage(stderr);
                    return UsageError;
            }
        }

        if (packagePaths.Count > 0)
        {
            if (assemblyPaths.Count > 0 || outputPath is not null || checkPath is not null ||
                validatePath is not null || verifyMutationsPath is not null)
            {
                stderr.WriteLine("--package cannot be combined with --assembly, --out, --check, --validate, or --verify-mutations.");
                return UsageError;
            }

            return ValidatePackages(packagePaths, stdout, stderr);
        }

        if (validatePath is not null)
        {
            if (assemblyPaths.Count > 0 || outputPath is not null || checkPath is not null ||
                verifyMutationsPath is not null)
            {
                stderr.WriteLine("--validate cannot be combined with --assembly, --out, --check, or --verify-mutations.");
                return UsageError;
            }

            return ValidateManifest(validatePath, stdout, stderr);
        }

        if (outputPath is not null && !UnityLinkManifest.IsLinkXmlFileName(outputPath))
        {
            stderr.WriteLine(
                $"--out must be named {UnityLinkManifest.LinkFileName}: Unity's linker ignores other file names " +
                $"(got '{Path.GetFileName(outputPath)}').");
            return UsageError;
        }

        if (checkPath is not null && outputPath is not null)
        {
            stderr.WriteLine("--check and --out are separate modes; run them one at a time.");
            return UsageError;
        }

        if (verifyMutationsPath is not null && outputPath is not null)
        {
            stderr.WriteLine("--verify-mutations and --out are separate modes; use --mutations-out for mutant files.");
            return UsageError;
        }

        if (assemblyPaths.Count == 0)
        {
            stderr.WriteLine("at least one --assembly is required.");
            PrintUsage(stderr);
            return UsageError;
        }

        var assemblies = LoadAssemblies(assemblyPaths, stderr);
        if (assemblies is null)
        {
            return CannotVerify;
        }

        if (verifyMutationsPath is not null)
        {
            return VerifyMutations(verifyMutationsPath, mutationsOutPath, assemblies, stdout, stderr);
        }

        if (checkPath is not null)
        {
            return Check(checkPath, assemblies, stdout, stderr);
        }

        return Generate(assemblies, outputPath, stdout, stderr);
    }

    static int Generate(
        IReadOnlyList<Assembly> assemblies,
        string? outputPath,
        TextWriter stdout,
        TextWriter stderr)
    {
        try
        {
            var xml = UnityLinkManifest.Serialize(assemblies);
            var total = assemblies.Sum(assembly => UnityLinkManifest.FindMessageTypes(assembly).Count);
            if (outputPath is null)
            {
                stdout.Write(xml);
                return Success;
            }

            var fullPath = Path.GetFullPath(outputPath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(fullPath, xml);
            stdout.WriteLine($"Wrote {total} message type(s) from {assemblies.Count} assembly(ies) to {fullPath}");
            if (!UnityLinkManifest.IsUnityAssetsPath(fullPath))
            {
                stderr.WriteLine("note: Unity reads link.xml only below Assets/; move this file into the project's Assets/ folder.");
            }

            return Success;
        }
        catch (UnityLinkLoadException exception)
        {
            return ReportCannotVerify(exception, stderr);
        }
    }

    static int Check(
        string path,
        IReadOnlyList<Assembly> assemblies,
        TextWriter stdout,
        TextWriter stderr)
    {
        if (!File.Exists(path))
        {
            stderr.WriteLine($"manifest not found: {path}");
            return UsageError;
        }

        var xml = File.ReadAllText(path);
        if (!UnityLinkManifest.IsUnityAssetsPath(path))
        {
            stderr.WriteLine($"note: {path} is outside an Assets/ folder; Unity will not read it in place.");
        }

        var errors = UnityLinkManifest.ValidateSchema(xml);
        if (errors.Count > 0)
        {
            foreach (var error in errors)
            {
                stderr.WriteLine(error);
            }

            return VerificationFailed;
        }

        try
        {
            var coverage = UnityLinkManifest.CheckCoverage(assemblies, xml);
            if (coverage.IsCovered)
            {
                stdout.WriteLine(
                    $"link.xml covers all {coverage.Total} message type(s) in {assemblies.Count} assembly(ies) " +
                    $"and roots {UnityLinkManifest.CoreAssemblyName} whole: {path}");
                return Success;
            }

            foreach (var missing in coverage.Missing)
            {
                stderr.WriteLine($"not rooted: {missing}");
            }

            if (!coverage.RuntimeRooted)
            {
                stderr.WriteLine(
                    $"not rooted: {UnityLinkManifest.CoreAssemblyName} " +
                    $"(add <assembly fullname=\"{UnityLinkManifest.CoreAssemblyName}\" preserve=\"all\" />)");
            }

            if (coverage.Missing.Count > 0)
            {
                stderr.WriteLine($"{coverage.Missing.Count} of {coverage.Total} message type(s) would be stripped.");
            }

            stderr.WriteLine("regenerate with --out <Assets/.../link.xml>.");
            return VerificationFailed;
        }
        catch (UnityLinkLoadException exception)
        {
            return ReportCannotVerify(exception, stderr);
        }
    }

    static int ValidateManifest(string path, TextWriter stdout, TextWriter stderr)
    {
        if (!File.Exists(path))
        {
            stderr.WriteLine($"manifest not found: {path}");
            return UsageError;
        }

        var errors = UnityLinkManifest.ValidateRuntimeManifest(File.ReadAllText(path));
        if (errors.Count > 0)
        {
            foreach (var error in errors)
            {
                stderr.WriteLine(error);
            }

            return VerificationFailed;
        }

        stdout.WriteLine($"link.xml schema and {UnityLinkManifest.CoreAssemblyName} root are valid: {path}");
        return Success;
    }

    static int ValidatePackages(IReadOnlyList<string> packagePaths, TextWriter stdout, TextWriter stderr)
    {
        var failures = 0;
        foreach (var path in packagePaths)
        {
            try
            {
                var errors = UnityLinkManifest.ValidatePackage(path);
                if (errors.Count == 0)
                {
                    stdout.WriteLine($"package OK: {path} contains {UnityLinkManifest.PackageEntryName}");
                    continue;
                }

                failures++;
                foreach (var error in errors)
                {
                    stderr.WriteLine($"{path}: {error}");
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                failures++;
                stderr.WriteLine($"{path}: {exception.Message}");
            }
        }

        return failures == 0 ? Success : VerificationFailed;
    }

    static int VerifyMutations(
        string path,
        string? mutationsOutPath,
        IReadOnlyList<Assembly> assemblies,
        TextWriter stdout,
        TextWriter stderr)
    {
        if (!File.Exists(path))
        {
            stderr.WriteLine($"manifest not found: {path}");
            return UsageError;
        }

        IReadOnlyList<UnityLinkMutation> mutations;
        try
        {
            mutations = UnityLinkManifest.VerifyMutations(assemblies, File.ReadAllText(path));
        }
        catch (UnityLinkLoadException exception)
        {
            return ReportCannotVerify(exception, stderr);
        }
        catch (InvalidOperationException exception)
        {
            stderr.WriteLine(exception.Message);
            return VerificationFailed;
        }

        if (!string.IsNullOrWhiteSpace(mutationsOutPath))
        {
            var directory = Path.GetFullPath(mutationsOutPath);
            Directory.CreateDirectory(directory);
            foreach (var mutation in mutations)
            {
                File.WriteAllText(Path.Combine(directory, mutation.Name + ".link.xml"), mutation.Xml);
            }

            stdout.WriteLine($"wrote {mutations.Count} mutant descriptor(s) to {directory}");
        }

        var accepted = 0;
        foreach (var mutation in mutations)
        {
            var line = $"{mutation.Name}: rejected={mutation.Rejected} ({mutation.Observed})";
            if (mutation.Rejected)
            {
                stdout.WriteLine(line);
            }
            else
            {
                accepted++;
                stderr.WriteLine($"MUTATION ACCEPTED: {line}");
            }
        }

        if (accepted > 0)
        {
            stderr.WriteLine($"{accepted} of {mutations.Count} mutation fixture(s) were accepted; the verifier is too weak.");
            return VerificationFailed;
        }

        stdout.WriteLine($"{mutations.Count}/{mutations.Count} mutation fixtures rejected.");
        return Success;
    }

    static List<Assembly>? LoadAssemblies(IReadOnlyList<string> assemblyPaths, TextWriter stderr)
    {
        var assemblies = new List<Assembly>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in assemblyPaths)
        {
            var fullPath = Path.GetFullPath(path);
            if (!seen.Add(fullPath))
            {
                continue;
            }

            if (!File.Exists(fullPath))
            {
                stderr.WriteLine($"consumer assembly not found: {fullPath}");
                return null;
            }

            try
            {
                assemblies.Add(LoadConsumerAssembly(fullPath));
            }
            catch (Exception exception) when (exception is BadImageFormatException or FileLoadException or FileNotFoundException)
            {
                stderr.WriteLine($"cannot verify: '{fullPath}' could not be loaded: {exception.Message}");
                return null;
            }
        }

        return assemblies;
    }

    static Assembly LoadConsumerAssembly(string path)
    {
        var directory = Path.GetDirectoryName(path) ?? Directory.GetCurrentDirectory();
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            if (name.Name is null)
            {
                return null;
            }

            var candidate = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
        };

        // The resolver stays registered: GetTypes() runs later and resolves the consumer's dependencies lazily.
        return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
    }

    static int ReportCannotVerify(UnityLinkLoadException exception, TextWriter stderr)
    {
        stderr.WriteLine($"cannot verify: {exception.Message}");
        foreach (var diagnostic in exception.Diagnostics)
        {
            stderr.WriteLine($"  {diagnostic}");
        }

        stderr.WriteLine(
            "copy the consumer assembly's dependencies beside it (for Assembly-CSharp.dll: UnityEngine.*.dll) and retry.");
        return CannotVerify;
    }

    static bool TryValue(string[] args, ref int index, TextWriter stderr, out string? value)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            stderr.WriteLine($"{args[index]} needs a value.");
            value = null;
            return false;
        }

        value = args[++index];
        return true;
    }

    static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("Usage:");
        writer.WriteLine("  MessageProtocol.UnityLink --assembly <consumer.dll> [--assembly ...] [--out <Assets/.../link.xml>]");
        writer.WriteLine("  MessageProtocol.UnityLink --assembly <consumer.dll> [...] --check <link.xml>");
        writer.WriteLine("  MessageProtocol.UnityLink --assembly <consumer.dll> [...] --verify-mutations <link.xml> [--mutations-out <dir>]");
        writer.WriteLine("  MessageProtocol.UnityLink --validate <link.xml>");
        writer.WriteLine("  MessageProtocol.UnityLink --package <package.nupkg> [--package ...]");
        writer.WriteLine();
        writer.WriteLine("  --out must be named link.xml; Unity ignores any other file name.");
        writer.WriteLine("  Exit codes: 0 success, 1 verification failed, 2 usage error, 3 cannot verify (missing dependencies).");
    }
}
