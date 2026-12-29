using FFmpeg.Interop.Native;

namespace FFmpeg.Interop;

/// <summary>The kinds of data that travel with a <see cref="Packet"/> or a <see cref="MediaStream"/>.</summary>
/// <remarks>FFmpeg's headers describe the layout of the types named here.</remarks>
public enum PacketSideDataType
{
    /// <summary>A new palette of 256 colours.</summary>
    Palette = AVPacketSideDataType.AV_PKT_DATA_PALETTE,

    /// <summary>New codec setup data for what follows, in a changed stream.</summary>
    NewExtraData = AVPacketSideDataType.AV_PKT_DATA_NEW_EXTRADATA,

    /// <summary>A changed sample rate or picture size.</summary>
    ParameterChange = AVPacketSideDataType.AV_PKT_DATA_PARAM_CHANGE,

    /// <summary>Where H.263 macroblocks start, for RTP packets (RFC 2190).</summary>
    H263MacroblockInfo = AVPacketSideDataType.AV_PKT_DATA_H263_MB_INFO,

    /// <summary>ReplayGain values (<c>AVReplayGain</c>).</summary>
    ReplayGain = AVPacketSideDataType.AV_PKT_DATA_REPLAYGAIN,

    /// <summary>The 3x3 matrix that turns or mirrors the picture for display.</summary>
    DisplayMatrix = AVPacketSideDataType.AV_PKT_DATA_DISPLAYMATRIX,

    /// <summary>How the two views of a stereoscopic picture are laid out (<c>AVStereo3D</c>).</summary>
    Stereo3D = AVPacketSideDataType.AV_PKT_DATA_STEREO3D,

    /// <summary>What the audio is for, such as a description for the blind (<c>AVAudioServiceType</c>).</summary>
    AudioServiceType = AVPacketSideDataType.AV_PKT_DATA_AUDIO_SERVICE_TYPE,

    /// <summary>The quality and picture type an encoder reports.</summary>
    QualityStatistics = AVPacketSideDataType.AV_PKT_DATA_QUALITY_STATS,

    /// <summary>The index of the stream to use when this one cannot be decoded.</summary>
    FallbackTrack = AVPacketSideDataType.AV_PKT_DATA_FALLBACK_TRACK,

    /// <summary>The coded picture buffer the stream needs (<c>AVCPBProperties</c>).</summary>
    CodedPictureBuffer = AVPacketSideDataType.AV_PKT_DATA_CPB_PROPERTIES,

    /// <summary>How many samples to leave out at the start and the end.</summary>
    SkipSamples = AVPacketSideDataType.AV_PKT_DATA_SKIP_SAMPLES,

    /// <summary>Which channel of a Japanese dual mono broadcast is the main one.</summary>
    JapaneseDualMono = AVPacketSideDataType.AV_PKT_DATA_JP_DUALMONO,

    /// <summary>Pairs of texts that end in a zero byte, keys and values.</summary>
    Strings = AVPacketSideDataType.AV_PKT_DATA_STRINGS_METADATA,

    /// <summary>Where a subtitle event is shown.</summary>
    SubtitlePosition = AVPacketSideDataType.AV_PKT_DATA_SUBTITLE_POSITION,

    /// <summary>A Matroska BlockAdditional: its ID in 8 bytes, then the data.</summary>
    MatroskaBlockAdditional = AVPacketSideDataType.AV_PKT_DATA_MATROSKA_BLOCKADDITIONAL,

    /// <summary>The identifier of a WebVTT cue.</summary>
    WebVttIdentifier = AVPacketSideDataType.AV_PKT_DATA_WEBVTT_IDENTIFIER,

    /// <summary>The settings of a WebVTT cue.</summary>
    WebVttSettings = AVPacketSideDataType.AV_PKT_DATA_WEBVTT_SETTINGS,

    /// <summary>Tags that change in the middle of the stream, as keys and values that end in a zero byte.</summary>
    MetadataUpdate = AVPacketSideDataType.AV_PKT_DATA_METADATA_UPDATE,

    /// <summary>The MPEG-TS stream ID, in one byte.</summary>
    MpegTsStreamId = AVPacketSideDataType.AV_PKT_DATA_MPEGTS_STREAM_ID,

    /// <summary>The display the video was graded on (<c>AVMasteringDisplayMetadata</c>).</summary>
    MasteringDisplay = AVPacketSideDataType.AV_PKT_DATA_MASTERING_DISPLAY_METADATA,

    /// <summary>How a 360 degree video is projected (<c>AVSphericalMapping</c>).</summary>
    Spherical = AVPacketSideDataType.AV_PKT_DATA_SPHERICAL,

