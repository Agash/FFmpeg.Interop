using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

// The native headers the bindings come from, at the versions inputs.json pins.
static class PinnedHeaders
{
    public static async Task<string> FetchAsync(
        string cacheDir,
        string name,
        string url,
        string sha256
    )
    {
        string dir = Path.Combine(cacheDir, name);
        string archive = Path.Combine(cacheDir, $"{name}.tar.gz");
        string marker = Path.Combine(dir, ".sha256");
        if (File.Exists(marker) && (await File.ReadAllTextAsync(marker)).Trim() == sha256)
        {
            return SingleSubdirectory(dir);
        }

        Directory.CreateDirectory(cacheDir);
        using (HttpClient http = new())
        {
            await using Stream body = await http.GetStreamAsync(new Uri(url));
            await using FileStream file = File.Create(archive);
            await body.CopyToAsync(file);
        }

        string actual;
        await using (FileStream hashed = File.OpenRead(archive))
        {
            actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(hashed));
        }

        if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"{name}: {url} hashed to {actual}, inputs.json pins {sha256}."
            );
        }

        Folders.Delete(dir);
        Directory.CreateDirectory(dir);
        await using (FileStream file = File.OpenRead(archive))
        await using (GZipStream gzip = new(file, CompressionMode.Decompress))
        {
            await TarFile.ExtractToDirectoryAsync(gzip, dir, overwriteFiles: true);
        }

        await File.WriteAllTextAsync(marker, sha256);
        File.Delete(archive);
        return SingleSubdirectory(dir);
    }

    // ClangSharp names an anonymous struct after where it is declared (__AnonymousRecord_<file>_L<line>_C<col>),
    // which moves with every release of the header. "anonymous:<root>:<header>:<field>=<Name>" names the
    // anonymous struct that types <field> instead, and its position is read from the header being generated.
    public static string ResolveAnonymousRemap(
        string remap,
        Dictionary<string, string> includeRoots
    )
    {
        const string Prefix = "anonymous:";
        if (!remap.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return remap;
        }

        string[] spec = remap[Prefix.Length..].Split('=');
        string[] parts = spec[0].Split(':');
        (string root, string header, string field) = (parts[0], parts[1], parts[2]);
        string[] lines = File.ReadAllLines(Path.Combine(includeRoots[root], header));
        Regex closing = new(
            $@"^\s*\}}\s*\*?\s*{Regex.Escape(field)}\s*;",
            RegexOptions.CultureInvariant
        );
        int end = Array.FindIndex(lines, line => closing.IsMatch(line));
        if (end < 0)
        {
            throw new InvalidOperationException(
                $"No anonymous struct types the field '{field}' in {header}."
            );
        }

        int depth = 0;
        for (int index = end; index >= 0; index--)
        {
            depth += lines[index].Count(c => c == '}') - lines[index].Count(c => c == '{');
            if (depth == 0)
            {
                int column = lines[index].IndexOf("struct", StringComparison.Ordinal) + 1;
                string file = Path.GetFileNameWithoutExtension(header);
                return $"__AnonymousRecord_{file}_L{index + 1}_C{column}={spec[1]}";
            }
        }

        throw new InvalidOperationException(
            $"The anonymous struct of '{field}' in {header} has no opening brace."
        );
    }

    // FFmpeg's public headers include libavutil/avconfig.h, which configure writes. Its two defines are
    // fixed for every target these bindings serve (little-endian, fast unaligned access), so it is
    // written here rather than pulled from a configured build tree.
    public static string PrepareFFmpegInclude(string sourceRoot, string version)
    {
        File.WriteAllText(
            Path.Combine(sourceRoot, "libavutil", "avconfig.h"),
            $"/* Written by generate/Generate.cs for FFmpeg {version}; matches configure on little-endian targets. */\n"
                + "#ifndef AVUTIL_AVCONFIG_H\n#define AVUTIL_AVCONFIG_H\n#define AV_HAVE_BIGENDIAN 0\n#define AV_HAVE_FAST_UNALIGNED 1\n#endif\n"
        );
        return sourceRoot;
    }

    // va.h includes va_version.h, which meson writes from va_version.h.in using the API version in
    // meson.build. Reproduce that substitution from the pinned sources.
    public static string PrepareLibVaInclude(string sourceRoot)
    {
        string meson = File.ReadAllText(Path.Combine(sourceRoot, "meson.build"));
        string Part(string key) => Regex.Match(meson, $@"{key}\s*=\s*(\d+)").Groups[1].Value;
        string major = Part("va_api_major_version");
        string minor = Part("va_api_minor_version");
        string micro = Part("va_api_micro_version");
        string template = File.ReadAllText(Path.Combine(sourceRoot, "va", "va_version.h.in"));
        string header = template
            .Replace("@VA_API_MAJOR_VERSION@", major, StringComparison.Ordinal)
            .Replace("@VA_API_MINOR_VERSION@", minor, StringComparison.Ordinal)
            .Replace("@VA_API_MICRO_VERSION@", micro, StringComparison.Ordinal)
            .Replace("@VA_API_VERSION@", $"{major}.{minor}.{micro}", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(sourceRoot, "va", "va_version.h"), header);
        return sourceRoot;
    }

    private static string SingleSubdirectory(string dir) =>
        Directory.GetDirectories(dir) is [string only]
            ? only
            : throw new InvalidDataException($"{dir} should hold one extracted root.");
}
