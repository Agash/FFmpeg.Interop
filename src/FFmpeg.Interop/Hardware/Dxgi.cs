#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FFmpeg.Interop.Native.Direct3D;

namespace FFmpeg.Interop;

// Lists adapters in the order FFmpeg's D3D11VA, D3D12VA and DXVA2 devices number them: they take an
// adapter index into IDXGIFactory's enumeration.
[SupportedOSPlatform("windows6.1")]
internal static partial class Dxgi
{
    private const int ErrorNotFound = unchecked((int)0x887A0002);

    public static List<GpuAdapter> EnumerateAdapters()
    {
        Guid iid = typeof(IDXGIFactory1).GUID;
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(in iid, out nint factory));
        unsafe
        {
            try
            {
                List<GpuAdapter> adapters = [];
                while (Describe(factory, (uint)adapters.Count) is { } adapter)
                {
                    adapters.Add(adapter);
                }

                return adapters;
            }
            finally
            {
                _ = Marshal.Release(factory);
            }
        }
    }

    // One adapter, or null past the last one.

    /// <safety>The value is a live IDXGIFactory1.</safety>
    private static unsafe GpuAdapter? Describe(nint factory, uint index)
    {
        IDXGIAdapter1* adapter;

        // SAFETY: the factory is the live one EnumerateAdapters created, and the adapter is a local.
        int result = unsafe(((IDXGIFactory1*)factory)->EnumAdapters1(index, &adapter));
        if (result == ErrorNotFound)
        {
            return null;
        }

        Marshal.ThrowExceptionForHR(result);
        unsafe
        {
            try
            {
                DXGI_ADAPTER_DESC1 description;

                // SAFETY: the adapter is the one the factory just returned.
                Marshal.ThrowExceptionForHR(adapter->GetDesc1(&description));
                ReadOnlySpan<char> name = MemoryMarshal.Cast<ushort, char>(description.Description);
                int end = name.IndexOf('\0');
                return new GpuAdapter
                {
                    Name = name[..(end < 0 ? name.Length : end)].ToString(),
                    VendorId = (int)description.VendorId,
                    DeviceId = (int)description.DeviceId,
                    Luid =
                        ((long)description.AdapterLuid.HighPart << 32)
                        | description.AdapterLuid.LowPart,
                    DxgiIndex = (int)index,
                    DedicatedVideoMemory = (long)description.DedicatedVideoMemory,
                    IsSoftware =
                        (description.Flags & (uint)DXGI_ADAPTER_FLAG.DXGI_ADAPTER_FLAG_SOFTWARE)
                        != 0,
                };
            }
            finally
            {
                _ = Marshal.Release((nint)adapter);
            }
        }
    }

    /// <safety>DXGI writes only the pointer it returns.</safety>
    [LibraryImport("dxgi")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static safe partial int CreateDXGIFactory1(in Guid riid, out nint factory);
}
