using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FFmpeg.Interop.Native.Direct3D;

namespace FFmpeg.Interop.Tests;

// A Direct3D 12 fence: one the test makes, or one a frame carries.
[SupportedOSPlatform("windows10.0.10240")]
internal sealed class D3D12Fence : IDisposable
{
    public D3D12Fence(HardwareDevice device)
    {
        Assert.IsTrue(device.TryGetD3D12(out D3D12Device objects));

        // SAFETY: the hardware device keeps its Direct3D device.
        Handle = unsafe((nint)D3D12.CreateFence(objects.Device));
    }

    public D3D12Fence(D3D12Texture texture)
    {
        Handle = texture.Fence;
        _ = unsafe(Marshal.AddRef(Handle));
    }

    public nint Handle { get; }

    // SAFETY: this object holds a reference to the fence, here and below.
    public ulong Value => unsafe(((ID3D12Fence*)Handle)->GetCompletedValue());

    public void Signal(ulong value) =>
        Marshal.ThrowExceptionForHR(unsafe(((ID3D12Fence*)Handle)->Signal(value)));

    public void WaitFor(ulong value)
    {
        using AutoResetEvent reached = new(initialState: false);
        Marshal.ThrowExceptionForHR(
            unsafe(
                ((ID3D12Fence*)Handle)->SetEventOnCompletion(
                    value,
                    (void*)reached.SafeWaitHandle.DangerousGetHandle()
                )
            )
        );
        Assert.IsTrue(reached.WaitOne(TimeSpan.FromSeconds(10)), $"The fence is at {Value}.");
    }

    public void Dispose()
    {
        unsafe
        {
            _ = Marshal.Release(Handle);
        }
    }
}
