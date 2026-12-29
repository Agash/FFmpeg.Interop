// One run of the generator: the headers it reads and what it makes of them.
sealed record Pass(
    string Name,
    string Library,
    string ClassName,
    Host Host,
    string[] Includes,
    string[] Traverse,
    string[] IncludeRoots,
    string[] Remaps,
    string[] Excludes
)
{
    // Declaration-name allow list (--include); empty means everything traversed.
    public string[] DeclarationFilter { get; init; } = [];

    // Per-declaration namespaces (--with-namespace).
    public string[] Namespaces { get; init; } = [];

    public string Namespace { get; init; } = "FFmpeg.Interop.Native";

    // The methods kept of each COM interface; the others are dropped with the types only they mention. The
    // kept ones call through the slot clang computed for them, so the vtable stays whole.
    public Dictionary<string, string[]> Methods { get; init; } = [];

    // A pass over COM headers, whose interfaces are C++ classes. The library calls them itself, so its
    // bindings are internal.
    public bool IsCom => Methods.Count > 0;

    // The assembly-wide attributes and helper types come from a pass of their own over an empty
    // header: with helper-types on, the generator writes no layout tests for that pass, so a real
    // library pass cannot also carry them.
    public bool EmitsHelpers => Name == "helpers";
}

enum Host
{
    Windows,
    Linux,
    MacOS,
}
