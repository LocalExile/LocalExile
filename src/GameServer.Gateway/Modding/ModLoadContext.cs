using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using GameServer.Modding;

/// <summary>
/// One version of a mod's or module's assemblies. Not collectible: the runtime ignores precompiled code (ReadyToRun,
/// Directory.Build.targets) in a collectible context and compiles every method on its first call instead, a stall in game.
/// So an unloaded version stays in memory, inert, until the Gateway restarts. It sees the framework, the server's own assemblies (GameServer.*, the host's copies, so <see cref="IMod"/> and every server
/// type are one type for all), the assemblies of the mods and modules it depends on, and the files in its own folder. A mod
/// can alter the game as fully as a module (Agents/docs/dev/modding.md).
/// </summary>
public sealed class ModLoadContext(string id, string folder, IReadOnlyList<ModLoadContext> dependencies)
    : AssemblyLoadContext($"mod {id}", isCollectible: false)
{
    static readonly string CopyRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "localexile-mod-copy"));
    /// <summary>Only Windows refuses to delete a loaded assembly. Elsewhere this file, locked for as long as a copy is in
    /// use, is what keeps <see cref="DeleteOldCopies"/> from it; the system releases it however the process ends.</summary>
    const string InUseFile = "in-use";
    static readonly ConcurrentDictionary<string, FileStream> Holding = new(StringComparer.Ordinal);
    readonly Lock copyGate = new();
    public string CopyDirectory { get; } = Path.Combine(CopyRoot, Guid.NewGuid().ToString("N"));

    void Hold()
    {
        if (OperatingSystem.IsWindows() || Holding.ContainsKey(CopyDirectory)) return;
        Holding[CopyDirectory] = new FileStream(Path.Combine(CopyDirectory, InUseFile), FileMode.Create, FileAccess.Write, FileShare.None);
    }

    static bool InUse(string directory)
    {
        if (OperatingSystem.IsWindows()) return false;
        try
        {
            using var probe = new FileStream(Path.Combine(directory, InUseFile), FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (IOException) { return true; }
    }

    protected override Assembly? Load(AssemblyName name)
    {
        // A mod or module can alter the game fully: the server's assemblies are the host's own copies.
        if (name.Name?.StartsWith("GameServer.", StringComparison.Ordinal) == true) return null;
        foreach (var dependency in dependencies)
            if (dependency.Assemblies.FirstOrDefault(a => a.GetName().Name == name.Name) is { } shared) return shared;
        // Beside its manifest, or in its build's output (a module). null: the default context's (the framework).
        foreach (string path in new[] { Path.Combine(folder, name.Name + ".dll"), Path.Combine(folder, "bin", name.Name + ".dll") })
            if (File.Exists(path)) return LoadCopy(path);
        return null;
    }

    /// <summary>Loads a private disk copy (and its .pdb), leaving the build output free for the next build.</summary>
    public Assembly LoadCopy(string path)
    {
        lock (copyGate)
        {
            Directory.CreateDirectory(CopyDirectory);
            Hold();
            string copy = Path.Combine(CopyDirectory, Path.GetFileName(path));
            if (!File.Exists(copy))
            {
                File.Copy(path, copy);
                string pdb = Path.ChangeExtension(path, ".pdb");
                if (File.Exists(pdb)) File.Copy(pdb, Path.ChangeExtension(copy, ".pdb"));
            }
            return LoadFromAssemblyPath(copy);
        }
    }

    static bool TryDeleteCopy(string directory)
    {
        string full = Path.GetFullPath(directory);
        if (!string.Equals(Path.GetDirectoryName(full), CopyRoot, StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParseExact(Path.GetFileName(full), "N", out _)) return false;
        if (!OperatingSystem.IsWindows() && Holding.TryRemove(full, out var held)) held.Dispose();
        try { if (Directory.Exists(full)) Directory.Delete(full, recursive: true); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Deletes what earlier runs left behind (a version's copy stays while the Gateway runs). A copy a running Gateway has
    /// loaded is skipped: its assembly cannot be deleted on Windows, and elsewhere it is held. Recent ones may be a starting Gateway's, before it loaded them.</summary>
    public static void DeleteOldCopies()
    {
        ModScripts.PruneCache();
        if (!Directory.Exists(CopyRoot)) return;
        var before = DateTime.UtcNow - TimeSpan.FromMinutes(10);
        foreach (string directory in Directory.GetDirectories(CopyRoot))
        {
            if (Directory.GetLastWriteTimeUtc(directory) > before || InUse(directory)) continue;
            try { foreach (string dll in Directory.GetFiles(directory, "*.dll")) File.Delete(dll); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            TryDeleteCopy(directory);
        }
    }

    internal void ReleaseUnusedCopy()
    {
        lock (copyGate)
            if (!Assemblies.Any()) TryDeleteCopy(CopyDirectory);
    }

    /// <summary>Loads what a mod's files or its compiled scripts were read into, by the same private disk copy as
    /// <see cref="LoadCopy"/>: never from a stream.</summary>
    public Assembly LoadImage(byte[] image, byte[]? symbols) => LoadFromAssemblyPath(CopyImage(image, symbols));

    internal string CopyImage(byte[] image, byte[]? symbols)
    {
        lock (copyGate)
        {
            Directory.CreateDirectory(CopyDirectory);
            Hold();
            string copy = Path.Combine(CopyDirectory, Guid.NewGuid().ToString("N") + ".dll");
            File.WriteAllBytes(copy, image);
            if (symbols is not null) File.WriteAllBytes(Path.ChangeExtension(copy, ".pdb"), symbols);
            return copy;
        }
    }

    static void ClearReadOnly(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        }
        catch { }
    }

    /// <summary>Copies a binary (and optional .pdb) directly on disk into this context's immutable copy directory
    /// without allocating managed byte arrays.</summary>
    internal (string DllPath, string? PdbPath) CopyBinary(string sourceDll, string? sourcePdb = null)
    {
        lock (copyGate)
        {
            Directory.CreateDirectory(CopyDirectory);
            Hold();
            string copy = Path.Combine(CopyDirectory, Guid.NewGuid().ToString("N") + ".dll");
            File.Copy(sourceDll, copy);
            ClearReadOnly(copy);
            string? copyPdb = null;
            string pdb = sourcePdb ?? Path.ChangeExtension(sourceDll, ".pdb");
            if (File.Exists(pdb))
            {
                string targetPdb = Path.ChangeExtension(copy, ".pdb");
                try
                {
                    File.Copy(pdb, targetPdb);
                    ClearReadOnly(targetPdb);
                    copyPdb = targetPdb;
                }
                catch (FileNotFoundException)
                {
                    // Optional PDB disappeared concurrently (e.g. cache prune); proceed without symbols.
                }
                catch
                {
                    try { if (File.Exists(copy)) File.Delete(copy); } catch { }
                    try { if (File.Exists(targetPdb)) File.Delete(targetPdb); } catch { }
                    throw;
                }
            }
            return (copy, copyPdb);
        }
    }

    /// <summary>Compiles every method of a version's assemblies before any of it runs: skipped for ReadyToRun-compiled
    /// assemblies (whose methods are already native in the image), full prepare for non-R2R assemblies (a mod built
    /// without R2R, or compiled scripts), so no first call compiles in game. Generic methods compile per type argument,
    /// at their first use.</summary>
    public static (int Methods, TimeSpan Took) Precompile(IEnumerable<Assembly> assemblies)
    {
        long start = Stopwatch.GetTimestamp();
        int methods = 0;
        const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        foreach (var assembly in assemblies)
        {
            if (IsReadyToRun(assembly)) continue;
            foreach (var type in Types(assembly))
            {
                if (type.ContainsGenericParameters) continue;
                foreach (MethodBase method in type.GetMethods(Declared))
                {
                    if (!CanPrepare(method)) continue;
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    methods++;
                }
                foreach (MethodBase ctor in type.GetConstructors(Declared))
                {
                    if (!CanPrepare(ctor)) continue;
                    RuntimeHelpers.PrepareMethod(ctor.MethodHandle);
                    methods++;
                }
            }
        }
        return (methods, Stopwatch.GetElapsedTime(start));
    }

    static bool CanPrepare(MethodBase method) =>
        !method.IsAbstract
        && !method.ContainsGenericParameters
        && (method.Attributes & MethodAttributes.PinvokeImpl) == 0
        && (method.MethodImplementationFlags & (MethodImplAttributes.Runtime | MethodImplAttributes.InternalCall | MethodImplAttributes.Native | MethodImplAttributes.Unmanaged | MethodImplAttributes.ForwardRef)) == 0
        && method.GetMethodBody() is not null;

    static readonly bool ReadyToRunEnabled = IsReadyToRunEnvEnabled(
        GetEnvironmentVariableIgnoreCase("DOTNET_ReadyToRun"),
        GetEnvironmentVariableIgnoreCase("COMPlus_ReadyToRun"));

    static string? GetEnvironmentVariableIgnoreCase(string name)
    {
        string? exact = Environment.GetEnvironmentVariable(name);
        if (!string.IsNullOrWhiteSpace(exact) || OperatingSystem.IsWindows()) return exact;
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && key.Equals(name, StringComparison.OrdinalIgnoreCase)
                && entry.Value is string value && !string.IsNullOrWhiteSpace(value))
                return value;
        }
        return exact;
    }

    internal static bool IsReadyToRunEnvEnabled(string? dotnetValue, string? complusValue)
    {
        string? raw = !string.IsNullOrWhiteSpace(dotnetValue) ? dotnetValue : complusValue;
        if (string.IsNullOrWhiteSpace(raw)) return true;
        ReadOnlySpan<char> span = raw.AsSpan().Trim();
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) span = span[2..];
        return !uint.TryParse(span, System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out uint value)
            || value != 0;
    }

    // CoreCLR ReadyToRun PE CoffHeader.Machine = base arch XOR OS override (Windows 0, Linux 0x7B79, macOS 0x4644, FreeBSD 0xADC4).
    static readonly ushort ExpectedReadyToRunMachine = ResolveExpectedReadyToRunMachine();
    static readonly ushort ExpectedReadyToRunMajorVersion = ReadReadyToRunHeader(typeof(object).Assembly.Location, out _, out ushort major, out _) ? major : (ushort)0;

    static ushort ResolveExpectedReadyToRunMachine()
    {
        ushort arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => 0x8664,
            System.Runtime.InteropServices.Architecture.X86 => 0x014C,
            System.Runtime.InteropServices.Architecture.Arm64 => 0xAA64,
            System.Runtime.InteropServices.Architecture.Arm => 0x01C4,
            _ => 0,
        };
        if (arch == 0) return 0;
        if (OperatingSystem.IsWindows()) return arch;
        if (OperatingSystem.IsLinux()) return (ushort)(arch ^ 0x7B79);
        if (OperatingSystem.IsMacOS()) return (ushort)(arch ^ 0x4644);
        if (OperatingSystem.IsFreeBSD()) return (ushort)(arch ^ 0xADC4);
        return 0;
    }

    static bool ReadReadyToRunHeader(string location, out uint signature, out ushort majorVersion, out ushort minorVersion)
    {
        signature = 0;
        majorVersion = 0;
        minorVersion = 0;
        if (ExpectedReadyToRunMachine == 0 || location.Length == 0) return false;
        try
        {
            using var stream = new FileStream(location, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            if (pe.PEHeaders.CorHeader is not { } cor
                || (ushort)pe.PEHeaders.CoffHeader.Machine != ExpectedReadyToRunMachine)
                return false;
            var dir = cor.ManagedNativeHeaderDirectory;
            if (dir.Size < 8 || dir.RelativeVirtualAddress <= 0
                || !pe.PEHeaders.TryGetDirectoryOffset(dir, out int fileOffset)
                || fileOffset < 0 || fileOffset > stream.Length - 8)
                return false;
            stream.Seek(fileOffset, SeekOrigin.Begin);
            Span<byte> header = stackalloc byte[8];
            stream.ReadExactly(header);
            signature = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header);
            majorVersion = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
            minorVersion = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
            return signature == 0x00525452u; // "RTR\0"
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static bool IsReadyToRunImage(string location) =>
        ReadyToRunEnabled
        && ExpectedReadyToRunMajorVersion > 0
        && ReadReadyToRunHeader(location, out _, out ushort majorVersion, out _)
        && majorVersion == ExpectedReadyToRunMajorVersion;

    static bool IsReadyToRun(Assembly assembly) =>
        AssemblyLoadContext.GetLoadContext(assembly)?.IsCollectible != true
        && IsReadyToRunImage(assembly.Location);

    static Type[] Types(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { return [.. ex.Types.OfType<Type>()]; }
    }
}
