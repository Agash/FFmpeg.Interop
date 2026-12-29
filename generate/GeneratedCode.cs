using System.Text;
using System.Text.RegularExpressions;

// What the generator writes, as this library takes it.
static partial class GeneratedCode
{
    // Functions without a pointer argument that still trust their caller with memory.
    private static readonly Dictionary<string, string> TrustedNumbers = new(StringComparer.Ordinal)
    {
        ["av_image_get_linesize"] =
            "The plane is between 0 and 3: FFmpeg indexes a table of four with it unchecked.",
        ["av_force_cpu_flags"] =
            "The processor has every feature in the flags: FFmpeg runs the code written for them.",
    };

    // The generator writes its layout tests for xUnit or NUnit only; the repository tests with MSTest. The
    // generated tests use a fixed, small vocabulary (Fact, Assert.Equal, Assert.True, static test classes),
    // so the translation is a set of exact substitutions, and anything outside it fails the build.
    // An interface's identifier has no second source to compare it with, so that test is left out.
    public static string XunitToMSTest(string text) =>
        IdentifierTest()
            .Replace(text, string.Empty)
            .Replace("using Xunit;\n", string.Empty, StringComparison.Ordinal)
            .Replace(".UnitTests;", ".Tests;", StringComparison.Ordinal)
            .Replace(
                "public static unsafe partial class",
                "[TestClass]\npublic sealed partial class",
                StringComparison.Ordinal
            )
            .Replace("[Fact]", "[TestMethod]", StringComparison.Ordinal)
            .Replace("public static void", "public void", StringComparison.Ordinal)
            .Replace("Assert.Equal(", "Assert.AreEqual(", StringComparison.Ordinal)
            .Replace("Assert.True(", "Assert.IsTrue(", StringComparison.Ordinal);

    // A COM interface with only the methods the library calls.
    public static string KeepMethods(Pass pass, string type, string text)
    {
        if (!pass.Methods.TryGetValue(type, out string[]? kept))
        {
            return text;
        }

        HashSet<string> missing = [.. kept];
        text = ComMethod()
            .Replace(text, m => missing.Remove(m.Groups["name"].Value) ? m.Value : string.Empty);
        return missing.Count == 0
            ? text.Replace("\n\n}", "\n}", StringComparison.Ordinal)
            : throw new InvalidOperationException(
                $"{type} has no method {string.Join(", ", missing)}."
            );
    }

    // ClangSharp names an anonymous C type after its line in the header, which says nothing here and moves with
    // every release of the header.
    public static string DropAnonymousNames(string text) =>
        AnonymousName().Replace(text, string.Empty);

