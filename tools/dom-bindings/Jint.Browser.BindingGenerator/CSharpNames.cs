using System.Text;

namespace Jint.Browser.BindingGenerator;

/// <summary>Writes names and strings as C# source.</summary>
internal static class CSharpNames
{
    /// <summary>A C# string literal, escaped.</summary>
    internal static string Literal(string value)
    {
        var builder = new StringBuilder("\"");
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\r': builder.Append("\\r"); break;
                case '\n': builder.Append("\\n"); break;
                case '\t': builder.Append("\\t"); break;
                default: builder.Append(c); break;
            }
        }

        return builder.Append('"').ToString();
    }

    /// <summary>A C# identifier built from a DOM name, for a generated field or method.</summary>
    internal static string Identifier(string domName)
    {
        var builder = new StringBuilder(domName.Length);
        foreach (var c in domName)
        {
            builder.Append(char.IsLetterOrDigit(c) ? c : '_');
        }

        if (builder.Length == 0 || char.IsDigit(builder[0]))
        {
            builder.Insert(0, '_');
        }

        return builder.ToString();
    }
}
