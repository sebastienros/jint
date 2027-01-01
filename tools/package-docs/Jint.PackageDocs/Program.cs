using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;

// The compiler documents every member, also the internal and private ones, and has no option to leave them out. This
// copies a documentation file with the members that another assembly can see.
if (args.Length != 3)
{
    Console.Error.WriteLine("usage: Jint.PackageDocs <assembly> <documentation file> <output file>");
    return 2;
}

var visible = VisibleMembers.Read(args[0]);
var document = XDocument.Load(args[1], LoadOptions.PreserveWhitespace);
var members = document.Descendants("member").ToList();
var byId = members.ToLookup(static member => member.Attribute("name")!.Value, StringComparer.Ordinal);

// A visible member can take its text from one that is not, which then has to stay.
var kept = new HashSet<XElement>();
var pending = new Queue<XElement>(members.Where(member => visible.Contains(VisibleMembers.WithoutSignature(member.Attribute("name")!.Value))));
while (pending.TryDequeue(out var member))
{
    if (!kept.Add(member))
    {
        continue;
    }

    foreach (var inherited in member.Descendants("inheritdoc"))
    {
        if (inherited.Attribute("cref") is { } source)
        {
            foreach (var target in byId[source.Value])
            {
                pending.Enqueue(target);
            }
        }
    }
}

if (kept.Count == 0)
{
    Console.Error.WriteLine($"{args[1]} documents no visible member of {args[0]}.");
    return 1;
}

foreach (var member in members)
{
    if (!kept.Contains(member))
    {
        if (member.NextNode is XText whitespace)
        {
            whitespace.Remove();
        }

        member.Remove();
    }
}

document.Save(args[2], SaveOptions.DisableFormatting);
return 0;

/// <summary>
/// The members of an assembly that code outside it can see, as documentation comment ids without kind and signature.
/// Overloads share an entry, so the documentation of an internal overload of a public method stays.
/// </summary>
internal static class VisibleMembers
{
    internal static HashSet<string> Read(string assembly)
    {
        using var stream = File.OpenRead(assembly);
        using var image = new PEReader(stream);
        var metadata = image.GetMetadataReader();
        var visible = new HashSet<string>(StringComparer.Ordinal);

        foreach (var handle in metadata.TypeDefinitions)
        {
            if (!IsVisible(metadata, handle))
            {
                continue;
            }

            var type = metadata.GetTypeDefinition(handle);
            var name = NameOf(metadata, handle);
            visible.Add(name);

            foreach (var field in type.GetFields().Select(metadata.GetFieldDefinition))
            {
                if ((field.Attributes & FieldAttributes.FieldAccessMask) is FieldAttributes.Public or FieldAttributes.Family or FieldAttributes.FamORAssem)
                {
                    visible.Add($"{name}.{metadata.GetString(field.Name)}");
                }
            }

            foreach (var method in type.GetMethods().Select(metadata.GetMethodDefinition))
            {
                if (IsVisible(method))
                {
                    visible.Add($"{name}.{metadata.GetString(method.Name).Replace('.', '#')}");
                }
            }

            foreach (var property in type.GetProperties().Select(metadata.GetPropertyDefinition))
            {
                var accessors = property.GetAccessors();
                if (IsVisible(metadata, accessors.Getter) || IsVisible(metadata, accessors.Setter))
                {
                    visible.Add($"{name}.{metadata.GetString(property.Name)}");
                }
            }

            foreach (var @event in type.GetEvents().Select(metadata.GetEventDefinition))
            {
                if (IsVisible(metadata, @event.GetAccessors().Adder))
                {
                    visible.Add($"{name}.{metadata.GetString(@event.Name)}");
                }
            }
        }

        return visible;
    }

    /// <summary><c>M:Jint.Engine.SetValue``1(System.String,``0)</c> as <c>Jint.Engine.SetValue</c>.</summary>
    internal static string WithoutSignature(string id)
    {
        var name = id[2..].Split('(')[0];
        var arity = name.IndexOf("``", StringComparison.Ordinal);
        return arity < 0 ? name : name[..arity];
    }

    private static string NameOf(MetadataReader metadata, TypeDefinitionHandle handle)
    {
        var type = metadata.GetTypeDefinition(handle);
        var name = metadata.GetString(type.Name);
        if (type.IsNested)
        {
            return $"{NameOf(metadata, type.GetDeclaringType())}.{name}";
        }

        return type.Namespace.IsNil ? name : $"{metadata.GetString(type.Namespace)}.{name}";
    }

    private static bool IsVisible(MetadataReader metadata, TypeDefinitionHandle handle)
    {
        var type = metadata.GetTypeDefinition(handle);
        return (type.Attributes & TypeAttributes.VisibilityMask) switch
        {
            TypeAttributes.Public => true,
            TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem => IsVisible(metadata, type.GetDeclaringType()),
            _ => false,
        };
    }

    private static bool IsVisible(MetadataReader metadata, MethodDefinitionHandle handle)
        => !handle.IsNil && IsVisible(metadata.GetMethodDefinition(handle));

    private static bool IsVisible(MethodDefinition method)
        => (method.Attributes & MethodAttributes.MemberAccessMask) is MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem;
}
