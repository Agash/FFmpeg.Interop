#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using FFmpeg.Interop.Native;

namespace FFmpeg.Interop;

// Records and submits small pieces of GPU work (barriers, copies) on one of the queues FFmpeg opened on
// a device, inside FFmpeg's synchronization: each submission waits for the frames' timeline semaphores
// and signals their next values, so FFmpeg's own work on the frames is ordered around it. Command
// buffers are reused once the GPU is done with them, which a timeline semaphore of this object's own
// tracks. Not thread-safe; its owners serialise their calls.
internal sealed class VulkanQueueWork : IDisposable
{
    private readonly VulkanDriver _device;
    private readonly void* _queue;
    private readonly void* _pool;
    private readonly void* _done;
    private readonly Queue<(ulong Value, nint Commands)> _pending = new();
    private readonly Stack<nint> _free = new();
    private ulong _submitted;
    private bool _disposed;

    /// <safety>The context is a Vulkan device's, and outlives this object.</safety>
    public unsafe VulkanQueueWork(AVHWDeviceContext* device)
    {
        // SAFETY: the caller's promise; the infos and results are on this stack.
        unsafe
        {
            _device = new VulkanDriver(device);
            Family = TransferFamily(in _device.Native);

            // Queues FFmpeg created internally synchronized are only found with the flags they were created
            // with.
            VkDeviceQueueInfo2 queueInfo = new()
            {
                sType = VkStructureType.VK_STRUCTURE_TYPE_DEVICE_QUEUE_INFO_2,
                flags = _device.Native.queue_flags,
                queueFamilyIndex = Family,
                queueIndex = 0,
            };
            void* queue;
            Vk.GetDeviceQueue2(_device.Handle, &queueInfo, &queue);
            _queue = queue;

            VkCommandPoolCreateInfo poolInfo = new()
            {
                sType = VkStructureType.VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO,
                flags = (uint)(
                    VkCommandPoolCreateFlagBits.VK_COMMAND_POOL_CREATE_TRANSIENT_BIT
                    | VkCommandPoolCreateFlagBits.VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT
                ),
                queueFamilyIndex = Family,
            };
            void* pool;
            VulkanFunctions.Check(
                Vk.CreateCommandPool(_device.Handle, &poolInfo, _device.Allocator, &pool),
                "vkCreateCommandPool"
            );
            _pool = pool;
            try
            {
                _done = _device.CreateTimeline();
            }
            catch
            {
                Vk.DestroyCommandPool(_device.Handle, _pool, _device.Allocator);
                throw;
            }
        }
    }

    // The queue family the work runs on.
    public uint Family { get; }

    public VulkanDriver Device => _device;

    private ref readonly VulkanFunctions Vk => ref _device.Functions;

    // A command buffer to record into, begun for one submission.
    public void* Begin()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Reclaim();
        void* commands;
        unsafe
        {
            if (_free.TryPop(out nint reused))
            {
                commands = (void*)reused;
                VulkanFunctions.Check(Vk.ResetCommandBuffer(commands, 0), "vkResetCommandBuffer");
            }
            else
            {
                VkCommandBufferAllocateInfo allocate = new()
                {
                    sType = VkStructureType.VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO,
                    commandPool = _pool,
                    level = VkCommandBufferLevel.VK_COMMAND_BUFFER_LEVEL_PRIMARY,
                    commandBufferCount = 1,
                };
                VulkanFunctions.Check(
                    Vk.AllocateCommandBuffers(_device.Handle, &allocate, &commands),
                    "vkAllocateCommandBuffers"
                );
            }

            VkCommandBufferBeginInfo begin = new()
            {
                sType = VkStructureType.VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
                flags = (uint)
                    VkCommandBufferUsageFlagBits.VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
            };
            VulkanFunctions.Check(Vk.BeginCommandBuffer(commands, &begin), "vkBeginCommandBuffer");
        }

