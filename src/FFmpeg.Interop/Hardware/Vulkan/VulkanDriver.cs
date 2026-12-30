#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using FFmpeg.Interop.Native;

namespace FFmpeg.Interop;

// A device FFmpeg opened, with the entry points called on it and the semaphores made there. It does not
// keep the device alive: whoever makes one holds a reference to the device for as long as it is used.
internal sealed class VulkanDriver
{
    private readonly AVHWDeviceContext* _context;
    private readonly VulkanFunctions _functions;

    /// <safety>The context is a Vulkan device's, and outlives this object.</safety>
    public unsafe VulkanDriver(AVHWDeviceContext* context)
    {
        _context = context;

        // SAFETY: the caller's promise, here and in the members below.
        _functions = unsafe(new((AVVulkanDeviceContext*)context->hwctx));
    }

    public AVHWDeviceContext* Context => _context;

    public ref AVVulkanDeviceContext Native => ref unsafe(*(AVVulkanDeviceContext*)_context->hwctx);

    public ref readonly VulkanFunctions Functions => ref _functions;

    public void* Handle => Native.act_dev;

    public void* Allocator => Native.alloc;

    public ImmutableArray<string> EnabledExtensions()
    {
        ref readonly AVVulkanDeviceContext device = ref Native;
        string[] names = new string[device.nb_enabled_dev_extensions];
        for (int i = 0; i < names.Length; i++)
        {
            // SAFETY: the device lists that many strings.
            names[i] = unsafe(NativeString.Read(device.enabled_dev_extensions[i])) ?? string.Empty;
        }

        return ImmutableCollectionsMarshal.AsImmutableArray(names);
    }

    // A timeline semaphore starting at zero.
    public void* CreateTimeline()
    {
        VkSemaphoreTypeCreateInfo type = new()
        {
            sType = VkStructureType.VK_STRUCTURE_TYPE_SEMAPHORE_TYPE_CREATE_INFO,
            semaphoreType = VkSemaphoreType.VK_SEMAPHORE_TYPE_TIMELINE,
        };

        // SAFETY: the info is on this stack for the length of the call.
        return unsafe(CreateSemaphore(&type));
    }

    // A binary semaphore; an exportable one gives its signal out as a sync file.
    public void* CreateBinary(bool exportable)
    {
        VkExportSemaphoreCreateInfo export = new()
        {
            sType = VkStructureType.VK_STRUCTURE_TYPE_EXPORT_SEMAPHORE_CREATE_INFO,
            handleTypes = (uint)
                VkExternalSemaphoreHandleTypeFlagBits.VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_SYNC_FD_BIT,
        };

        // SAFETY: the info is on this stack for the length of the call.
        return unsafe(CreateSemaphore(exportable ? &export : null));
    }

    // Blocks until a timeline semaphore has reached a value.
    /// <safety>The semaphore is a timeline one of this device.</safety>
    public unsafe VkResult TryWait(void* semaphore, ulong value)
    {
        VkSemaphoreWaitInfo wait = new()
        {
            sType = VkStructureType.VK_STRUCTURE_TYPE_SEMAPHORE_WAIT_INFO,
            semaphoreCount = 1,
            pSemaphores = &semaphore,
            pValues = &value,
        };

        // SAFETY: the caller's promise; the info is on this stack for the length of the call.
        return unsafe(_functions.WaitSemaphores(Handle, &wait, ulong.MaxValue));
    }

    /// <safety>The semaphore is this device's or null, and no queued work uses it.</safety>
    public unsafe void DestroySemaphore(void* semaphore)
    {
        // SAFETY: the caller's promise.
        unsafe
        {
            _functions.DestroySemaphore(Handle, semaphore, Allocator);
        }
    }

    // Makes a semaphore stand for the one behind a descriptor, which it takes over unless it is refused.
    /// <safety>The semaphore is this device's, and no queued work uses it.</safety>
    public unsafe VkResult ImportSemaphore(
        void* semaphore,
        int fileDescriptor,
        VkExternalSemaphoreHandleTypeFlagBits type,
        VkSemaphoreImportFlagBits flags = 0
    )
    {
        VkImportSemaphoreFdInfoKHR import = new()
        {
            sType = VkStructureType.VK_STRUCTURE_TYPE_IMPORT_SEMAPHORE_FD_INFO_KHR,
            semaphore = semaphore,
            flags = (uint)flags,
            handleType = type,
            fd = fileDescriptor,
        };

        // SAFETY: the caller's promise; the info is on this stack for the length of the call.
        return unsafe(_functions.ImportSemaphoreFd(Handle, &import));
    }

    // The queued signal of an exportable semaphore as a sync file the caller closes; -1 when it has been
    // signalled already.
    /// <safety>The semaphore is this device's, exportable, and has a signal queued.</safety>
    public unsafe int ExportSyncFile(void* semaphore)
    {
        VkSemaphoreGetFdInfoKHR info = new()
        {
            sType = VkStructureType.VK_STRUCTURE_TYPE_SEMAPHORE_GET_FD_INFO_KHR,
            semaphore = semaphore,
            handleType =
                VkExternalSemaphoreHandleTypeFlagBits.VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_SYNC_FD_BIT,
        };
        int file;

        // SAFETY: the caller's promise; the info and the result are on this stack.
        VulkanFunctions.Check(
            unsafe(_functions.GetSemaphoreFd(Handle, &info, &file)),
            "vkGetSemaphoreFdKHR"
        );
        return file;
    }

    // A descriptor of its own for a call that takes over the one it is given.
    public static int Duplicate(int fileDescriptor)
    {
        int duplicate = Libc.Duplicate(fileDescriptor);
        return duplicate >= 0
            ? duplicate
            : throw new InvalidOperationException(
                $"Duplicating file descriptor {fileDescriptor} failed: {Marshal.GetLastPInvokeErrorMessage()}."
            );
    }

    /// <safety>What the chain starts with extends VkSemaphoreCreateInfo, or is null.</safety>
    private unsafe void* CreateSemaphore(void* chain)
    {
        VkSemaphoreCreateInfo info = new()
        {
            sType = VkStructureType.VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO,
            pNext = chain,
        };
        void* semaphore;

        // SAFETY: the caller's promise; the info and the result are on this stack.
        VulkanFunctions.Check(
            unsafe(_functions.CreateSemaphore(Handle, &info, Allocator, &semaphore)),
            "vkCreateSemaphore"
        );
        return semaphore;
    }
}
