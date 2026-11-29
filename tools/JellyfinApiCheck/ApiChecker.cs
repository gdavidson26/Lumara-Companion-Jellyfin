// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace JellyfinApiCheck;

/// <summary>
/// Compares one plugin build with one Jellyfin release's assemblies and lists what would
/// fail at run time:
/// <list type="bullet">
/// <item>a referenced Jellyfin type that's gone (<c>TypeLoadException</c>),</item>
/// <item>a referenced method or field that's gone or changed shape (<c>MissingMethodException</c>,
/// <c>MissingFieldException</c>; found for real when <c>IUserManager.Users</c> became
/// <c>GetUsers()</c> in 10.11.11),</item>
/// <item>an interface or abstract member a plugin class no longer implements (the class
/// fails to load),</item>
/// <item>an override whose base member is gone (it is silently never called).</item>
/// </list>
/// Calls made through reflection (<c>JellyfinCompat</c>) aren't visible here; that's what
/// reflection is for. Behavior changes need the live checks on a running server.
/// </summary>
internal static class ApiChecker
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>What was checked and what's wrong.</summary>
    /// <param name="Types">Jellyfin types referenced.</param>
    /// <param name="Members">Jellyfin members referenced.</param>
    /// <param name="Problems">One line per problem.</param>
    public sealed record Result(int Types, int Members, IReadOnlyList<string> Problems);

    /// <summary>Checks <paramref name="pluginPath"/> against the assemblies in <paramref name="jellyfinDir"/>.</summary>
    /// <param name="pluginPath">The plugin DLL.</param>
    /// <param name="jellyfinDir">A release's Jellyfin assemblies.</param>
    /// <param name="frameworkDirs">.NET and ASP.NET Core shared framework folders (for resolving their types).</param>
    /// <returns>The result.</returns>
    public static Result Check(string pluginPath, string jellyfinDir, IEnumerable<string> frameworkDirs)
    {
        var pluginFile = Path.GetFullPath(pluginPath);
        var jfFiles = Directory.GetFiles(jellyfinDir, "*.dll");
        var jellyfin = jfFiles.Select(Path.GetFileNameWithoutExtension).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paths = jfFiles
            .Concat(frameworkDirs.SelectMany(d => Directory.GetFiles(d, "*.dll")))
            .Append(pluginFile)
            .ToList();
        using var mlc = new MetadataLoadContext(new PathAssemblyResolver(paths), "System.Private.CoreLib");
        var problems = new List<string>();
        var (types, members) = CheckReferences(mlc, pluginFile, jellyfin, problems);
        CheckPluginTypes(mlc, pluginFile, jellyfin, problems);
        return new Result(types, members, problems.Distinct().ToList());
    }

    private static (int Types, int Members) CheckReferences(MetadataLoadContext mlc, string pluginFile, HashSet<string> jellyfin, List<string> problems)
    {
        int types = 0, members = 0;
        using var stream = File.OpenRead(pluginFile);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        var sig = new SignatureText(md);

        foreach (var handle in md.TypeReferences)
        {
            var (asm, name) = sig.Reference(handle);
            if (asm is null || !jellyfin.Contains(asm))
            {
                continue;
            }

            types++;
            if (FindType(mlc, asm, name) is null)
            {
                problems.Add($"type missing: [{asm}]{name}");
            }
        }

        foreach (var handle in md.MemberReferences)
        {
            var reference = md.GetMemberReference(handle);
            if (sig.ParentReference(reference.Parent) is not { } parent)
            {
                continue;
            }

            var (asm, typeName) = sig.Reference(parent);
            if (asm is null || !jellyfin.Contains(asm))
            {
                continue;
            }

            members++;
            var name = md.GetString(reference.Name);
            if (FindType(mlc, asm, typeName) is not { } type)
            {
                problems.Add($"member on a missing type: [{asm}]{typeName}::{name}");
                continue;
            }

            if (reference.GetKind() == MemberReferenceKind.Field)
            {
                var fieldType = reference.DecodeFieldSignature(sig, null);
                if (!Hierarchy(type).SelectMany(t => t.GetFields(All)).Any(f => f.Name == name && Format(f.FieldType) == fieldType))
                {
                    problems.Add($"field missing: {typeName}::{name} : {fieldType}");
                }

                continue;
            }

            var method = reference.DecodeMethodSignature(sig, null);
            var wanted = Key(method.Header.IsInstance, method.GenericParameterCount, method.ReturnType, method.ParameterTypes);
            var found = Hierarchy(type)
                .SelectMany(t => name == ".ctor" ? t.GetConstructors(All).Cast<MethodBase>() : t.GetMethods(All).Where(m => m.Name == name))
                .Select(Key)
                .ToList();
            if (!found.Contains(wanted))
            {
                problems.Add($"method missing: {typeName}::{name} {wanted}"
                    + (found.Count > 0 ? $" (the release has: {string.Join("; ", found)})" : string.Empty));
            }
        }

        return (types, members);
    }

    private static void CheckPluginTypes(MetadataLoadContext mlc, string pluginFile, HashSet<string> jellyfin, List<string> problems)
    {
        var plugin = mlc.LoadFromAssemblyPath(pluginFile);
        Type[] types;
        try
        {
            types = plugin.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = e.Types.OfType<Type>().ToArray();
            problems.AddRange(e.LoaderExceptions.Select(x => $"plugin type failed to load: {x?.Message}"));
        }

        bool FromJellyfin(Type t) => jellyfin.Contains(t.Assembly.GetName().Name ?? string.Empty);

        foreach (var type in types.Where(t => !t.IsInterface))
        {
            try
            {
                var all = Hierarchy(type).SelectMany(t => t.GetMethods(All)).ToList();
                if (!type.IsAbstract)
                {
                    foreach (var iface in type.GetInterfaces().Where(FromJellyfin))
                    {
                        foreach (var member in iface.GetMethods().Where(m => m.IsAbstract))
                        {
                            var key = Key(member);
                            // Implicit ("Name") or explicit ("Namespace.IFace.Name") implementations.
                            if (!all.Any(m => !m.IsAbstract && (m.Name == member.Name || m.Name.EndsWith("." + member.Name, StringComparison.Ordinal)) && Key(m) == key))
                            {
                                problems.Add($"{type.FullName} doesn't implement {iface.FullName}.{member.Name} {key}");
                            }
                        }
                    }

                    var own = Hierarchy(type).TakeWhile(t => t.Assembly == plugin).SelectMany(t => t.GetMethods(All)).ToList();
                    foreach (var baseType in Hierarchy(type.BaseType).Where(FromJellyfin))
                    {
                        foreach (var member in baseType.GetMethods(All).Where(m => m.IsAbstract))
                        {
                            if (!own.Any(m => !m.IsAbstract && m.Name == member.Name && Key(m) == Key(member)))
                            {
                                problems.Add($"{type.FullName} doesn't override abstract {baseType.FullName}.{member.Name} {Key(member)}");
                            }
                        }
                    }
                }

                // "override" (virtual without newslot); explicit implementations have dotted names.
                foreach (var method in type.GetMethods(All).Where(m => m.IsVirtual && !m.Attributes.HasFlag(MethodAttributes.NewSlot) && !m.Name.Contains('.', StringComparison.Ordinal)))
                {
                    if (!Hierarchy(type.BaseType).Any(b => b.GetMethods(All).Any(x => x.IsVirtual && x.Name == method.Name && Key(x) == Key(method))))
                    {
                        problems.Add($"{type.FullName}.{method.Name} overrides a member that no longer exists");
                    }
                }
            }
            catch (Exception e) when (e is FileNotFoundException or TypeLoadException or NotSupportedException)
            {
                problems.Add($"{type.FullName}: {e.GetType().Name}: {e.Message}");
            }
        }
    }

    /// <summary>A type by name, following type forwarders (as the runtime does).</summary>
    private static Type? FindType(MetadataLoadContext mlc, string assembly, string name)
    {
        try
        {
            var asm = mlc.LoadFromAssemblyName(assembly);
            return asm.GetType(name, false) ?? asm.GetForwardedTypes().FirstOrDefault(t => t.FullName == name);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The type, its base types and (for interfaces) inherited interfaces.</summary>
    private static IEnumerable<Type> Hierarchy(Type? start)
    {
        var seen = new HashSet<Type>();
        var queue = new Queue<Type>();
        if (start is not null)
        {
            queue.Enqueue(start);
        }

        while (queue.Count > 0)
        {
            var t = queue.Dequeue();
            if (!seen.Add(t))
            {
                continue;
            }

            yield return t;
            Type? next = null;
            try
            {
                next = t.BaseType;
            }
            catch (FileNotFoundException)
            {
                // A base type from an assembly that isn't here (e.g. EF Core): not Jellyfin's API.
            }

            if (next is not null)
            {
                queue.Enqueue(next);
            }

            if (t.IsInterface)
            {
                foreach (var i in t.GetInterfaces())
                {
                    queue.Enqueue(i);
                }
            }
        }
    }

    private static string Key(MethodBase m)
    {
        var ret = m is MethodInfo mi ? Format(mi.ReturnType) : "System.Void";
        var generic = m.IsGenericMethodDefinition ? m.GetGenericArguments().Length : 0;
        return Key(!m.IsStatic, generic, ret, m.GetParameters().Select(p => Format(p.ParameterType)).ToImmutableArray());
    }

    private static string Key(bool instance, int generic, string ret, ImmutableArray<string> parameters) =>
        $"{(instance ? string.Empty : "static ")}{ret} `{generic}({string.Join(", ", parameters)})";

    /// <summary>The same text <see cref="SignatureText"/> produces from metadata, for a loaded type.</summary>
    private static string Format(Type t)
    {
        if (t.IsGenericParameter)
        {
            return (t.IsGenericMethodParameter ? "!!" : "!") + t.GenericParameterPosition;
        }

        if (t.HasElementType)
        {
            var element = Format(t.GetElementType()!);
            return t.IsByRef ? element + "&"
                : t.IsPointer ? element + "*"
                : t.IsSZArray ? element + "[]"
                : element + $"[{t.GetArrayRank()}]";
        }

        if (t.IsConstructedGenericType)
        {
            return Name(t.GetGenericTypeDefinition()) + "<" + string.Join(",", t.GetGenericArguments().Select(Format)) + ">";
        }

        // A generic definition inside a signature means "instantiated with its own parameters".
        return t.IsGenericTypeDefinition
            ? Name(t) + "<" + string.Join(",", t.GetGenericArguments().Select(Format)) + ">"
            : Name(t);
    }

    private static string Name(Type t) => t.IsNested
        ? Name(t.DeclaringType!) + "+" + t.Name
        : string.IsNullOrEmpty(t.Namespace) ? t.Name : t.Namespace + "." + t.Name;
}
