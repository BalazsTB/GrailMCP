namespace Library.MCP.Indexing;

/// <summary>Normalizes type names that agents pass to the tools.</summary>
public static class TypeNames
{
    private static readonly Dictionary<string, string> Keywords = new(StringComparer.Ordinal)
    {
        ["bool"] = "System.Boolean",
        ["byte"] = "System.Byte",
        ["sbyte"] = "System.SByte",
        ["char"] = "System.Char",
        ["decimal"] = "System.Decimal",
        ["double"] = "System.Double",
        ["float"] = "System.Single",
        ["int"] = "System.Int32",
        ["uint"] = "System.UInt32",
        ["long"] = "System.Int64",
        ["ulong"] = "System.UInt64",
        ["short"] = "System.Int16",
        ["ushort"] = "System.UInt16",
        ["nint"] = "System.IntPtr",
        ["nuint"] = "System.UIntPtr",
        ["object"] = "System.Object",
        ["string"] = "System.String",
    };

    /// <summary>"global::System.Collections.Generic.List&lt;int&gt;" becomes "System.Collections.Generic.List"; "int?" becomes "System.Int32".</summary>
    public static string Normalize(string typeName)
    {
        var name = typeName.Trim();
        if (name.StartsWith("global::", StringComparison.Ordinal))
            name = name["global::".Length..];

        if (name.IndexOfAny(['<', '`', '[', '+']) >= 0)
        {
            var result = new System.Text.StringBuilder(name.Length);
            var depth = 0;
            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (c == '<') { depth++; continue; }
                if (c == '>') { depth--; continue; }
                if (depth != 0) continue;
                if (c == '[') break;
                if (c == '`')
                {
                    while (i + 1 < name.Length && char.IsDigit(name[i + 1])) i++;
                    continue;
                }
                result.Append(c == '+' ? '.' : c);
            }
            name = result.ToString();
        }

        name = name.TrimEnd('?').Trim();
        return Keywords.TryGetValue(name, out var mapped) ? mapped : name;
    }

    public static string LastSegment(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot < 0 ? name : name[(dot + 1)..];
    }
}
