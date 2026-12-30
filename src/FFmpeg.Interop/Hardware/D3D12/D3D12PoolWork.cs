#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FFmpeg.Interop.Native;
using FFmpeg.Interop.Native.Direct3D;

namespace FFmpeg.Interop;

// The GPU work a D3D12 pool does on its own behalf: a queue that orders imports after other queues'
// fences, and a copy queue with one command list for copying textures into the pool's surfaces.
// Created on first use and released with the pool.
[SupportedOSPlatform("windows10.0.10240")]
internal sealed class D3D12PoolWork(nint device) : IDisposable
{
    // SAFETY: the queue, the allocators, the lists and the fence are this object's, and an allocator is reset
    // once the GPU has passed its last submission.
    private readonly Lock _gate = new();
    private readonly AutoResetEvent _copiedEvent = new(initialState: false);
    private nint _orderingQueue;
    private ID3D12CommandQueue* _copyQueue;
    private ID3D12CommandAllocator* _allocator;
    private ID3D12GraphicsCommandList* _list;
    private ID3D12Fence* _copied;
    private ulong _submitted;

    // A queue that only waits and signals, for ordering one queue's work after another's.
    public nint OrderingQueue
    {
        get
        {
            lock (_gate)
            {
                return unsafe(_orderingQueue != 0
                    ? _orderingQueue
                    : _orderingQueue = (nint)
                        D3D12.CreateQueue(
                            device,
                            D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_COMPUTE
                        ));
            }
        }
    }

    // Copies the top-left of a source texture's subresource into a surface of the pool, on the GPU:
    // after the surface's last user is done with it and the source is ready, before the surface's
    // fence reaches its next value.
    /// <safety>
    /// The source and the fence are live objects of the device, the target is a frame of the pool, and the
    /// source has the planes and the size to copy.
    /// </safety>
    public unsafe void Copy(
        nint source,
        int sourceSubresource,
        int sourceArraySize,
        nint readyFence,
        ulong readyValue,
        AVD3D12VAFrame* target,
        int targetArraySize,
        int planes,
        int width,
        int height
    )
    {
        lock (_gate)
        {
            EnsureCopier();

            // One allocator: the previous copy must be finished before it is reset. Copies are short,
            // so this is normally already so.
            FinishCopy();
            unsafe
            {
                Marshal.ThrowExceptionForHR(_allocator->Reset());
                Marshal.ThrowExceptionForHR(_list->Reset(_allocator, null));
                for (int plane = 0; plane < planes; plane++)
                {
                    // Planes past the first (NV12's chroma) are subsampled by two in both directions.
                    uint planeWidth = (uint)(plane == 0 ? width : (width + 1) / 2);
                    uint planeHeight = (uint)(plane == 0 ? height : (height + 1) / 2);
                    D3D12_TEXTURE_COPY_LOCATION from = new()
                    {
                        pResource = (ID3D12Resource*)source,
                        Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
                    };
                    from.Anonymous.SubresourceIndex = (uint)(
                        sourceSubresource + (plane * sourceArraySize)
                    );
                    D3D12_TEXTURE_COPY_LOCATION to = new()
                    {
                        pResource = (ID3D12Resource*)target->texture,
                        Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
                    };
                    to.Anonymous.SubresourceIndex = (uint)(
                        target->subresource_index + (plane * targetArraySize)
                    );
                    D3D12_BOX region = new()
                    {
                        right = planeWidth,
                        bottom = planeHeight,
                        back = 1,
                    };
                    _list->CopyTextureRegion(&to, 0, 0, 0, &from, &region);
                }

                Marshal.ThrowExceptionForHR(_list->Close());

                ID3D12Fence* surfaceFence = (ID3D12Fence*)target->sync_ctx.fence;
                Marshal.ThrowExceptionForHR(
                    _copyQueue->Wait(surfaceFence, target->sync_ctx.fence_value)
                );
                if (readyFence != 0)
                {
                    Marshal.ThrowExceptionForHR(
                        _copyQueue->Wait((ID3D12Fence*)readyFence, readyValue)
                    );
                }

                ID3D12CommandList* list = (ID3D12CommandList*)_list;
                _copyQueue->ExecuteCommandLists(1, &list);
                target->sync_ctx.fence_value++;
                Marshal.ThrowExceptionForHR(
                    _copyQueue->Signal(surfaceFence, target->sync_ctx.fence_value)
                );
                Marshal.ThrowExceptionForHR(_copyQueue->Signal(_copied, ++_submitted));
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_copied is not null)
            {
                FinishCopy();
            }

            ReleaseCopier();
            _copiedEvent.Dispose();
            if (_orderingQueue != 0)
            {
                _ = unsafe(Marshal.Release(_orderingQueue));
                _orderingQueue = 0;
            }
        }
    }

    // Waits until the last submitted copy has run.
    private void FinishCopy()
    {
        unsafe
        {
            if (_copied->GetCompletedValue() >= _submitted)
            {
                return;
            }

            Marshal.ThrowExceptionForHR(
                _copied->SetEventOnCompletion(
                    _submitted,
                    (void*)_copiedEvent.SafeWaitHandle.DangerousGetHandle()
                )
            );
        }

        _ = _copiedEvent.WaitOne();
    }

    private void EnsureCopier()
    {
        if (_copied is not null)
        {
            return;
        }

        const D3D12_COMMAND_LIST_TYPE Copy = D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_COPY;
        ID3D12Device* d3d12 = (ID3D12Device*)device;
        try
        {
            unsafe
            {
                _copyQueue = D3D12.CreateQueue(device, Copy);
                Guid iid = typeof(ID3D12CommandAllocator).GUID;
                void* created;
                Marshal.ThrowExceptionForHR(d3d12->CreateCommandAllocator(Copy, &iid, &created));
                _allocator = (ID3D12CommandAllocator*)created;
                iid = typeof(ID3D12GraphicsCommandList).GUID;
                Marshal.ThrowExceptionForHR(
                    d3d12->CreateCommandList(0, Copy, _allocator, null, &iid, &created)
                );
                _list = (ID3D12GraphicsCommandList*)created;
                Marshal.ThrowExceptionForHR(_list->Close());

                _copied = D3D12.CreateFence(device);
            }
        }
        catch
        {
            ReleaseCopier();
            throw;
        }
    }

    private void ReleaseCopier()
    {
        unsafe
        {
            Release(ref _list);
            Release(ref _allocator);
            Release(ref _copyQueue);
            Release(ref _copied);
        }
    }

    /// <safety>The value is null or a reference this object owns.</safety>
    private static unsafe void Release<T>(ref T* unknown)
        where T : unmanaged
    {
        if (unknown is not null)
        {
            _ = unsafe(Marshal.Release((nint)unknown));
            unknown = null;
        }
    }
}
