using System.Text;
using System.Text.RegularExpressions;

static partial class ForwardDeclarations
{
    // A struct a header only forward-declares comes out as an empty partial struct, once for every pass
    // whose headers mention it. Those are opaque handles: one declaration is kept, the full definition
    // when some pass has it, and none of them gets a layout test, because an empty C# struct has size 1
    // and the C type has no size at all. A pass's function class is a partial class each pass adds its
    // own functions to, so it is never a duplicate.
    public static void Deduplicate(
        IReadOnlyList<Pass> passes,
        string outputRoot,
        string testOutputRoot
    )
    {
        string[] passOrder = [.. passes.Select(static p => p.Name)];
        HashSet<string> functionClasses = [.. passes.Select(static p => p.ClassName)];
        var declarations = Directory
            .EnumerateFiles(outputRoot, "*.g.cs", SearchOption.AllDirectories)
            .Select(f =>
                (
                    File: f,
                    Pass: Path.GetFileName(Path.GetDirectoryName(f))!,
                    Type: Path.GetFileName(f)[..^".g.cs".Length]
                )
            )
            .Where(d => d.Pass != "helpers" && !functionClasses.Contains(d.Type))
            .GroupBy(static d => d.Type);

        int removed = 0;
        foreach (var group in declarations)
        {
            var ordered = group
                .OrderBy(d => IsOpaque(d.File) ? 1 : 0)
                .ThenBy(d => Array.IndexOf(passOrder, d.Pass))
                .ToList();
            foreach (var duplicate in ordered.Skip(1))
            {
                File.Delete(duplicate.File);
                DeleteTest(duplicate.Pass, duplicate.Type);
                removed++;
            }
        }

        // Opaque structs also appear nested in the type that points at them (AVCodecContext.AVCodecInternal),
        // so their tests are removed by name from wherever the generator put them.
        HashSet<string> opaque =
        [
            .. Directory
                .EnumerateFiles(outputRoot, "*.g.cs", SearchOption.AllDirectories)
                .SelectMany(static f => OpaqueStruct().Matches(File.ReadAllText(f)))
                .Select(static m => m.Groups[1].Value),
        ];
        int opaqueTests = 0;
        foreach (
            string test in Directory.EnumerateFiles(
                testOutputRoot,
                "*.g.cs",
                SearchOption.AllDirectories
            )
        )
        {
            string text = File.ReadAllText(test);
            string kept = StripOpaque(text);
            if (kept == text)
            {
                continue;
            }

            opaqueTests += TestClass().Matches(text).Count - TestClass().Matches(kept).Count;
            if (kept.Contains(" class ", StringComparison.Ordinal))
            {
                File.WriteAllText(test, kept, new UTF8Encoding(false));
            }
            else
            {
                File.Delete(test);
            }
        }

        Console.WriteLine(
            $"ok    {removed} duplicate forward declarations removed, {opaqueTests} opaque-struct tests dropped"
        );

        // A kept class can hold nested ones, which the outer match has already consumed, so the search
        // continues inside it after its summary line.
        string StripOpaque(string text) =>
            TestClass()
                .Replace(text, m =>
                {
                    if (opaque.Contains(m.Groups["name"].Value))
                    {
                        return string.Empty;
                    }

                    int body = m.Value.IndexOf('\n', StringComparison.Ordinal) + 1;
                    return m.Value[..body] + StripOpaque(m.Value[body..]);
                });

        void DeleteTest(string pass, string type)
        {
            string test = Path.Combine(testOutputRoot, pass, type + "Tests.g.cs");
            if (File.Exists(test))
            {
                File.Delete(test);
            }
        }
    }

    private static bool IsOpaque(string file) =>
        !OpaqueStruct()
            .Replace(File.ReadAllText(file), string.Empty)
            .Contains(" struct ", StringComparison.Ordinal);

    [GeneratedRegex(@"public (?:unsafe )?partial struct (\w+)\s*\{\s*\}")]
    private static partial Regex OpaqueStruct();

    // One generated test class, top-level or nested, from its summary line to the brace that closes it
    // at the same indentation.
    [GeneratedRegex(
        @"^(?<indent>[ ]*)/// <summary>Provides validation of the <see cref=""(?<name>\w+)"" /> struct\.</summary>\r?\n.*?^\k<indent>\}\r?\n\r?\n?",
        RegexOptions.Multiline | RegexOptions.Singleline
    )]
    private static partial Regex TestClass();
}