    /// <summary>The brightest pixel and picture (<c>AVContentLightMetadata</c>).</summary>
    ContentLight = AVPacketSideDataType.AV_PKT_DATA_CONTENT_LIGHT_LEVEL,

    /// <summary>ATSC A/53 closed captions (CEA-608 and CEA-708).</summary>
    ClosedCaptions = AVPacketSideDataType.AV_PKT_DATA_A53_CC,

    /// <summary>What a decryption system needs to start (<c>AVEncryptionInitInfo</c>).</summary>
    EncryptionInitialization = AVPacketSideDataType.AV_PKT_DATA_ENCRYPTION_INIT_INFO,

    /// <summary>How the packet is encrypted (<c>AVEncryptionInfo</c>).</summary>
    Encryption = AVPacketSideDataType.AV_PKT_DATA_ENCRYPTION_INFO,

    /// <summary>The part of the picture that is in use, in one byte (ETSI TS 101 154).</summary>
    ActiveFormatDescription = AVPacketSideDataType.AV_PKT_DATA_AFD,

    /// <summary>When the producer captured or encoded it (<c>AVProducerReferenceTime</c>).</summary>
    ProducerReferenceTime = AVPacketSideDataType.AV_PKT_DATA_PRFT,

    /// <summary>An ICC colour profile.</summary>
    IccProfile = AVPacketSideDataType.AV_PKT_DATA_ICC_PROFILE,

    /// <summary>The Dolby Vision configuration record (<c>AVDOVIDecoderConfigurationRecord</c>).</summary>
    DolbyVisionConfiguration = AVPacketSideDataType.AV_PKT_DATA_DOVI_CONF,

    /// <summary>SMPTE ST 12-1 time codes: how many, then up to three.</summary>
    SmpteTimecode = AVPacketSideDataType.AV_PKT_DATA_S12M_TIMECODE,

    /// <summary>HDR10+ metadata (<c>AVDynamicHDRPlus</c>).</summary>
    Hdr10Plus = AVPacketSideDataType.AV_PKT_DATA_DYNAMIC_HDR10_PLUS,

    /// <summary>The mix gain of immersive audio (<c>AVIAMFParamDefinition</c>).</summary>
    IamfMixGain = AVPacketSideDataType.AV_PKT_DATA_IAMF_MIX_GAIN_PARAM,

    /// <summary>How immersive audio is demixed (<c>AVIAMFParamDefinition</c>).</summary>
    IamfDemixingInfo = AVPacketSideDataType.AV_PKT_DATA_IAMF_DEMIXING_INFO_PARAM,

    /// <summary>The reconstruction gain of immersive audio (<c>AVIAMFParamDefinition</c>).</summary>
    IamfReconstructionGain = AVPacketSideDataType.AV_PKT_DATA_IAMF_RECON_GAIN_INFO_PARAM,

    /// <summary>The light of the room the picture is made for (<c>AVAmbientViewingEnvironment</c>).</summary>
    AmbientViewingEnvironment = AVPacketSideDataType.AV_PKT_DATA_AMBIENT_VIEWING_ENVIRONMENT,

    /// <summary>How many pixels to cut off, as four 32-bit numbers: top, bottom, left, right.</summary>
    FrameCropping = AVPacketSideDataType.AV_PKT_DATA_FRAME_CROPPING,

    /// <summary>An LCEVC enhancement layer.</summary>
    Lcevc = AVPacketSideDataType.AV_PKT_DATA_LCEVC,

    /// <summary>The displays a stereoscopic picture is made for (<c>AV3DReferenceDisplaysInfo</c>).</summary>
    ReferenceDisplays3D = AVPacketSideDataType.AV_PKT_DATA_3D_REFERENCE_DISPLAYS,

    /// <summary>The last RTCP sender report before the packet (<c>AVRTCPSenderReport</c>).</summary>
    RtcpSenderReport = AVPacketSideDataType.AV_PKT_DATA_RTCP_SR,

    /// <summary>Exif metadata.</summary>
    Exif = AVPacketSideDataType.AV_PKT_DATA_EXIF,

    /// <summary>SMPTE ST 2094-50 HDR metadata (<c>AVDynamicHDRSmpte2094App5</c>).</summary>
    Smpte2094App5 = AVPacketSideDataType.AV_PKT_DATA_DYNAMIC_HDR_SMPTE_2094_APP5,

    /// <summary>The configuration of an HEVC enhancement layer, such as a second view.</summary>
    HevcConfiguration = AVPacketSideDataType.AV_PKT_DATA_HEVC_CONF,

    /// <summary>How a gain map is put on its base picture (<c>AVGainMapParams</c>).</summary>
    GainMapParameters = AVPacketSideDataType.AV_PKT_DATA_GAIN_MAP_PARAMS,
}
