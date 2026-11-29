// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).

using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace JellyfinApiCheck;

/// <summary>
/// Turns signatures in the plugin's metadata into text such as
/// <c>System.Collections.Generic.IEnumerable`1&lt;!0&gt;</c>, the same form
/// <see cref="ApiChecker"/> builds from a release's types, so the two can be compared.
/// <c>!n</c> is a type's generic parameter, <c>!!n</c> a method's.
/// </summary>
internal sealed class SignatureText(MetadataReader md) : ISignatureTypeProvider<string, object?>
{
    /// <summary>The assembly a type reference points into, and the type's full name.</summary>
    /// <param name="handle">A type reference (or definition: assembly <c>null</c>).</param>
    /// <returns>Assembly name (<c>null</c> when not another assembly) and "Namespace.Outer+Inner".</returns>
    public (string? Assembly, string Name) Reference(EntityHandle handle)
    {
        if (handle.Kind == HandleKind.TypeDefinition)
        {
            return (null, GetTypeFromDefinition(md, (TypeDefinitionHandle)handle, 0));
        }

        var reference = md.GetTypeReference((TypeReferenceHandle)handle);
        var name = md.GetString(reference.Name);
        var scope = reference.ResolutionScope;
        if (scope.Kind == HandleKind.TypeReference)
        {
            var (asm, outer) = Reference((TypeReferenceHandle)scope);
            return (asm, outer + "+" + name);
        }

        var ns = md.GetString(reference.Namespace);
        var full = string.IsNullOrEmpty(ns) ? name : ns + "." + name;
        return scope.Kind == HandleKind.AssemblyReference
            ? (md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)scope).Name), full)
            : (null, full);
    }

    /// <summary>The type reference a member reference belongs to, unwrapping <c>Foo&lt;T&gt;</c>.</summary>
    /// <param name="parent">The member reference's parent.</param>
    /// <returns>The type reference, or <c>null</c> for members of the plugin's own types.</returns>
    public EntityHandle? ParentReference(EntityHandle parent)
    {
        if (parent.Kind == HandleKind.TypeReference)
        {
            return parent;
        }

        if (parent.Kind != HandleKind.TypeSpecification)
        {
            return null;
        }

        var reader = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)parent).Signature);
        if (reader.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
        {
            return null;
        }

        reader.ReadSignatureTypeCode(); // class or value type
        var generic = reader.ReadTypeHandle();
        return generic.Kind == HandleKind.TypeReference ? generic : null;
    }

    /// <inheritdoc />
    public string GetPrimitiveType(PrimitiveTypeCode typeCode) => "System." + typeCode switch
    {
        PrimitiveTypeCode.IntPtr => "IntPtr",
        PrimitiveTypeCode.UIntPtr => "UIntPtr",
        _ => typeCode.ToString(),
    };

    /// <inheritdoc />
    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
    {
        var definition = reader.GetTypeDefinition(handle);
        var name = reader.GetString(definition.Name);
        if (definition.IsNested)
        {
            return GetTypeFromDefinition(reader, definition.GetDeclaringType(), 0) + "+" + name;
        }

        var ns = reader.GetString(definition.Namespace);
        return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    }

    /// <inheritdoc />
    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => Reference(handle).Name;

    /// <inheritdoc />
    public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

    /// <inheritdoc />
    public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => genericType + "<" + string.Join(",", typeArguments) + ">";

    /// <inheritdoc />
    public string GetArrayType(string elementType, ArrayShape shape) => elementType + $"[{shape.Rank}]";

    /// <inheritdoc />
    public string GetSZArrayType(string elementType) => elementType + "[]";

    /// <inheritdoc />
    public string GetByReferenceType(string elementType) => elementType + "&";

    /// <inheritdoc />
    public string GetPointerType(string elementType) => elementType + "*";

    /// <inheritdoc />
    public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;

    /// <inheritdoc />
    public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;

    /// <inheritdoc />
    public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;

    /// <inheritdoc />
    public string GetPinnedType(string elementType) => elementType;

    /// <inheritdoc />
    public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
}
