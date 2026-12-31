#!/usr/bin/env dotnet
// Puts this repository's own FFmpeg build into native/<rid> for the tests: the shared libraries the bindings load, and
// the ffmpeg and ffprobe tools the integration tests check them against.
//
//   dotnet run eng/FetchFFmpeg.cs [-- [<rid>] [--build <folder>]]
//
// The build of the newest successful CI run of main is taken for this machine's runtime, or for the one named. That
// download needs the GitHub CLI, signed in or with GH_TOKEN set. --build takes it from a folder eng/build-ffmpeg.sh
// wrote instead, such as artifacts/native.

#:property PublishAot=false
#:property GenerateDocumentationFile=false

using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

const string Repository = "Agash/FFmpeg.Interop";

string? rid = null;
string? build = null;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--build" when i + 1 < args.Length:
            build = args[++i];
            break;
        // The name becomes a folder that is deleted and written again, so it has to look like a runtime.
        case var name when rid is null && Regex.IsMatch(name, "^[a-z]+(-[a-z0-9]+)+$"):
            rid = name;
            break;
        default:
            Console.Error.WriteLine(
                $"'{args[i]}' is neither a runtime nor --build with its folder."
            );
            return 2;
    }
}

rid ??= RuntimeInformation.RuntimeIdentifier;
var scripts = (string)AppContext.GetData("EntryPointFileDirectoryPath")!;
string native = Path.GetFullPath(Path.Combine(scripts, "..", "native"));
string destination = Path.Combine(native, rid);

if (build is not null)
{
    string source = Path.GetFullPath(Path.Combine(build, rid));
    if (!Directory.Exists(source))
    {
        Console.Error.WriteLine($"There is no FFmpeg build for {rid} in {build}.");
        return 1;
    }

    // The destination is deleted before it is written.
    if (Path.GetRelativePath(source, destination) == ".")
    {
        Console.Error.WriteLine(
            $"{source} is the folder the tests load from. Name a build's folder."
        );
        return 1;
    }

    Clear();
    Copy(new DirectoryInfo(source), destination);
    Console.WriteLine($"FFmpeg for {rid} from {source} in {destination}");
    return 0;
}

ProcessTextOutput newest = await Process.RunAndCaptureTextAsync(
    new ProcessStartInfo(
        "gh",
        [
            "run",
            "list",
            "--repo",
            Repository,
            "--workflow",
            "build.yml",
            "--branch",
            "main",
            "--status",
            "success",
            "--limit",
            "1",
            "--json",
            "databaseId",
            "--jq",
            ".[0].databaseId",
        ]
    )
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    }
);
string run = newest.StandardOutput.Trim();
if (newest.ExitStatus.ExitCode != 0 || !long.TryParse(run, out _))
{
    Console.Error.Write(newest.StandardError);
    Console.Error.WriteLine($"{Repository} has no successful build of main.");
    return 1;
}

string download = Directory.CreateTempSubdirectory($"ffmpeg-{rid}-").FullName;
try
{
    ProcessExitStatus downloaded = await Process.RunAsync(
        new ProcessStartInfo(
            "gh",
            [
                "run",
                "download",
                run,
                "--repo",
                Repository,
                "--name",
                $"ffmpeg-{rid}",
                "--dir",
                download,
            ]
        )
    );
    if (downloaded.ExitCode != 0)
    {
        Console.Error.WriteLine($"Build {run} has no ffmpeg-{rid}.");
        return 1;
    }

    // Unpacked in place: the temporary folder is often on another filesystem, and moving a folder across filesystems
    // fails on the .so symlinks.
    Clear();
    await using FileStream archive = File.OpenRead(Path.Combine(download, $"ffmpeg-{rid}.tar.gz"));
    await using GZipStream unzipped = new(archive, CompressionMode.Decompress);
    await TarFile.ExtractToDirectoryAsync(unzipped, native, overwriteFiles: false);
}
finally
{
    Directory.Delete(download, recursive: true);
}

Console.WriteLine($"FFmpeg for {rid} from build {run} in {destination}");
return 0;

void Clear()
{
    if (Directory.Exists(destination))
    {
        Directory.Delete(destination, recursive: true);
    }

    _ = Directory.CreateDirectory(native);
}

// Links stay links: the libraries have several names, one file.
static void Copy(DirectoryInfo source, string target)
{
    _ = Directory.CreateDirectory(target);
    foreach (FileSystemInfo entry in source.EnumerateFileSystemInfos())
    {
        string path = Path.Combine(target, entry.Name);
        if (entry.LinkTarget is { } link)
        {
            _ = File.CreateSymbolicLink(path, link);
        }
        else if (entry is DirectoryInfo directory)
        {
            Copy(directory, path);
        }
        else
        {
            _ = ((FileInfo)entry).CopyTo(path);
        }
    }
}
