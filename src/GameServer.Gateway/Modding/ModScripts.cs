using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using GameServer.Modding;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

/// <summary>
/// A mod's loose <c>.cs</c> files (Agents/docs/dev/modding.md), compiled into one assembly and cached on disk by a
/// content-and-reference SHA-256 fingerprint (falling back to a private temporary disk copy when the cache directory is unwritable).
/// They see the framework, GameServer.Modding, the assemblies in their folder and those of the mods they depend on; the
/// server's other assemblies are not offered to the compiler, as <see cref="ModLoadContext"/> does not offer them at run time.
/// </summary>
public static class ModScripts
{
    /// <summary>What a script file has without writing it.</summary>
    const string Usings = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using GameServer.Modding;
        """;

    const string CacheFormatVersion = "modscripts-v2";
    const int MaxCachedScriptAssemblies = 128;
    const int PruneWriteThreshold = 16;
    static readonly TimeSpan MaxScriptCacheAge = TimeSpan.FromDays(14);
    static readonly TimeSpan PruneInterval = TimeSpan.FromMinutes(5);
    static readonly string ScriptCacheDir = ResolveScriptCacheDir();
    static long _lastPruneTicks;
    static int _writesSincePrune;

    static string ResolveScriptCacheDir()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
            return Path.Combine(localAppData, "LocalExile", "script-cache");
        string user = Environment.UserName;
        string safeUser = string.IsNullOrEmpty(user) ? "user" : string.Concat(user.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        return Path.Combine(Path.GetTempPath(), $"localexile-script-cache-{safeUser}");
    }

    static void MaybePruneCache(bool afterWrite = false)
    {
        long nowTicks = DateTime.UtcNow.Ticks;
        long lastTicks = Volatile.Read(ref _lastPruneTicks);
        bool due = lastTicks == 0 || (nowTicks - lastTicks) >= PruneInterval.Ticks;
        if (afterWrite)
        {
            if (Interlocked.Increment(ref _writesSincePrune) >= PruneWriteThreshold)
                due = true;
        }
        if (due) PruneCache();
    }

    internal static void PruneCache()
    {
        Interlocked.Exchange(ref _lastPruneTicks, DateTime.UtcNow.Ticks);
        Interlocked.Exchange(ref _writesSincePrune, 0);
        if (!Directory.Exists(ScriptCacheDir)) return;
        try
        {
            DateTime now = DateTime.UtcNow;
            DateTime tmpCutoff = now - TimeSpan.FromMinutes(10);
            foreach (string tmp in Directory.EnumerateFiles(ScriptCacheDir, "*.tmp"))
                try { if (File.GetLastWriteTimeUtc(tmp) < tmpCutoff) File.Delete(tmp); } catch { }

            DateTime oldCutoff = now - MaxScriptCacheAge;
            var entries = new List<(string Dll, DateTime LastWriteUtc)>();
            foreach (string dll in Directory.EnumerateFiles(ScriptCacheDir, "*.dll"))
            {
                DateTime mtime;
                try { mtime = File.GetLastWriteTimeUtc(dll); } catch { continue; }
                if (mtime < oldCutoff)
                {
                    TryDeleteCacheEntry(dll);
                    continue;
                }
                entries.Add((dll, mtime));
            }
            if (entries.Count > MaxCachedScriptAssemblies)
            {
                entries.Sort(static (a, b) => a.LastWriteUtc.CompareTo(b.LastWriteUtc));
                int excess = entries.Count - MaxCachedScriptAssemblies;
                for (int i = 0; i < excess; i++)
                    TryDeleteCacheEntry(entries[i].Dll);
            }
            foreach (string pdb in Directory.EnumerateFiles(ScriptCacheDir, "*.pdb"))
                try
                {
                    if (File.GetLastWriteTimeUtc(pdb) < tmpCutoff && !File.Exists(Path.ChangeExtension(pdb, ".dll")))
                        File.Delete(pdb);
                }
                catch { }
        }
        catch { }
    }

    static void TryDeleteCacheEntry(string dllPath)
    {
        try { File.Delete(dllPath); } catch { }
        try
        {
            string pdb = Path.ChangeExtension(dllPath, ".pdb");
            if (File.Exists(pdb)) File.Delete(pdb);
        }
        catch { }
    }

    /// <summary>The compiler's errors, as <c>file(line,column): CS0000 text</c>.</summary>
    public sealed class CompileException(string message) : Exception(message);

    /// <summary>The script files in a mod's root folder (shared/legacy) and its <c>Server/</c> subfolder (excluding <c>Client/</c>), in a stable order.</summary>
    public static string[] Sources(string folder)
    {
        List<string> files = [.. Directory.GetFiles(folder, "*.cs")];
        string server = Path.Combine(folder, "Server");
        if (Directory.Exists(server)) files.AddRange(Directory.GetFiles(server, "*.cs"));
        files.Sort(StringComparer.Ordinal);
        return [.. files];
    }

    // Roslyn loads only here: a server with no scripts never pays for it.
    static readonly Lazy<MetadataReference[]> Platform = new(() =>
    {
        string runtime = RuntimeEnvironment.GetRuntimeDirectory();
        return [.. Directory.GetFiles(runtime, "*.dll").Where(IsFramework).Where(IsManaged)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(typeof(IMod).Assembly.Location))
            // The server itself, as a project mod or module compiles against it: GameEvents, the connection, the client protocol.
            .Concat(new[] { typeof(GameEvents).Assembly, typeof(GameServer.Core.Protocol.Instance.Item).Assembly }
                .Where(a => a.Location.Length > 0).Select(a => (MetadataReference)MetadataReference.CreateFromFile(a.Location)))];
    });

    // In a release the runtime's folder is the server's own (self-contained), with the server's assemblies and packages in it.
    static bool IsFramework(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        return name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal)
            || name.StartsWith("Microsoft.VisualBasic", StringComparison.Ordinal) || name is "System" or "mscorlib" or "netstandard" or "WindowsBase" or "Microsoft.CSharp";
    }

    static bool IsManaged(string path)
    {
        try { AssemblyName.GetAssemblyName(path); return true; }
        catch (BadImageFormatException) { return false; }
    }

    internal static (string FullPath, string Content)[] ReadSources(IReadOnlyList<string> files)
    {
        var sources = new (string FullPath, string Content)[files.Count];
        for (int i = 0; i < files.Count; i++)
        {
            string full = Path.GetFullPath(files[i]);
            sources[i] = (full, File.ReadAllText(full, Encoding.UTF8));
        }
        return sources;
    }

    /// <summary>Computes a content-addressed SHA-256 fingerprint for already-read script sources, references, and host
    /// assemblies without initializing Roslyn.</summary>
    internal static string Fingerprint(string id, IReadOnlyList<(string FullPath, string Content)> sources, IReadOnlyList<string> referencePaths)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendString(sha, CacheFormatVersion);
        AppendString(sha, id);
        AppendString(sha, Usings);
        AppendString(sha, RuntimeInformation.FrameworkDescription);
        AppendGuid(sha, typeof(object).Assembly.ManifestModule.ModuleVersionId);
        AppendGuid(sha, typeof(IMod).Assembly.ManifestModule.ModuleVersionId);
        AppendGuid(sha, typeof(GameEvents).Assembly.ManifestModule.ModuleVersionId);
        AppendGuid(sha, typeof(GameServer.Core.Protocol.Instance.Item).Assembly.ManifestModule.ModuleVersionId);

        AppendInt(sha, sources.Count);
        for (int i = 0; i < sources.Count; i++)
        {
            AppendString(sha, sources[i].FullPath);
            AppendString(sha, sources[i].Content);
        }

        AppendInt(sha, referencePaths.Count);
        if (referencePaths.Count > 0)
        {
            byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(16384);
            try
            {
                for (int i = 0; i < referencePaths.Count; i++)
                    AppendAssemblyIdentity(sha, referencePaths[i], buffer);
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        sha.GetHashAndReset(digest);
        return Convert.ToHexStringLower(digest);
    }

    static void AppendAssemblyIdentity(IncrementalHash sha, string path, byte[] buffer)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        AppendLong(sha, stream.Length);
        try
        {
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            if (pe.HasMetadata)
            {
                var reader = pe.GetMetadataReader();
                string name = reader.IsAssembly
                    ? reader.GetString(reader.GetAssemblyDefinition().Name)
                    : reader.GetString(reader.GetModuleDefinition().Name);
                var mvid = reader.GetGuid(reader.GetModuleDefinition().Mvid);
                AppendString(sha, name);
                AppendGuid(sha, mvid);
                return;
            }
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException) { }
        AppendString(sha, Path.GetFileName(path));
        stream.Position = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            sha.AppendData(buffer.AsSpan(0, read));
    }

    static void AppendString(IncrementalHash sha, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        AppendInt(sha, bytes.Length);
        sha.AppendData(bytes);
    }

    static void AppendInt(IncrementalHash sha, int value)
    {
        Span<byte> b = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(b, value);
        sha.AppendData(b);
    }

    static void AppendLong(IncrementalHash sha, long value)
    {
        Span<byte> b = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(b, value);
        sha.AppendData(b);
    }

    static void AppendGuid(IncrementalHash sha, Guid value)
    {
        Span<byte> b = stackalloc byte[16];
        value.TryWriteBytes(b);
        sha.AppendData(b);
    }

    internal static bool HasValidPeMetadata(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            if (!pe.HasMetadata) return false;
            long length = stream.Length;
            int metadataStart = pe.PEHeaders.MetadataStartOffset;
            int metadataSize = pe.PEHeaders.MetadataSize;
            if (metadataStart < 0 || metadataSize <= 0 || (long)metadataStart + metadataSize > length)
                return false;
            var sections = pe.PEHeaders.SectionHeaders;
            for (int i = 0; i < sections.Length; i++)
            {
                var s = sections[i];
                if (s.PointerToRawData < 0 || s.SizeOfRawData < 0
                    || (s.SizeOfRawData > 0 && (long)s.PointerToRawData + s.SizeOfRawData > length))
                    return false;
            }
            var reader = pe.GetMetadataReader();
            if (!reader.IsAssembly) return false;
            _ = reader.GetAssemblyDefinition();
            return true;
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Copies cached compiled script binaries into <paramref name="context"/>, compiling with Roslyn only on
    /// cache miss (falling back to the load context's private temp copy if the script cache directory is unwritable).</summary>
    internal static (string DllPath, string? PdbPath) LoadOrCompile(string id, IReadOnlyList<string> files, IReadOnlyList<string> referencePaths,
        ModLoadContext context)
    {
        MaybePruneCache();
        var sources = ReadSources(files);
        string fingerprint = Fingerprint(id, sources, referencePaths);
        string dll = Path.Combine(ScriptCacheDir, fingerprint + ".dll");
        string pdb = Path.Combine(ScriptCacheDir, fingerprint + ".pdb");
        if (File.Exists(dll))
        {
            try
            {
                if (!HasValidPeMetadata(dll))
                    throw new BadImageFormatException("Cached script assembly has no valid PE metadata.");
                try
                {
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(dll) > TimeSpan.FromHours(1))
                        File.SetLastWriteTimeUtc(dll, DateTime.UtcNow);
                }
                catch { }
                return context.CopyBinary(dll, File.Exists(pdb) ? pdb : null);
            }
            catch (BadImageFormatException)
            {
                // Self-heal a truncated/corrupt cached DLL by removing it and recompiling below.
                TryDeleteCacheEntry(dll);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Concurrent prune or Windows file lock on the cache file; recompile cleanly below.
            }
        }

        var compiled = CompileFromSources(id, sources, referencePaths);
        try
        {
            Directory.CreateDirectory(ScriptCacheDir);
            WriteAtomic(pdb, compiled.Pdb);
            WriteAtomic(dll, compiled.Dll);
            MaybePruneCache(afterWrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cache directory is unwritable or another process wrote concurrently; load directly from compiled bytes.
        }
        string copiedDll = context.CopyImage(compiled.Dll, compiled.Pdb);
        string copiedPdb = Path.ChangeExtension(copiedDll, ".pdb");
        return (copiedDll, File.Exists(copiedPdb) ? copiedPdb : null);
    }

    internal static void WriteAtomic(string path, byte[] bytes)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>Compiles the files; <paramref name="references"/> are the images of the other assemblies they may use.</summary>
    public static (byte[] Dll, byte[] Pdb) Compile(string id, IReadOnlyList<string> files, IEnumerable<byte[]> references) =>
        CompileCore(id, ReadSources(files), [.. Platform.Value, .. references.Select(image => MetadataReference.CreateFromImage(image))]);

    /// <summary>Compiles already-read script sources against assembly reference paths without retaining raw DLL byte arrays in memory.</summary>
    internal static (byte[] Dll, byte[] Pdb) CompileFromSources(string id, IReadOnlyList<(string FullPath, string Content)> sources, IReadOnlyList<string> referencePaths)
    {
        var refs = new List<MetadataReference>(Platform.Value.Length + referencePaths.Count);
        refs.AddRange(Platform.Value);
        for (int i = 0; i < referencePaths.Count; i++)
        {
            using var stream = new FileStream(referencePaths[i], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            refs.Add(MetadataReference.CreateFromStream(stream));
        }
        return CompileCore(id, sources, refs);
    }

    static (byte[] Dll, byte[] Pdb) CompileCore(string id, IReadOnlyList<(string FullPath, string Content)> sources, IEnumerable<MetadataReference> references)
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var trees = sources.Select(src => CSharpSyntaxTree.ParseText(src.Content, options, src.FullPath, Encoding.UTF8))
            .Append(CSharpSyntaxTree.ParseText(Usings, options)).ToList();
        var compilation = CSharpCompilation.Create(id + ".scripts", trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable,
                optimizationLevel: OptimizationLevel.Debug, deterministic: true));
        using var dll = new MemoryStream();
        using var pdb = new MemoryStream();
        var result = compilation.Emit(dll, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        if (!result.Success)
        {
            var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            throw new CompileException(string.Join(" | ", errors.Take(5).Select(Describe))
                + (errors.Count > 5 ? $" | and {errors.Count - 5} more" : ""));
        }
        return (dll.ToArray(), pdb.ToArray());
    }

    static string Describe(Diagnostic error)
    {
        var at = error.Location.GetLineSpan();
        return $"{Path.GetFileName(at.Path)}({at.StartLinePosition.Line + 1},{at.StartLinePosition.Character + 1}): {error.Id} {error.GetMessage()}";
    }
}
