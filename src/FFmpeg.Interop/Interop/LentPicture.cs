#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FFmpeg.Interop.Native;

namespace FFmpeg.Interop;

// The owner of a picture lent to FFmpeg, let go once every plane's buffer is free. FFmpeg frees each buffer with
// its last reference, on whichever thread drops that.
internal sealed class LentPicture(IDisposable owner)
{
    // One for the call that lends the planes, so none freed meanwhile lets go of the owner.
    private int _held = 1;
    private IDisposable? _owner = owner;

    /// <summary>A buffer over a plane, which holds the picture until FFmpeg frees it.</summary>
    /// <param name="plane">The plane.</param>
    /// <returns>The buffer.</returns>
    /// <safety>The plane is readable for its length until the owner is disposed.</safety>
    public unsafe AVBufferRef* Lend(LentPlane plane)
    {
        GCHandle<LentPicture> self = unsafe(new(this));
        AVBufferRef* buffer =
            unsafe(
            LibAVUtil.av_buffer_create(
                (byte*)plane.Address,
                (nuint)plane.Length,
                &Freed,
                (void*)GCHandle<LentPicture>.ToIntPtr(self),
                LibAVUtil.AV_BUFFER_FLAG_READONLY
            )
        );
        if (buffer is null)
        {
            self.Dispose();
            FFmpegError.ThrowOutOfMemory("av_buffer_create");
        }

        _ = Interlocked.Increment(ref _held);
        return buffer;
    }

    /// <summary>Ends the call that lent the planes: the buffers alone hold the picture now.</summary>
    public void Lent() => LetGo();

    /// <summary>Leaves the owner to the caller, whose picture could not be lent.</summary>
    public void Refuse() => _owner = null;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Freed(void* opaque, byte* data)
    {
        // SAFETY: the handle Lend made for this buffer, which FFmpeg frees once.
        GCHandle<LentPicture> self = unsafe(GCHandle<LentPicture>.FromIntPtr((nint)opaque));
        LentPicture picture = self.Target;
        self.Dispose();
        picture.LetGo();
    }

    private void LetGo()
    {
        if (Interlocked.Decrement(ref _held) == 0)
        {
            _owner?.Dispose();
        }
    }
}
