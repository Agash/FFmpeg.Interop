#!/usr/bin/env dotnet
// Runs every test this machine can run: the CPU suites CI also runs, and the hardware suites for the GPUs present. No CI
// runner has a GPU, so the hardware paths are covered only by running this on machines that have them.
//
//   dotnet run eng/TestMachine.cs [-- [<configuration>] [--build <folder>]]
//
// A vendor's suite is included when its GPU is present and fails if the device will not open: a skip would read as a
// pass. --build tests a build eng/build-ffmpeg.sh wrote, such as artifacts/native; the newest CI build of main is taken
// otherwise.
//
// The report is artifacts/coverage/<machine>.cobertura.xml. Put it beside the reports GitHub made and merge them with
// eng/MergeCoverage.cs.

#:property PublishAot=false
#:property GenerateDocumentationFile=false

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

string? configuration = null;
string? build = null;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--build" when i + 1 < args.Length:
            build = args[++i];
            break;
        case var name when configuration is null && !name.StartsWith('-'):
            configuration = name;
            break;
        default:
            Console.Error.WriteLine(
                $"'{args[i]}' is neither a configuration nor --build with its folder."
            );
            return 2;
    }
}

configuration ??= "Release";
Directory.SetCurrentDirectory(
    Path.Combine((string)AppContext.GetData("EntryPointFileDirectoryPath")!, "..")
);

SortedSet<string> vendors = await GpuVendorsAsync();
bool intel = vendors.Contains("Intel");
bool amd = vendors.Contains("Amd");
(string Suite, bool Runs)[] suites =
[
    ("RequiresNvidia", OperatingSystem.IsWindows() && vendors.Contains("Nvidia")),
    ("RequiresAmf", OperatingSystem.IsWindows() && amd),
    ("RequiresQsv", intel),
    ("RequiresVaapi", OperatingSystem.IsLinux() && amd),
    ("RequiresVideoToolbox", OperatingSystem.IsMacOS()),
    ("RequiresVulkan", HasVulkanLoader()),
];

Console.WriteLine($"GPUs: {(vendors.Count > 0 ? string.Join(", ", vendors) : "none")}");
foreach ((string suite, bool runs) in suites)
{
    Console.WriteLine($"  {suite, -22} {(runs ? "run" : "not on this machine")}");
}

string[] fetch = build is null ? [] : ["--", "--build", build];
if (await RunAsync(["run", "eng/FetchFFmpeg.cs", .. fetch]) is not 0 and var unfetched)
{
    return unfetched;
}

if (await RunAsync("build", "FFmpeg.Interop.slnx", "-c", configuration) is not 0 and var failed)
{
    return failed;
}

string reports = Path.Combine("artifacts", "coverage", "projects");
if (Directory.Exists(reports))
{
    Directory.Delete(reports, recursive: true);
}

// The generic GPU tests (RequiresGpu without a vendor) run wherever there is any GPU.
string filter = string.Join(
    '&',
    suites
        .Where(static suite => !suite.Runs)
        .Select(static suite => $"TestCategory!={suite.Suite}")
        .Concat(vendors.Count == 0 ? ["TestCategory!=RequiresGpu"] : [])
);
int tested = await RunAsync([
    "test",
    "--solution",
    "FFmpeg.Interop.slnx",
    "--no-build",
    "-c",
    configuration,
    "--results-directory",
    Path.GetFullPath(reports),
    "--coverage",
    "--coverage-settings",
    Path.GetFullPath("coverage.settings.xml"),
    "--coverage-output-format",
    "cobertura",
    .. filter.Length > 0 ? ["--filter", filter] : Array.Empty<string>(),
]);
string machine = Environment.MachineName.ToLowerInvariant();
int merged = await RunAsync(
    "run",
    "eng/MergeCoverage.cs",
    "--",
    reports,
    Path.Combine("artifacts", "coverage", $"{machine}.cobertura.xml")
);
return tested != 0 ? tested : merged;

static async Task<SortedSet<string>> GpuVendorsAsync()
{
    SortedSet<string> vendors = new(StringComparer.Ordinal);
    if (OperatingSystem.IsMacOS())
    {
        _ = vendors.Add("Apple");
        return vendors;
    }

    List<string> ids = [];
    if (OperatingSystem.IsWindows())
    {
        ProcessTextOutput adapters = await Process.RunAndCaptureTextAsync(
            new ProcessStartInfo("pnputil", ["/enum-devices", "/class", "Display", "/connected"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }
        );
        if (adapters.ExitStatus.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"pnputil could not list the display adapters: {adapters.StandardOutput}{adapters.StandardError}"
            );
        }

        // The labels are translated; the hardware identifiers are not.
        ids.AddRange(
            Regex
                .Matches(adapters.StandardOutput, @"PCI\\VEN_([0-9A-F]{4})")
                .Select(static match => match.Groups[1].Value)
        );
    }
    else if (Directory.Exists("/sys/class/drm"))
    {
        foreach (string node in Directory.EnumerateDirectories("/sys/class/drm", "renderD*"))
        {
            string vendor = Path.Combine(node, "device", "vendor");
            if (File.Exists(vendor))
            {
                ids.Add((await File.ReadAllTextAsync(vendor)).Trim().Replace("0x", ""));
            }
        }
    }

    foreach (string id in ids)
    {
        string? vendor = id.ToUpperInvariant() switch
        {
            "10DE" => "Nvidia",
            "1002" or "1022" => "Amd",
            "8086" => "Intel",
            _ => null,
        };
        if (vendor is not null)
        {
            _ = vendors.Add(vendor);
        }
    }

    return vendors;
}

// The Vulkan suite needs a Vulkan loader: Windows and Linux GPU drivers install one, macOS has one only with MoltenVK.
// It is loaded the way the tests load it.
static bool HasVulkanLoader()
{
    string[] names =
        OperatingSystem.IsWindows() ? ["vulkan-1"]
        : OperatingSystem.IsMacOS()
            ?
            [
                "libvulkan.1.dylib",
                "/opt/homebrew/lib/libvulkan.1.dylib",
                "/usr/local/lib/libvulkan.1.dylib",
            ]
        : ["libvulkan.so.1"];
    return names.Any(static name => NativeLibrary.TryLoad(name, out _));
}

static async Task<int> RunAsync(params string[] arguments) =>
    (await Process.RunAsync(new ProcessStartInfo("dotnet", arguments))).ExitCode;
