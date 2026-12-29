using FFmpeg.Interop.Native;

namespace FFmpeg.Interop;

/// <summary>The kinds of data that travel with a <see cref="Frame"/>.</summary>
/// <remarks>FFmpeg's headers describe the layout of the types named here.</remarks>
public enum FrameSideDataType
{
    /// <summary>Pan and scan rectangles (<c>AVPanScan</c>).</summary>
    PanScan = AVFrameSideDataType.AV_FRAME_DATA_PANSCAN,

    /// <summary>ATSC A/53 closed captions (CEA-608 and CEA-708).</summary>
    ClosedCaptions = AVFrameSideDataType.AV_FRAME_DATA_A53_CC,

    /// <summary>How the two views of a stereoscopic picture are laid out (<c>AVStereo3D</c>).</summary>
    Stereo3D = AVFrameSideDataType.AV_FRAME_DATA_STEREO3D,

    /// <summary>The matrix encoding of the channels (<c>AVMatrixEncoding</c>).</summary>
    MatrixEncoding = AVFrameSideDataType.AV_FRAME_DATA_MATRIXENCODING,

    /// <summary>How the channels are mixed down (<c>AVDownmixInfo</c>).</summary>
    DownmixInfo = AVFrameSideDataType.AV_FRAME_DATA_DOWNMIX_INFO,

    /// <summary>ReplayGain values (<c>AVReplayGain</c>).</summary>
    ReplayGain = AVFrameSideDataType.AV_FRAME_DATA_REPLAYGAIN,

    /// <summary>The 3x3 matrix that turns or mirrors the picture for display.</summary>
    DisplayMatrix = AVFrameSideDataType.AV_FRAME_DATA_DISPLAYMATRIX,

    /// <summary>The part of the picture that is in use, in one byte (ETSI TS 101 154).</summary>
    ActiveFormatDescription = AVFrameSideDataType.AV_FRAME_DATA_AFD,

    /// <summary>The motion vectors a decoder exports (<c>AVMotionVector</c>).</summary>
    MotionVectors = AVFrameSideDataType.AV_FRAME_DATA_MOTION_VECTORS,

    /// <summary>How many samples to leave out at the start and the end.</summary>
    SkipSamples = AVFrameSideDataType.AV_FRAME_DATA_SKIP_SAMPLES,

    /// <summary>What the audio is for, such as a description for the blind (<c>AVAudioServiceType</c>).</summary>
    AudioServiceType = AVFrameSideDataType.AV_FRAME_DATA_AUDIO_SERVICE_TYPE,

    /// <summary>The display the picture was graded on; <see cref="Frame.MasteringDisplay"/> reads it.</summary>
    MasteringDisplay = AVFrameSideDataType.AV_FRAME_DATA_MASTERING_DISPLAY_METADATA,

    /// <summary>The time code of an MPEG group of pictures, in 25 bits.</summary>
    GopTimecode = AVFrameSideDataType.AV_FRAME_DATA_GOP_TIMECODE,

    /// <summary>How a 360 degree picture is projected (<c>AVSphericalMapping</c>).</summary>
    Spherical = AVFrameSideDataType.AV_FRAME_DATA_SPHERICAL,

    /// <summary>The brightest pixel and picture; <see cref="Frame.ContentLight"/> reads it.</summary>
    ContentLight = AVFrameSideDataType.AV_FRAME_DATA_CONTENT_LIGHT_LEVEL,

    /// <summary>An ICC colour profile.</summary>
    IccProfile = AVFrameSideDataType.AV_FRAME_DATA_ICC_PROFILE,

    /// <summary>SMPTE ST 12-1 time codes: how many, then up to three.</summary>
    SmpteTimecode = AVFrameSideDataType.AV_FRAME_DATA_S12M_TIMECODE,

    /// <summary>HDR10+ metadata (<c>AVDynamicHDRPlus</c>).</summary>
    Hdr10Plus = AVFrameSideDataType.AV_FRAME_DATA_DYNAMIC_HDR_PLUS,

    /// <summary>Areas an encoder gives more or less quality (<c>AVRegionOfInterest</c>).</summary>
    RegionsOfInterest = AVFrameSideDataType.AV_FRAME_DATA_REGIONS_OF_INTEREST,

    /// <summary>The encoding parameters a decoder exports (<c>AVVideoEncParams</c>).</summary>
    VideoEncodingParameters = AVFrameSideDataType.AV_FRAME_DATA_VIDEO_ENC_PARAMS,

