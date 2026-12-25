using System.Text;

namespace Jint.Browser.BindingGenerator;

/// <summary>What the generator needs to run.</summary>
public sealed class BindingGeneratorOptions
{
    /// <summary>Path to the checked-in, explicit DOM interface and member contract.</summary>
    public required string ContractPath { get; init; }
}

/// <summary>What one run of the generator produced.</summary>
/// <param name="Files">The generated files, keyed by file name.</param>
/// <param name="Report">The counts, the reflected attributes and the skipped members, as text.</param>
/// <param name="Skipped">Every member left out, with the reason, as "Interface.member — reason".</param>
public sealed record BindingGeneratorResult(
    IReadOnlyDictionary<string, string> Files,
    string Report,
    IReadOnlyList<string> Skipped);

/// <summary>
/// The one entry point, shared by the command line and by the staleness test, which runs it in memory and
/// compares the result byte for byte with what is checked in.
/// </summary>
public static class BindingGenerator
{
    /// <summary>Generates every file, plus the report and the skip list.</summary>
    public static BindingGeneratorResult Run(BindingGeneratorOptions options)
    {
        var model = BindingContract.Load(options.ContractPath).ToModel();
        var files = new Emitter(model).Emit();
        return new BindingGeneratorResult(
            files,
            Report(model),
            [.. model.Skipped.Select(s => s.Interface + "." + s.Member + " — " + s.Reason).Order(StringComparer.Ordinal)]);
    }

    private static string Report(BindingModel model)
    {
        var builder = new StringBuilder();

        builder.Append("Checked-in DOM interface and member contract\n");

        builder.Append("\nGenerated\n");
        builder.Append("  interfaces         ").Append(model.Interfaces.Count).Append('\n');
        builder.Append("  operations         ").Append(model.Interfaces.Sum(i => i.Members.Count(m => m.Kind == MemberKind.Operation))).Append('\n');
        builder.Append("  attributes         ").Append(model.Interfaces.Sum(i => i.Members.Count(m => m.Kind == MemberKind.Attribute))).Append('\n');
        builder.Append("  writable attributes ").Append(model.Interfaces.Sum(i => i.Members.Count(m => m.Kind == MemberKind.Attribute && m.SetterBody is not null))).Append('\n');
        builder.Append("  constants          ").Append(model.Interfaces.Sum(i => i.Constants.Count)).Append('\n');
        builder.Append("  collections        ").Append(model.Interfaces.Count(i => i.Kind is WrapperKind.Collection or WrapperKind.NamedMap)).Append('\n');
        builder.Append("  string enums       ").Append(model.StringEnums.Count).Append('\n');

        builder.Append("\nReflected attributes (").Append(model.Reflected.Count).Append(")\n");
        foreach (var reflected in model.Reflected.OrderBy(r => r.Qualified, StringComparer.Ordinal))
        {
            builder.Append("  ").Append(reflected.Qualified.PadRight(44))
                .Append(reflected.Attribute.PadRight(20)).Append(reflected.Type).Append('\n');
        }

        builder.Append("\nSkipped members (").Append(model.Skipped.Count).Append(")\n");
        foreach (var skip in model.Skipped.OrderBy(s => s.Interface, StringComparer.Ordinal).ThenBy(s => s.Member, StringComparer.Ordinal))
        {
            builder.Append("  ").Append(skip.Interface).Append('.').Append(skip.Member).Append(" — ").Append(skip.Reason).Append('\n');
        }

        return builder.ToString();
    }
}
