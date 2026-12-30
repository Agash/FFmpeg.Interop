#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Collections.Immutable;
using FFmpeg.Interop.Native;
using static FFmpeg.Interop.Native.LibAVUtil;

namespace FFmpeg.Interop;

/// <summary>
/// A decoded video picture or block of audio samples (<see cref="AVFrame"/>).
/// </summary>
/// <remarks>
/// <para>
/// A frame is a reusable container: decoders, scalers and resamplers fill one the caller owns, and the
/// same instance is meant to be passed to them again for the next picture, so a steady-state loop
/// allocates nothing. The picture data is reference counted by FFmpeg; <see cref="Reference"/> shares
/// it with another frame without copying.
/// </para>
/// <para>
/// Data exposed as spans and planes is valid until the frame is next filled, reset or disposed. Not
/// thread-safe.
/// </para>
/// </remarks>
public sealed class Frame : IDisposable
{
    private readonly SafeFrameHandle _handle;

    /// <summary>Creates an empty frame.</summary>
    public Frame() => _handle = SafeFrameHandle.Allocate();

    private Frame(SafeFrameHandle handle) => _handle = handle;

    /// <summary>
    /// The native frame. For fields and functions the managed API does not cover; the pointer is owned
    /// by this instance and invalid after <see cref="Dispose"/>.
    /// </summary>
    public AVFrame* NativePointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
            return _handle.Pointer;
        }
    }

    // SAFETY: the pointer is checked above, and this object owns what it points at.
    internal ref AVFrame Native => ref unsafe(*NativePointer);

    /// <summary>The picture width in pixels; 0 for audio.</summary>
    public int Width
    {
        get => Native.width;
        set => Native.width = value;
    }

    /// <summary>The picture height in pixels; 0 for audio.</summary>
    public int Height
    {
        get => Native.height;
        set => Native.height = value;
    }

    /// <summary>The pixel format of a video frame.</summary>
    public PixelFormat PixelFormat
    {
        get => (AVPixelFormat)Native.format;
        set => Native.format = (int)value.Value;
    }

    /// <summary>The sample format of an audio frame.</summary>
    public SampleFormat SampleFormat
    {
        get => (AVSampleFormat)Native.format;
        set => Native.format = (int)value.Value;
    }

    /// <summary>The number of samples per channel in an audio frame.</summary>
    public int SampleCount
    {
        get => Native.nb_samples;
        set => Native.nb_samples = value;
    }

    /// <summary>The sample rate of an audio frame.</summary>
    public int SampleRate
    {
        get => Native.sample_rate;
        set => Native.sample_rate = value;
    }

    /// <summary>The channel layout of an audio frame.</summary>
    public ChannelLayout ChannelLayout
    {
        get => unsafe(ChannelLayout.FromNative(&NativePointer->ch_layout));
        set
        {
            AVFrame* frame = NativePointer;
            unsafe
            {
                av_channel_layout_uninit(&frame->ch_layout);
                frame->ch_layout = value.ToNative();
            }
        }
    }

    /// <summary>The presentation timestamp in <see cref="TimeBase"/> units, or null when unset.</summary>
    public long? PresentationTimestamp
    {
        get => Native.pts == AV_NOPTS_VALUE ? null : Native.pts;
        set => Native.pts = value ?? AV_NOPTS_VALUE;
    }

    /// <summary>The duration in <see cref="TimeBase"/> units, or null when unknown.</summary>
    public long? Duration
    {
        get => Native.duration == 0 ? null : Native.duration;
        set => Native.duration = value ?? 0;
    }

    /// <summary>The time base of <see cref="PresentationTimestamp"/> and <see cref="Duration"/>.</summary>
    public Rational TimeBase
    {
        get => Native.time_base;
        set => Native.time_base = value;
    }

    /// <summary>
    /// The timestamp a decoder worked out for the frame in <see cref="TimeBase"/> units, also where the
    /// packets lack or garble theirs; null when it could not.
    /// </summary>
    public long? BestEffortTimestamp =>
        Native.best_effort_timestamp == AV_NOPTS_VALUE ? null : Native.best_effort_timestamp;

    /// <summary>The pixel aspect ratio, when known.</summary>
    public Rational? SampleAspectRatio
    {
        get => Native.sample_aspect_ratio.num == 0 ? null : Native.sample_aspect_ratio;
        set => Native.sample_aspect_ratio = value ?? new(0, 1);
    }

    /// <summary>Whether the picture is two fields taken one after the other.</summary>
    public bool IsInterlaced
    {
        get => (Native.flags & AV_FRAME_FLAG_INTERLACED) != 0;
        set => SetFlag(AV_FRAME_FLAG_INTERLACED, value);
    }

    /// <summary>Whether the top field of an interlaced picture comes first.</summary>
    public bool IsTopFieldFirst
    {
        get => (Native.flags & AV_FRAME_FLAG_TOP_FIELD_FIRST) != 0;
        set => SetFlag(AV_FRAME_FLAG_TOP_FIELD_FIRST, value);
    }

    /// <summary>Whether the frame is a key frame.</summary>
    public bool IsKeyFrame
    {
        get => (Native.flags & AV_FRAME_FLAG_KEY) != 0;
        set => SetFlag(AV_FRAME_FLAG_KEY, value);
    }

    /// <summary>
    /// The picture type. Decoders report what they decoded; for an encoder, setting
    /// <see cref="PictureType.I"/> on a frame forces it to start a key frame, which is how a receiver's
    /// request for a new key frame (an RTCP PLI or FIR) is answered.
    /// </summary>
    public PictureType PictureType
    {
        get => (PictureType)Native.pict_type;
        set => Native.pict_type = (AVPictureType)value;
    }

    /// <summary>The range of the frame's sample values.</summary>
    public ColorRange ColorRange
    {
        get => (ColorRange)Native.color_range;
        set => Native.color_range = (AVColorRange)value;
    }

    /// <summary>The frame's colour primaries.</summary>
    public ColorPrimaries ColorPrimaries
    {
        get => (ColorPrimaries)Native.color_primaries;
        set => Native.color_primaries = (AVColorPrimaries)value;
    }

    /// <summary>The frame's transfer characteristics.</summary>
    public ColorTransfer ColorTransfer
    {
        get => (ColorTransfer)Native.color_trc;
        set => Native.color_trc = (AVColorTransferCharacteristic)value;
    }

    /// <summary>The matrix from RGB to the frame's luma and chroma.</summary>
    public ColorSpace ColorSpace
    {
        get => (ColorSpace)Native.colorspace;
        set => Native.colorspace = (AVColorSpace)value;
    }

    /// <summary>
    /// Where the frame's chroma samples sit. The <see cref="Scaler"/> converts to it when it is set on the
    /// destination, as it does the other colour properties.
    /// </summary>
    public ChromaLocation ChromaLocation
    {
        get => (ChromaLocation)Native.chroma_location;
        set => Native.chroma_location = (AVChromaLocation)value;
    }

    /// <summary>The frame's tags: what a decoder read from it, or a filter measured (<c>lavfi.*</c>).</summary>
    public ImmutableDictionary<string, string> Metadata =>
        unsafe(NativeMetadata.Read(Native.metadata));

    /// <summary>
    /// The display HDR video was mastered on, when the frame states it. An encoder that writes HDR metadata
    /// takes it from <see cref="VideoEncoderOptions.MasteringDisplay"/> when it is opened.
    /// </summary>
    public MasteringDisplay? MasteringDisplay
    {
        get =>
            FFmpeg.Interop.MasteringDisplay.Read(GetSideData(FrameSideDataType.MasteringDisplay));
        set
        {
            AVFrame* frame = NativePointer;
            unsafe
            {
                SetSideData(FrameSideDataType.MasteringDisplay, []);
                if (value is null)
                {
                    return;
                }

                AVMasteringDisplayMetadata* native = av_mastering_display_metadata_create_side_data(
                    frame
                );
                if (native is null)
                {
                    FFmpegError.ThrowOutOfMemory("av_mastering_display_metadata_create_side_data");
                }

                value.Write(ref *native);
            }
        }
    }

    /// <summary>How bright HDR video gets, when the frame states it.</summary>
    public ContentLight? ContentLight
    {
        get => FFmpeg.Interop.ContentLight.Read(GetSideData(FrameSideDataType.ContentLight));
        set
        {
            AVFrame* frame = NativePointer;
            unsafe
            {
                SetSideData(FrameSideDataType.ContentLight, []);
                if (value is not { } light)
                {
                    return;
                }

                AVContentLightMetadata* native = av_content_light_metadata_create_side_data(frame);
                if (native is null)
                {
                    FFmpegError.ThrowOutOfMemory("av_content_light_metadata_create_side_data");
                }

                light.Write(ref *native);
            }
        }
    }

    /// <summary>
    /// A piece of data that travels with the frame (<see cref="AVFrameSideData"/>), such as closed captions,
    /// a time code or an SEI message.
    /// </summary>
    /// <param name="type">The kind of data.</param>
    /// <returns>The data, valid as long as the frame's own; empty when there is none.</returns>
    public ReadOnlySpan<byte> GetSideData(FrameSideDataType type)
    {
        unsafe
        {
            AVFrameSideData* found = av_frame_get_side_data(
                NativePointer,
                (AVFrameSideDataType)type
            );
            return found is null ? default : new(found->data, checked((int)found->size));
        }
    }

    /// <summary>Attaches a copy of a piece of data to the frame, replacing what it had of the kind.</summary>
    /// <param name="type">The kind of data.</param>
    /// <param name="data">The data, laid out as FFmpeg documents for the kind; empty removes it.</param>
    public void SetSideData(FrameSideDataType type, ReadOnlySpan<byte> data)
    {
        AVFrame* frame = NativePointer;
        unsafe
        {
            av_frame_remove_side_data(frame, (AVFrameSideDataType)type);
            if (data.IsEmpty)
            {
                return;
            }

            AVFrameSideData* added = av_frame_new_side_data(
                frame,
                (AVFrameSideDataType)type,
                (nuint)data.Length
            );
            if (added is null)
            {
                FFmpegError.ThrowOutOfMemory("av_frame_new_side_data");
            }

            data.CopyTo(new Span<byte>(added->data, data.Length));
        }
    }

    /// <summary>Whether the frame holds picture or sample data.</summary>
    public bool HasData => Native.buf.e0 is not null;

    /// <summary>Whether the data can be written in place: this frame holds the only reference to it.</summary>
    public bool IsWritable => unsafe(av_frame_is_writable(NativePointer) != 0);

    /// <summary>Whether the frame's data is in a hardware surface rather than system memory.</summary>
    public bool IsHardwareFrame => Native.hw_frames_ctx is not null;

    /// <summary>Creates a frame with picture buffers, whose contents are undefined until written.</summary>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="format">A system-memory pixel format.</param>
    /// <param name="alignment">The row alignment in bytes, or 0 for the best for this CPU.</param>
    /// <returns>The frame.</returns>
    public static Frame CreateVideo(int width, int height, PixelFormat format, int alignment = 0)
    {
        Frame frame = new();
        try
        {
            frame.AllocateVideo(width, height, format, alignment);
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    /// <summary>Creates a frame with sample buffers, whose contents are undefined until written.</summary>
    /// <param name="sampleCount">The number of samples per channel.</param>
    /// <param name="format">The sample format.</param>
    /// <param name="layout">The channel layout.</param>
    /// <param name="sampleRate">The sample rate.</param>
    /// <returns>The frame.</returns>
    public static Frame CreateAudio(
        int sampleCount,
        SampleFormat format,
        ChannelLayout layout,
        int sampleRate
    )
    {
        Frame frame = new();
        try
        {
            frame.AllocateAudio(sampleCount, format, layout, sampleRate);
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Allocates new picture buffers, releasing any the frame held. Their contents are undefined until
    /// written; <see cref="FillBlack"/> gives them a defined picture.
    /// </summary>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="format">A system-memory pixel format.</param>
    /// <param name="alignment">The row alignment in bytes, or 0 for the best for this CPU.</param>
    public void AllocateVideo(int width, int height, PixelFormat format, int alignment = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (format.IsHardware)
        {
            throw new ArgumentException(
                $"{format} is a hardware format; get hardware frames from a {nameof(HardwareFramePool)}.",
                nameof(format)
            );
        }

        AVFrame* frame = NativePointer;
        unsafe
        {
            av_frame_unref(frame);
            frame->width = width;
            frame->height = height;
            frame->format = (int)format.Value;
            FFmpegError.ThrowIfError(av_frame_get_buffer(frame, alignment));
        }
    }

    /// <summary>
    /// Sets the whole picture to black in the frame's pixel format, made writable first, at the black
    /// level its <see cref="ColorRange"/> gives (16 for limited-range luma, 0 for full range).
    /// </summary>
    /// <exception cref="InvalidOperationException">The frame holds no system-memory picture.</exception>
    public void FillBlack()
    {
        AVFrame* frame = SoftwareVideoFrame();
        MakeWritable();
        nint* lineSizes = stackalloc nint[4];
        unsafe
        {
            for (int plane = 0; plane < 4; plane++)
            {
                lineSizes[plane] = frame->linesize[plane];
            }

            FFmpegError.ThrowIfError(
                av_image_fill_black(
                    (byte**)&frame->data,
                    lineSizes,
                    (AVPixelFormat)frame->format,
                    frame->color_range,
                    frame->width,
                    frame->height
                )
            );
        }
    }

    /// <summary>Allocates new sample buffers, releasing any the frame held.</summary>
    /// <param name="sampleCount">The number of samples per channel.</param>
    /// <param name="format">The sample format.</param>
    /// <param name="layout">The channel layout.</param>
    /// <param name="sampleRate">The sample rate.</param>
    public void AllocateAudio(
        int sampleCount,
        SampleFormat format,
        ChannelLayout layout,
        int sampleRate
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        AVFrame* frame = NativePointer;
        unsafe
        {
            av_frame_unref(frame);
            frame->nb_samples = sampleCount;
            frame->format = (int)format.Value;
            frame->ch_layout = layout.ToNative();
            frame->sample_rate = sampleRate;
            FFmpegError.ThrowIfError(av_frame_get_buffer(frame, 0));
        }
    }

    /// <summary>
    /// Wraps an image in managed memory as a frame without copying it. The memory stays pinned until
    /// FFmpeg releases its last reference to the frame's data, which may be after this frame is
    /// disposed (an encoder can hold frames it is still encoding). The frame is read-only;
    /// <see cref="MakeWritable"/> copies it.
    /// </summary>
    /// <param name="image">The image, laid out as <c>av_image_fill_arrays</c> describes for the alignment.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="format">The pixel format.</param>
    /// <param name="alignment">The row alignment of <paramref name="image"/> in bytes.</param>
    /// <returns>The frame.</returns>
    public static Frame WrapImage(
        ReadOnlyMemory<byte> image,
        int width,
        int height,
        PixelFormat format,
        int alignment = 1
    )
    {
        int size = FFmpegError.ThrowIfError(
            av_image_get_buffer_size(format, width, height, alignment)
        );
        ArgumentOutOfRangeException.ThrowIfLessThan(image.Length, size, nameof(image));

        Frame result = new();
        try
        {
            AVFrame* frame = result._handle.Pointer;
            unsafe
            {
                frame->buf.e0 = ManagedBuffer.Create(image[..size], readOnly: true);
                frame->width = width;
                frame->height = height;
                frame->format = (int)format.Value;
                FFmpegError.ThrowIfError(
                    av_image_fill_arrays(
                        (byte**)&frame->data,
                        (int*)&frame->linesize,
                        frame->buf.e0->data,
                        format,
                        width,
                        height,
                        alignment
                    )
                );
            }

            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Makes this frame a picture in memory the caller lends, without copying it: planes at any stride, in one
    /// block or several, such as a camera driver's buffer. Its previous content is released. The frame is
    /// read-only; <see cref="MakeWritable"/> copies it.
    /// </summary>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="format">The pixel format.</param>
    /// <param name="planes">The format's planes, in order.</param>
    /// <param name="owner">
    /// What keeps the memory. It is disposed when FFmpeg drops its last reference to the picture, on whichever
    /// thread does so, which may be after this frame is disposed: an encoder can hold frames it is still
    /// encoding. It stays the caller's when this throws.
    /// </param>
    /// <remarks>
    /// Encoders and uploads read the picture's own bytes. <see cref="Scaler"/> can read some bytes past a row's end,
    /// so give it lent memory only where those are readable too.
    /// </remarks>
    /// <safety>Each plane is readable for its length until the owner is disposed.</safety>
    public unsafe void WrapPlanes(
        int width,
        int height,
        PixelFormat format,
        ReadOnlySpan<LentPlane> planes,
        IDisposable owner
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(owner);
        if (planes.Length != format.PlaneCount)
        {
            throw new ArgumentException(
                $"{format} has {format.PlaneCount} planes, and {planes.Length} were given.",
                nameof(planes)
            );
        }

        for (int i = 0; i < planes.Length; i++)
        {
            int row = FFmpegError.ThrowIfError(
                unsafe(LibAVUtil.av_image_get_linesize(format, width, i))
            );
            ArgumentOutOfRangeException.ThrowIfLessThan(planes[i].Stride, row, nameof(planes));
            ArgumentOutOfRangeException.ThrowIfLessThan(
                planes[i].Length,
                ((format.PlaneHeight(i, height) - 1L) * planes[i].Stride) + row,
                nameof(planes)
            );
        }

        Reset();
        LentPicture picture = new(owner);
        AVFrame* frame = NativePointer;
        try
        {
            unsafe
            {
                for (int i = 0; i < planes.Length; i++)
                {
                    frame->buf[i] = picture.Lend(planes[i]);
                    frame->data[i] = (byte*)planes[i].Address;
                    frame->linesize[i] = planes[i].Stride;
                }

                frame->width = width;
                frame->height = height;
                frame->format = (int)format.Value;
            }
        }
        catch
        {
            picture.Refuse();
            Reset();
            throw;
        }

        picture.Lent();
    }

    /// <summary>Releases the frame's data and clears its properties, keeping the instance for reuse.</summary>
    public void Reset()
    {
        unsafe
        {
            av_frame_unref(NativePointer);
        }
    }

    /// <summary>Copies the data if it is shared, so it can be written without affecting other references.</summary>
    public void MakeWritable()
    {
        unsafe
        {
            FFmpegError.ThrowIfError(av_frame_make_writable(NativePointer));
        }
    }

    /// <summary>Makes this frame another reference to <paramref name="source"/>'s data, without copying it.</summary>
    /// <param name="source">The frame to share.</param>
    public void Reference(Frame source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(source, this))
        {
            return;
        }

        AVFrame* frame = NativePointer;
        unsafe
        {
            av_frame_unref(frame);
            FFmpegError.ThrowIfError(av_frame_ref(frame, source.NativePointer));
        }
    }

    /// <summary>Moves <paramref name="source"/>'s data and properties into this frame, leaving it empty.</summary>
    /// <param name="source">The frame to take from.</param>
    public void MoveFrom(Frame source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(source, this))
        {
            return;
        }

        AVFrame* frame = NativePointer;
        unsafe
        {
            av_frame_unref(frame);
            av_frame_move_ref(frame, source.NativePointer);
        }
    }

    /// <summary>A new frame referencing the same data, without copying it.</summary>
    /// <returns>The new frame.</returns>
    public Frame Clone() =>
        unsafe(new(SafeFrameHandle.Wrap(av_frame_clone(NativePointer), "av_frame_clone")));

    /// <summary>Copies timestamps, flags and metadata, but not data, from another frame.</summary>
    /// <param name="source">The frame to copy from.</param>
    public void CopyPropertiesFrom(Frame source)
    {
        ArgumentNullException.ThrowIfNull(source);
        FFmpegError.ThrowIfError(unsafe(av_frame_copy_props(NativePointer, source.NativePointer)));
    }

    /// <summary>One plane of a video frame in system memory, read-only.</summary>
    /// <param name="plane">The plane index, from 0 to <see cref="PixelFormat"/>'s plane count - 1.</param>
    /// <returns>A view of the plane, valid until the frame is next filled, reset or disposed.</returns>
    public ReadOnlyImagePlane GetPlane(int plane)
    {
        AVFrame* frame = VideoPlaneFrame(plane);
        return unsafe(new(
            frame->data[plane],
            frame->linesize[plane],
            RowLength(frame, plane),
            PixelFormat.PlaneHeight(plane, frame->height)
        ));
    }

    /// <summary>One plane of a video frame in system memory, made writable first.</summary>
    /// <param name="plane">The plane index.</param>
    /// <returns>A view of the plane, valid until the frame is next filled, reset or disposed.</returns>
    public ImagePlane GetWritablePlane(int plane)
    {
        AVFrame* frame = VideoPlaneFrame(plane);
        MakeWritable();
        return unsafe(new(
            frame->data[plane],
            frame->linesize[plane],
            RowLength(frame, plane),
            PixelFormat.PlaneHeight(plane, frame->height)
        ));
    }

    /// <summary>The size of the picture packed with the given row alignment.</summary>
    /// <param name="alignment">The row alignment in bytes.</param>
    /// <returns>The size in bytes.</returns>
    public int GetImageSize(int alignment = 1) =>
        FFmpegError.ThrowIfError(av_image_get_buffer_size(PixelFormat, Width, Height, alignment));

    /// <summary>Copies the picture into a packed buffer, as <c>av_image_copy_to_buffer</c> lays it out.</summary>
    /// <param name="destination">The buffer, at least <see cref="GetImageSize"/> bytes.</param>
    /// <param name="alignment">The row alignment of the packed layout.</param>
    /// <returns>The number of bytes written.</returns>
    public int CopyImageTo(Span<byte> destination, int alignment = 1)
    {
        AVFrame* frame = SoftwareVideoFrame();
        unsafe
        {
            fixed (byte* target = destination)
            {
                return FFmpegError.ThrowIfError(
                    av_image_copy_to_buffer(
                        target,
                        destination.Length,
                        (byte**)&frame->data,
                        (int*)&frame->linesize,
                        (AVPixelFormat)frame->format,
                        frame->width,
                        frame->height,
                        alignment
                    )
                );
            }
        }
    }

    /// <summary>Fills the picture from a packed buffer, making the frame writable first.</summary>
    /// <param name="source">The packed picture, at least <see cref="GetImageSize"/> bytes.</param>
    /// <param name="alignment">The row alignment of the packed layout.</param>
    public void CopyImageFrom(ReadOnlySpan<byte> source, int alignment = 1)
    {
        AVFrame* frame = SoftwareVideoFrame();
        ArgumentOutOfRangeException.ThrowIfLessThan(
            source.Length,
            GetImageSize(alignment),
            nameof(source)
        );
        MakeWritable();

        byte** planes = stackalloc byte*[4];
        int* strides = stackalloc int[4];
        unsafe
        {
            fixed (byte* packed = source)
            {
                FFmpegError.ThrowIfError(
                    av_image_fill_arrays(
                        planes,
                        strides,
                        packed,
                        (AVPixelFormat)frame->format,
                        frame->width,
                        frame->height,
                        alignment
                    )
                );
                av_image_copy(
                    (byte**)&frame->data,
                    (int*)&frame->linesize,
                    planes,
                    strides,
                    (AVPixelFormat)frame->format,
                    frame->width,
                    frame->height
                );
            }
        }
    }

    /// <summary>The samples of one plane of an audio frame, read-only.</summary>
    /// <typeparam name="T">The sample type, whose size must match the sample format.</typeparam>
    /// <param name="plane">The channel for a planar format; 0 for an interleaved one.</param>
    /// <returns>The samples, valid until the frame is next filled, reset or disposed.</returns>
    public ReadOnlySpan<T> GetSamples<T>(int plane = 0)
        where T : unmanaged => SamplePlane<T>(plane);

    /// <summary>The samples of one plane of an audio frame, made writable first.</summary>
    /// <typeparam name="T">The sample type, whose size must match the sample format.</typeparam>
    /// <param name="plane">The channel for a planar format; 0 for an interleaved one.</param>
    /// <returns>The samples, valid until the frame is next filled, reset or disposed.</returns>
    public Span<T> GetWritableSamples<T>(int plane = 0)
        where T : unmanaged
    {
        _ = SamplePlane<T>(plane);
        MakeWritable();
        return SamplePlane<T>(plane);
    }

    /// <summary>
    /// Copies this frame's picture and properties into <paramref name="destination"/>, which already holds
    /// a picture of the same size and format: on the CPU for system-memory frames, on the GPU for two
    /// Vulkan frames of one device. A GPU copy has finished when this returns, so the source may be
    /// released (a mapped frame unmapped) straight after.
    /// </summary>
    /// <param name="destination">
    /// The target: an allocated system-memory picture, or a surface from a <see cref="HardwareFramePool"/>.
    /// </param>
    /// <exception cref="ArgumentException">The frames differ in size, format or device.</exception>
    /// <exception cref="NotSupportedException">Hardware frames other than Vulkan, or a hardware and a
    /// system-memory frame (use <see cref="HardwareFrameExtensions.TransferTo"/>).</exception>
    public void CopyTo(Frame destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        PixelFormat source = PixelFormat;
        PixelFormat target = destination.PixelFormat;
        unsafe
        {
            if (source.IsHardware || target.IsHardware)
            {
                if (source != PixelFormat.Vulkan || target != PixelFormat.Vulkan)
                {
                    throw new NotSupportedException(
                        $"Copying {source} to {target} is not supported: hardware frames copy between Vulkan "
                            + $"surfaces of one device; {nameof(HardwareFrameExtensions.TransferTo)} moves pictures to and from system memory."
                    );
                }

                VulkanCopy.Copy(this, destination);
            }
            else
            {
                if (Width != destination.Width || Height != destination.Height || source != target)
                {
                    throw new ArgumentException(
                        $"The frames differ ({Width}x{Height} {source}, {destination.Width}x{destination.Height} {target}).",
                        nameof(destination)
                    );
                }

                destination.MakeWritable();
                FFmpegError.ThrowIfError(av_frame_copy(destination.NativePointer, NativePointer));
            }

            FFmpegError.ThrowIfError(av_frame_copy_props(destination.NativePointer, NativePointer));
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _handle.Dispose();

    /// <safety>The frame is valid, and has this plane.</safety>
    private static unsafe int RowLength(AVFrame* frame, int plane) =>
        unsafe(FFmpegError.ThrowIfError(
            av_image_get_linesize((AVPixelFormat)frame->format, frame->width, plane)
        ));

    private AVFrame* SoftwareVideoFrame()
    {
        AVFrame* frame = NativePointer;
        unsafe
        {
            PixelFormat format = (AVPixelFormat)frame->format;
            if (frame->width <= 0 || format == PixelFormat.None)
            {
                throw new InvalidOperationException("The frame is not a video frame.");
            }

            if (format.IsHardware)
            {
                throw new InvalidOperationException(
                    $"The frame is a {format} hardware surface; {nameof(HardwareFrameExtensions.TransferTo)} a system-memory frame to read its pixels."
                );
            }

            if (frame->data[0] is null)
            {
                throw new InvalidOperationException("The frame has no picture data.");
            }
        }

        return frame;
    }

    private AVFrame* VideoPlaneFrame(int plane)
    {
        AVFrame* frame = SoftwareVideoFrame();
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
            (uint)plane,
            (uint)PixelFormat.PlaneCount,
            nameof(plane)
        );
        return frame;
    }

    private Span<T> SamplePlane<T>(int plane)
        where T : unmanaged
    {
        AVFrame* frame = NativePointer;
        unsafe
        {
            SampleFormat format = (AVSampleFormat)frame->format;
            if (
                frame->nb_samples <= 0
                || frame->width != 0
                || format == SampleFormat.None
                || frame->extended_data is null
            )
            {
                throw new InvalidOperationException(
                    "The frame is not an audio frame with samples."
                );
            }

            if (sizeof(T) != format.BytesPerSample)
            {
                throw new ArgumentException(
                    $"{typeof(T).Name} is {sizeof(T)} bytes; {format} samples are {format.BytesPerSample}.",
                    nameof(T)
                );
            }

            int channels = frame->ch_layout.nb_channels;
            int planes = format.IsPlanar ? channels : 1;
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
                (uint)plane,
                (uint)planes,
                nameof(plane)
            );
            int count = format.IsPlanar ? frame->nb_samples : frame->nb_samples * channels;
            return new Span<T>(frame->extended_data[plane], count);
        }
    }

    private void SetFlag(int flag, bool value) =>
        Native.flags = value ? Native.flags | flag : Native.flags & ~flag;
}
