using FFmpeg.Interop.Native;

namespace FFmpeg.Interop;

/// <summary>How a mapped hardware frame will be accessed.</summary>
[Flags]
public enum HardwareMapAccess
{
    /// <summary>The mapping will be read.</summary>
    Read = LibAVUtil.AV_HWFRAME_MAP_READ,

    /// <summary>The mapping will be written.</summary>
    Write = LibAVUtil.AV_HWFRAME_MAP_WRITE,

    /// <summary>The previous contents will be overwritten entirely, so they need not be mapped.</summary>
    Overwrite = LibAVUtil.AV_HWFRAME_MAP_OVERWRITE,

    /// <summary>Fail rather than fall back to a copy.</summary>
    Direct = LibAVUtil.AV_HWFRAME_MAP_DIRECT,
}