        return commands;
    }

    // Records image barriers into a begun command buffer, between everything before and the given stages
    // after.
    /// <safety>The command buffer is the one Begin returned, not submitted yet, and the images are live.</safety>
    public unsafe void Barriers(
        void* commands,
        ReadOnlySpan<VkImageMemoryBarrier> barriers,
        VkPipelineStageFlagBits stages
    )
    {
        unsafe
        {
            fixed (VkImageMemoryBarrier* barrier = barriers)
            {
                Vk.CmdPipelineBarrier(
                    commands,
                    (uint)VkPipelineStageFlagBits.VK_PIPELINE_STAGE_ALL_COMMANDS_BIT,
                    (uint)stages,
                    0,
                    0,
                    null,
                    0,
                    null,
                    (uint)barriers.Length,
                    barrier
                );
            }
        }
    }

    // Ends and submits a command buffer after the frames' pending work and any other semaphores (a
    // binary one's value is ignored), signalling each image's next timeline value and, when given, a
    // binary semaphore; returns the value of this object's timeline the work completes at.
    /// <safety>
    /// The command buffer is the one Begin returned; the frames are locked by the caller, and the semaphores
    /// stay alive until the submission has run.
    /// </safety>
    public unsafe ulong Submit(
        void* commands,
        ReadOnlySpan<nint> frames,
        ReadOnlySpan<(nint Semaphore, ulong Value)> after = default,
        void* signal = null
    )
    {
        unsafe
        {
            VulkanFunctions.Check(Vk.EndCommandBuffer(commands), "vkEndCommandBuffer");
            int images = 0;
            foreach (nint frame in frames)
            {
                images += VulkanImages.Count(in *(AVVkFrame*)frame);
            }

            int waited = images + after.Length;
            int signalCount = images + 1 + (signal is null ? 0 : 1);
            int count = Math.Max(waited, signalCount);
            void** semaphores = stackalloc void*[count];
            ulong* waits = stackalloc ulong[count];
            ulong* signals = stackalloc ulong[count];
            uint* stages = stackalloc uint[count];
            int n = 0;
            foreach (nint frame in frames)
            {
                AVVkFrame* vkf = (AVVkFrame*)frame;
                for (int i = 0; i < VulkanImages.Count(in *vkf); i++, n++)
                {
                    semaphores[n] = vkf->sem[i];
                    waits[n] = vkf->sem_value[i];
                    signals[n] = ++vkf->sem_value[i];
                    stages[n] = (uint)VkPipelineStageFlagBits.VK_PIPELINE_STAGE_ALL_COMMANDS_BIT;
                }
            }

            // The other points are waited on only; their entries in the signal list are skipped below.
            foreach ((nint semaphore, ulong value) in after)
            {
                semaphores[n] = (void*)semaphore;
                waits[n] = value;
                stages[n] = (uint)VkPipelineStageFlagBits.VK_PIPELINE_STAGE_ALL_COMMANDS_BIT;
                n++;
            }

            ulong done = ++_submitted;
            void** signalled = stackalloc void*[signalCount];
            for (int i = 0; i < images; i++)
            {
                signalled[i] = semaphores[i];
            }

            signalled[images] = _done;
            signals[images] = done;
            if (signal is not null)
            {
                signalled[images + 1] = signal;
                signals[images + 1] = 0;
            }

            // The work's own timeline is only signalled, so the wait list leaves it out.
            VkTimelineSemaphoreSubmitInfo timeline = new()
            {
                sType = VkStructureType.VK_STRUCTURE_TYPE_TIMELINE_SEMAPHORE_SUBMIT_INFO,
                waitSemaphoreValueCount = (uint)waited,
                pWaitSemaphoreValues = waits,
                signalSemaphoreValueCount = (uint)signalCount,
                pSignalSemaphoreValues = signals,
            };
            VkSubmitInfo submit = new()
            {
                sType = VkStructureType.VK_STRUCTURE_TYPE_SUBMIT_INFO,
                pNext = &timeline,
                waitSemaphoreCount = (uint)waited,
                pWaitSemaphores = semaphores,
                pWaitDstStageMask = stages,
                commandBufferCount = 1,
                pCommandBuffers = &commands,
                signalSemaphoreCount = (uint)signalCount,
                pSignalSemaphores = signalled,
            };

            // FFmpeg 9 still locks every queue around its own submissions, so this does too.
#pragma warning disable CS0612 // Deprecated for VK_KHR_internally_synchronized_queues, which FFmpeg 9 itself still pairs with these locks.
            _device.Native.lock_queue(_device.Context, Family, 0);
            try
            {
                VulkanFunctions.Check(Vk.QueueSubmit(_queue, 1, &submit, null), "vkQueueSubmit");
            }
            finally
            {
                _device.Native.unlock_queue(_device.Context, Family, 0);
            }
#pragma warning restore CS0612

            _pending.Enqueue((done, (nint)commands));
            return done;
        }
    }

    // The value of this object's timeline the GPU has reached.
    public ulong Completed
    {
        get
        {
            ulong value;
            unsafe
            {
                VulkanFunctions.Check(
                    Vk.GetSemaphoreCounterValue(_device.Handle, _done, &value),
                    "vkGetSemaphoreCounterValue"
                );
            }

            return value;
        }
    }

    // Blocks until the work that completes at a value of this object's timeline has run.
    public void Wait(ulong value) =>
        // SAFETY: the semaphore is this object's timeline.
        VulkanFunctions.Check(unsafe(_device.TryWait(_done, value)), "vkWaitSemaphores");

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Wait(_submitted);
        unsafe
        {
            Vk.DestroyCommandPool(_device.Handle, _pool, _device.Allocator);
            _device.DestroySemaphore(_done);
        }
    }

    private void Reclaim()
    {
        if (_pending.Count == 0)
        {
            return;
        }

        ulong completed = Completed;
        while (
            _pending.TryPeek(out (ulong Value, nint Commands) oldest) && oldest.Value <= completed
        )
        {
            _ = _pending.Dequeue();
            _free.Push(oldest.Commands);
        }
    }

    // The first queue family FFmpeg opened that can transfer; graphics and compute queues always can.
    private static uint TransferFamily(ref readonly AVVulkanDeviceContext device)
    {
        const VkQueueFlagBits transfer =
            VkQueueFlagBits.VK_QUEUE_TRANSFER_BIT
            | VkQueueFlagBits.VK_QUEUE_COMPUTE_BIT
            | VkQueueFlagBits.VK_QUEUE_GRAPHICS_BIT;
        for (int i = 0; i < device.nb_qf; i++)
        {
            ref readonly AVVulkanDeviceQueueFamily queues = ref device.qf[i];
            if (queues.num > 0 && (queues.flags & transfer) != 0)
            {
                return (uint)queues.idx;
            }
        }

        throw new NotSupportedException("The Vulkan device has no queue that can copy images.");
    }
}
