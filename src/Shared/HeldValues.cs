using System.Globalization;
using System.Reflection;

namespace FusionModules;

/// <summary>
/// What one method of the solution's, called by each module with its own arguments, leaves in each
/// module's singleton: the simple values a factory lambda captured or a ready object was given
/// (arcade's <c>AddFairRounds(configuration, "coinflip")</c>: <c>game = coinflip</c>). The startup
/// check and the tool's probe read them alike, so that the two agree on which singletons differ.
/// </summary>
/// <remarks>
/// Compiled into the FusionModules package and into the tool's probe, each as an internal type of
/// its own.
/// </remarks>
internal static class HeldValues
{
    /// <summary>
    /// The simple values an object holds — strings, numbers, enums, booleans —, by field, and those
    /// of the compiler's closures it holds in turn: what a lambda captured, or what a record was
    /// given. Empty when it holds none, or nothing is known to tell it apart.
    /// </summary>
    public static List<(string Name, string Value)> Of(object? value) => Of(value, 0, null);

    /// <summary>
    /// What a factory's closure holds that the factory reads: C# puts every variable a method's lambdas capture into one
    /// closure — arcade's JwtBearerTokenValidator factory held serviceName, which another lambda of the method read, and four
    /// modules' one factory differed by it (round 7, 1.6). All of them where the method's code cannot be read.
    /// </summary>
    public static List<(string Name, string Value)> Of(object? value, System.Reflection.MethodInfo? reader) =>
        Of(value, 0, reader is null ? null : FieldsRead(reader));

    private static readonly Dictionary<short, System.Reflection.Emit.OpCode> OpCodesByValue = typeof(System.Reflection.Emit.OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static).Select(field => (System.Reflection.Emit.OpCode)field.GetValue(null)!)
        .ToDictionary(code => code.Value);

    /// <summary>The fields a method's IL loads (ldfld, ldflda), by module and token; null where its IL is not read.</summary>
    private static HashSet<(Module, int)>? FieldsRead(MethodInfo method)
    {
        byte[]? il;
        try
        {
            il = method.GetMethodBody()?.GetILAsByteArray();
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        if (il is null)
        {
            return null;
        }

        var read = new HashSet<(Module, int)>();
        for (var at = 0; at < il.Length;)
        {
            short value = il[at] == 0xFE && at + 1 < il.Length ? unchecked((short)(0xFE00 | il[at + 1])) : il[at];
            if (!OpCodesByValue.TryGetValue(value, out var code))
            {
                return null;
            }

            at += code.Size;
            var operand = code.OperandType switch
            {
                System.Reflection.Emit.OperandType.InlineNone => 0,
                System.Reflection.Emit.OperandType.ShortInlineBrTarget or System.Reflection.Emit.OperandType.ShortInlineI or System.Reflection.Emit.OperandType.ShortInlineVar => 1,
                System.Reflection.Emit.OperandType.InlineVar => 2,
                System.Reflection.Emit.OperandType.InlineI8 or System.Reflection.Emit.OperandType.InlineR => 8,
                System.Reflection.Emit.OperandType.InlineSwitch when at + 4 <= il.Length => 4 + (4 * BitConverter.ToInt32(il, at)),
                _ => 4,
            };
            if ((code == System.Reflection.Emit.OpCodes.Ldfld || code == System.Reflection.Emit.OpCodes.Ldflda) && at + 4 <= il.Length)
            {
                try
                {
                    if (method.Module.ResolveField(BitConverter.ToInt32(il, at), method.DeclaringType?.GetGenericArguments(), method.GetGenericArguments()) is { } field)
                    {
                        read.Add((field.Module, field.MetadataToken));
                    }
                }
                catch (ArgumentException)
                {
                    return null;
                }
            }

            at += operand;
        }

        return read;
    }

    /// <summary>The values as one line: <c>game = coinflip, checksReskins = False</c>.</summary>
    public static string Describe(IEnumerable<(string Name, string Value)> values) =>
        string.Join(", ", values.Select(value => $"{value.Name} = {value.Value}"));

    /// <summary>The method a lambda is written in, by the compiler's name for it (<c>&lt;AddFairRounds&gt;b__0</c>), or its own name.</summary>
    public static string MethodOf(MethodInfo method) => Unmangled(method.Name);

    private static List<(string Name, string Value)> Of(object? value, int depth, HashSet<(Module, int)>? read)
    {
        var found = new List<(string, string)>();
        if (value is null || depth > 2)
        {
            return found;
        }

        foreach (var field in value.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (read is not null && !read.Contains((field.Module, field.MetadataToken)))
            {
                continue;
            }

            var held = field.GetValue(value);
            if (field.FieldType == typeof(string) || field.FieldType.IsPrimitive || field.FieldType.IsEnum || field.FieldType == typeof(decimal))
            {
                found.Add((Unmangled(field.Name), held is null ? "null" : Convert.ToString(held, CultureInfo.InvariantCulture) ?? ""));
            }
            else if (held is not null && field.FieldType.Name.Contains("<>", StringComparison.Ordinal))
            {
                found.AddRange(Of(held, depth + 1, read));
            }
        }

        return found;
    }

    /// <summary>A compiler's name without its decoration: <c>&lt;Code&gt;k__BackingField</c> is <c>Code</c>.</summary>
    private static string Unmangled(string name) =>
        name.StartsWith('<') && name.IndexOf('>', StringComparison.Ordinal) is > 1 and var end ? name[1..end] : name;
}