    /// <summary>User data of an H.26x SEI message: a UUID of 16 bytes, then the data.</summary>
    UnregisteredUserData = AVFrameSideDataType.AV_FRAME_DATA_SEI_UNREGISTERED,

    /// <summary>The film grain to add to the picture (<c>AVFilmGrainParams</c>).</summary>
    FilmGrain = AVFrameSideDataType.AV_FRAME_DATA_FILM_GRAIN_PARAMS,

    /// <summary>Boxes around what a detector found (<c>AVDetectionBBoxHeader</c>).</summary>
    DetectionBoxes = AVFrameSideDataType.AV_FRAME_DATA_DETECTION_BBOXES,

    /// <summary>A Dolby Vision RPU as it is in the stream.</summary>
    DolbyVisionRpu = AVFrameSideDataType.AV_FRAME_DATA_DOVI_RPU_BUFFER,

    /// <summary>Parsed Dolby Vision metadata (<c>AVDOVIMetadata</c>).</summary>
    DolbyVision = AVFrameSideDataType.AV_FRAME_DATA_DOVI_METADATA,

    /// <summary>HDR Vivid metadata (<c>AVDynamicHDRVivid</c>).</summary>
    HdrVivid = AVFrameSideDataType.AV_FRAME_DATA_DYNAMIC_HDR_VIVID,

    /// <summary>The light of the room the picture is made for (<c>AVAmbientViewingEnvironment</c>).</summary>
    AmbientViewingEnvironment = AVFrameSideDataType.AV_FRAME_DATA_AMBIENT_VIEWING_ENVIRONMENT,

    /// <summary>Which areas changed since the last picture (<c>AVVideoHint</c>).</summary>
    VideoHint = AVFrameSideDataType.AV_FRAME_DATA_VIDEO_HINT,

    /// <summary>An LCEVC enhancement layer.</summary>
    Lcevc = AVFrameSideDataType.AV_FRAME_DATA_LCEVC,

    /// <summary>The view of a multiview stream the picture is of, as a 32-bit number.</summary>
    ViewId = AVFrameSideDataType.AV_FRAME_DATA_VIEW_ID,

    /// <summary>The displays a stereoscopic picture is made for (<c>AV3DReferenceDisplaysInfo</c>).</summary>
    ReferenceDisplays3D = AVFrameSideDataType.AV_FRAME_DATA_3D_REFERENCE_DISPLAYS,

    /// <summary>Exif metadata.</summary>
    Exif = AVFrameSideDataType.AV_FRAME_DATA_EXIF,

    /// <summary>SMPTE ST 2094-50 HDR metadata (<c>AVDynamicHDRSmpte2094App5</c>).</summary>
    Smpte2094App5 = AVFrameSideDataType.AV_FRAME_DATA_DYNAMIC_HDR_SMPTE_2094_APP5,

    /// <summary>The mix gain of immersive audio (<c>AVIAMFParamDefinition</c>).</summary>
    IamfMixGain = AVFrameSideDataType.AV_FRAME_DATA_IAMF_MIX_GAIN_PARAM,

    /// <summary>How immersive audio is demixed (<c>AVIAMFParamDefinition</c>).</summary>
    IamfDemixingInfo = AVFrameSideDataType.AV_FRAME_DATA_IAMF_DEMIXING_INFO_PARAM,

    /// <summary>The reconstruction gain of immersive audio (<c>AVIAMFParamDefinition</c>).</summary>
    IamfReconstructionGain = AVFrameSideDataType.AV_FRAME_DATA_IAMF_RECON_GAIN_INFO_PARAM,

    /// <summary>The colour data of a camera's raw picture (<c>AVRawColorParams</c>).</summary>
    RawColorParameters = AVFrameSideDataType.AV_FRAME_DATA_RAW_COLOR_PARAMS,

    /// <summary>The matrix the channels are mixed down with (<c>AVDownmixMatrix</c>).</summary>
    DownmixMatrix = AVFrameSideDataType.AV_FRAME_DATA_DOWNMIX_MATRIX,

    /// <summary>How a gain map is put on its base picture (<c>AVGainMapParams</c>).</summary>
    GainMapParameters = AVFrameSideDataType.AV_FRAME_DATA_GAIN_MAP_PARAMS,
}
