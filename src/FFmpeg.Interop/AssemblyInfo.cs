using System.Runtime.InteropServices;

// The resolver in FFmpegLibraries finds FFmpeg's libraries; every other one is part of the operating system.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
