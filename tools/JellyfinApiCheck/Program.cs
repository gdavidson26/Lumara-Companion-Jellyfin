// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace JellyfinApiCheck;

/// <summary>
/// Checks each plugin build against every Jellyfin release it can be installed on.
/// Usage: <c>JellyfinApiCheck --plugin-bin &lt;bin/Release&gt; [--oldest 10.11.0] [--releases 12.4.0,...] [--cache dir]</c>.
/// Exit code 0 when nothing is missing, 1 when something is, 2 for bad arguments.
/// </summary>
internal static class Program
{
    private const string PluginDll = "Jellyfin.Plugin.LumaraCompanion.dll";

    private static async Task<int> Main(string[] args)
    {
        var options = Parse(args);
        if (options is null || !options.TryGetValue("--plugin-bin", out var bin) || !Directory.Exists(bin))
        {
            Console.Error.WriteLine("Usage: JellyfinApiCheck --plugin-bin <plugin bin/Release folder> [--oldest 10.11.0] [--releases 12.4.0,10.11.11] [--cache <folder>]");
            return 2;
        }

        // Each build (net9.0 -> 10.11, net10.0 -> 12.x) with the Jellyfin version it was compiled against.
        var builds = Directory.GetDirectories(bin)
            .Select(d => Path.Combine(d, PluginDll))
            .Where(File.Exists)
            .Select(p => (Path: p, Reference: ReferencedJellyfin(p)))
            .Where(b => b.Reference is not null)
            .OrderBy(b => b.Reference)
            .ToList();
        if (builds.Count == 0)
        {
            Console.Error.WriteLine($"No {PluginDll} builds under {bin}. Build the plugin first (dotnet build -c Release).");
            return 2;
        }

        using var releases = new JellyfinReleases(options.GetValueOrDefault("--cache") ?? Path.Combine(Path.GetTempPath(), "jellyfin-api-check"));
        var wanted = options.TryGetValue("--releases", out var list)
            ? list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Version.Parse).ToList()
            : await releases.StableSinceAsync(Version.Parse(options.GetValueOrDefault("--oldest") ?? "10.11.0")).ConfigureAwait(false);

        var frameworks = FrameworkDirs();
        var summary = new StringBuilder("| Jellyfin | Plugin build | Types | Members | Result |\n|---|---|---|---|---|\n");
        var failed = 0;
        foreach (var release in wanted)
        {
            // Jellyfin installs the newest build whose target is not newer than the server
            // (targetAbi), so a 12.x server gets the 12 build and 13.x would get it too.
            var build = builds.LastOrDefault(b => b.Reference!.Major <= release.Major);
            var name = JellyfinReleases.Normalize(release);
            if (build.Path is null)
            {
                Console.WriteLine($"{name}: no plugin build installs on this release, skipped");
                continue;
            }

            var tfm = Path.GetFileName(Path.GetDirectoryName(build.Path))!;
            var result = ApiChecker.Check(build.Path, await releases.AssembliesAsync(release).ConfigureAwait(false), frameworks);
            var ok = result.Problems.Count == 0;
            failed += ok ? 0 : 1;
            Console.WriteLine($"{name} ({tfm} build, compiled against {build.Reference}): {result.Types} types, {result.Members} members, "
                + (ok ? "OK" : $"{result.Problems.Count} problem(s)"));
            foreach (var problem in result.Problems)
            {
                Console.WriteLine("  " + problem);
            }

            summary.Append(System.Globalization.CultureInfo.InvariantCulture,
                $"| {name} | {tfm} ({build.Reference}) | {result.Types} | {result.Members} | {(ok ? "OK" : $"{result.Problems.Count} problem(s)")} |\n");
        }

        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } stepSummary)
        {
            await File.AppendAllTextAsync(stepSummary, "### Jellyfin API compatibility\n\n" + summary).ConfigureAwait(false);
        }

        Console.WriteLine(failed == 0 ? "Every release has every Jellyfin API the plugin uses." : $"{failed} release(s) are missing APIs the plugin uses.");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>The MediaBrowser.Controller version a plugin build references.</summary>
    private static Version? ReferencedJellyfin(string dll)
    {
        using var stream = File.OpenRead(dll);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        return md.AssemblyReferences
            .Select(md.GetAssemblyReference)
            .Where(r => md.GetString(r.Name) == "MediaBrowser.Controller")
            .Select(r => r.Version)
            .FirstOrDefault();
    }

    /// <summary>The running .NET's shared framework, plus ASP.NET Core's (controllers use its types).</summary>
    private static List<string> FrameworkDirs()
    {
        var core = RuntimeEnvironment.GetRuntimeDirectory().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var version = Version.Parse(Path.GetFileName(core).Split('-')[0]);
        var shared = Path.GetDirectoryName(Path.GetDirectoryName(core))!;
        var asp = Directory.Exists(Path.Combine(shared, "Microsoft.AspNetCore.App"))
            ? Directory.GetDirectories(Path.Combine(shared, "Microsoft.AspNetCore.App"))
                .Where(d => Version.TryParse(Path.GetFileName(d).Split('-')[0], out var v) && v.Major == version.Major)
                .OrderBy(d => Version.Parse(Path.GetFileName(d).Split('-')[0]))
                .LastOrDefault()
            : null;
        if (asp is null)
        {
            throw new InvalidOperationException($"The ASP.NET Core {version.Major} runtime isn't installed next to {core}; install the .NET SDK.");
        }

        return [core, asp];
    }

    private static Dictionary<string, string>? Parse(string[] args)
    {
        if (args.Length % 2 != 0)
        {
            return null;
        }

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
        {
            options[args[i]] = args[i + 1];
        }

        return options;
    }
}
