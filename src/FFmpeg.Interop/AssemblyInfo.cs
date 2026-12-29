using System.Runtime.InteropServices;

// FFmpeg's libraries come from the resolver in FFmpegLibraries; every other one is part of the operating system.
[assembly: DefaultDllImportSearchPaths(
    DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32
)]