    // C# 15's memory safety rules want extern methods and the fields of explicit layouts marked, which no
    // ClangSharp release does yet (https://github.com/dotnet/ClangSharp/pull/864). A pointer argument is an
    // obligation of the caller, and so is a number the function trusts; a function that takes other numbers
    // alone has none.
    public static string MarkSafety(string text)
    {
        // An unsafe type has no meaning under these rules: the members carry it.
        text = UnsafeType().Replace(text, "$1partial ");

        // Values meant to be combined say so, and print by name.
        text = FlagEnum().Replace(text, "[Flags]\n$0");
        text = ComCall()
            .Replace(text, static m =>
            {
                string call = m.Groups["call"].Value;
                return "    /// <safety>The object is alive, and every pointer is one the documentation of the method allows.</safety>\n"
                    + $"{m.Groups["attributes"].Value}    public unsafe {m.Groups["signature"].Value}\n    {{\n{m.Groups["local"].Value}"
                    + (
                        m.Groups["return"].Success
                            ? $"        // SAFETY: the caller keeps to the obligation above.\n        return unsafe({call});\n"
                            : $"        // SAFETY: the caller keeps to the obligation above.\n        unsafe\n        {{\n            {call};\n        }}\n"
                    )
                    + "    }\n";
            });
        text = OverlappingField()
            .Replace(
                text,
                "${indent}/// <remarks>Shares its bytes with the other fields, all of them plain numbers and pointers.</remarks>\n"
                    + "${indent}${offset}\n${attributes}${indent}public safe "
            );

        // An array of pointers in a struct is a run of fields, which C# cannot index by itself.
        text = PointerTable()
            .Replace(text, static m =>
                $$"""
                    {{m.Groups["fields"].Value}}
                            public ref {{m.Groups["type"].Value}} this[int index]
                            {
                                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                                get
                                {
                                    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, {{m.Groups[
                        "field"
                    ].Captures.Count}}u);

                                    // SAFETY: the index is one of the fields above, which follow each other.
                                    fixed ({{m.Groups["type"].Value}}* pThis = &e0)
                                    {
                                        return ref unsafe(pThis[index]);
                                    }
                                }
                            }

                    """.Replace(
                    "\r\n",
                    "\n",
                    StringComparison.Ordinal
                )
            );

        StringBuilder marked = new(text.Length);
        List<string> pending = [];
        foreach (string line in text.Split('\n'))
        {
            // The documentation goes before the attributes of the method.
            if (line.StartsWith("    [", StringComparison.Ordinal))
            {
                pending.Add(line);
                continue;
            }

            const string Extern = "    public static extern ";
            string declaration = line;
            if (line.StartsWith(Extern, StringComparison.Ordinal))
            {
                int open = line.IndexOf('(', StringComparison.Ordinal);
                string name = line[(line.LastIndexOf(' ', open) + 1)..open];
                string? obligation = line[open..].Contains("* ", StringComparison.Ordinal)
                    ? "Every pointer is one FFmpeg's documentation of the function allows, and stays valid for the call."
                    : TrustedNumbers.GetValueOrDefault(name);
                _ = marked.Append(
                    $"    /// <safety>{obligation ?? "The function takes no pointer."}</safety>\n"
                );
                declaration =
                    $"    public static {(obligation is null ? "safe" : "unsafe")} extern {line[Extern.Length..]}";
            }

            foreach (string attribute in pending)
            {
                _ = marked.Append(attribute).Append('\n');
            }

            pending.Clear();
            _ = marked.Append(declaration).Append('\n');
        }

        marked.Length--;
        return marked.ToString();
    }

    // An instance method of a COM interface, with its attributes and the empty line after it.
    [GeneratedRegex(
        @"^(?:    \[[^\n]*\n)*    (?:public|internal) [^\n(=]*?(?<name>\w+)\([^\n]*\n    \{\n.*?^    \}\n\n?",
        RegexOptions.Multiline | RegexOptions.Singleline
    )]
    private static partial Regex ComMethod();

    // The same, when its body is one call through the vtable.
    [GeneratedRegex(
        @"^(?<attributes>(?:    \[[^\n]*\n)*)    (?:public|internal) (?<signature>[^\n(=]*?\w+\([^\n]*)\n    \{\n(?<local>        \w+ result;\n)?        (?<return>return )?(?<call>\*?\(\(delegate\* unmanaged[^\n]*);\n    \}\n",
        RegexOptions.Multiline
    )]
    private static partial Regex ComCall();

    [GeneratedRegex(
        @"^(?<indent> +)(?<offset>\[FieldOffset\(\d+\)\])\n(?<attributes>(?:\k<indent>\[[^\n]*\n)*)\k<indent>(?:public|internal) ",
        RegexOptions.Multiline
    )]
    private static partial Regex OverlappingField();

    [GeneratedRegex(
        @"^public enum \w+?(?:FlagBits\w*|Flags|_FLAGS?)(?= |\n)",
        RegexOptions.Multiline
    )]
    private static partial Regex FlagEnum();

    [GeneratedRegex(
        @"^ *\[NativeTypeName\(""__AnonymousRecord_\w+""\)\]\n",
        RegexOptions.Multiline
    )]
    private static partial Regex AnonymousName();

    [GeneratedRegex(@"((?:public|internal|private) (?:static |sealed |readonly )?)unsafe partial ")]
    private static partial Regex UnsafeType();

    [GeneratedRegex(
        @"^(?:using static FFmpeg\.Interop\.Native\.Direct3D\.\w+;\n|    /// <summary>Validates that the <see cref=""Guid"" />[^\n]*\n.*?^    \}\n\n)",
        RegexOptions.Multiline | RegexOptions.Singleline
    )]
    private static partial Regex IdentifierTest();

    [GeneratedRegex(
        @"(?<fields>(?<field>        public [^\n]*? e\d+;\n)+)\n        public ref (?<type>[^\n]*?) this\[int index\]\n        \{\n            \[MethodImpl[^\n]*\n            get\n            \{\n                fixed .*?\n        \}\n",
        RegexOptions.Singleline
    )]
    private static partial Regex PointerTable();
}
