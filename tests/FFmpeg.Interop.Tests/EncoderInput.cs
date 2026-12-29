namespace FFmpeg.Interop.Tests;

/// <summary>How an encoder test feeds the encoder.</summary>
public enum EncoderInput
{
    /// <summary>System-memory frames, the encoder pinned to the GPU by a device on it.</summary>
    SystemMemory,

    /// <summary>Surfaces uploaded into a frame pool on the device.</summary>
    Surfaces,

    /// <summary>
    /// Textures the application produced on the device, wrapped into the encoder's pool without a copy.
    /// </summary>
    WrappedD3D12Textures,

    /// <summary>
    /// Textures the application produced on the device, wrapped into an NVENC or AMF encoder's D3D11 pool
    /// without a copy.
    /// </summary>
    WrappedD3D11Textures,

    /// <summary>
    /// DMA-BUFs another API produced on the GPU (VA-API here), imported into the encoder's pool without
    /// a copy and handed over to it and back.
    /// </summary>
    ImportedDmaBufs,
}
