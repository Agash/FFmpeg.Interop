#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using FFmpeg.Interop.Native;
using Microsoft.Extensions.Logging;
using static FFmpeg.Interop.Native.LibAVUtil;

namespace FFmpeg.Interop;

/// <summary>FFmpeg's log levels (<c>AV_LOG_*</c>).</summary>
public enum FFmpegLogLevel
{
    /// <summary>Log nothing.</summary>
    Quiet = AV_LOG_QUIET,

    /// <summary>The process is about to abort.</summary>
    Panic = AV_LOG_PANIC,

    /// <summary>An unrecoverable error.</summary>
    Fatal = AV_LOG_FATAL,

    /// <summary>An error; the operation failed.</summary>
    Error = AV_LOG_ERROR,

    /// <summary>Something looks wrong and may cause problems.</summary>
    Warning = AV_LOG_WARNING,

    /// <summary>Standard information (FFmpeg's default level).</summary>
    Info = AV_LOG_INFO,

    /// <summary>Detailed information.</summary>
    Verbose = AV_LOG_VERBOSE,

    /// <summary>Information useful to FFmpeg developers.</summary>
    Debug = AV_LOG_DEBUG,

    /// <summary>Extremely verbose debugging.</summary>
    Trace = AV_LOG_TRACE,
}

/// <summary>
/// Routes FFmpeg's log (<c>av_log</c>) to <see cref="ILogger"/>. Messages are logged under a category
/// per FFmpeg component class (<c>FFmpeg.AVCodecContext</c>, <c>FFmpeg.AVFormatContext</c>, ...), with
/// the instance's name (the codec, the container) as the <c>Component</c> property.
/// </summary>
/// <remarks>
/// FFmpeg's log is process-wide, so this is too. <see cref="Level"/> is FFmpeg's own threshold, applied
/// before a message is formatted; the loggers' filters apply after.
/// </remarks>
public static class FFmpegLogging
{
    // SAFETY: the callback is a static function, and what FFmpeg hands it is valid for the call.
    private const int LineCapacity = 1024;

    private static readonly Lock _gate = new();

    // Loggers by the class_name pointer of a context's AVClass, a static string in FFmpeg, so a message
    // below the logger's level costs no string; 0 for messages without a context.
    private static readonly ConcurrentDictionary<nint, ILogger> _loggers = new();
    private static ILoggerFactory? _factory;

    // FFmpeg writes one line in several calls when it builds it piece by piece (stream dumps, progress);
    // the pieces are joined per thread until the newline.
    [ThreadStatic]
    private static StringBuilder? _threadPending;

    [ThreadStatic]
    private static int _threadDemotions;

    // The codec contexts created while their thread was demoted.
    private static readonly ConcurrentDictionary<nint, bool> _demotedContexts = new();

    /// <summary>FFmpeg's log level: messages above it are dropped before they are formatted.</summary>
    public static FFmpegLogLevel Level
    {
        get => (FFmpegLogLevel)av_log_get_level();
        set => av_log_set_level((int)value);
    }

    /// <summary>
    /// Logs FFmpeg's messages from this thread at <see cref="LogLevel.Debug"/> at most, until the
    /// returned scope is disposed on this thread: for a probe whose failures are expected and reported by
    /// the caller, such as opening an encoder to learn whether the hardware has it.
    /// </summary>
    /// <remarks>
    /// It covers what is logged on this thread, and what an encoder or decoder created in the scope logs on any
    /// thread for as long as it lives: a system's encoder reports on a thread of its own. FFmpeg's own decoding
    /// threads are not covered.
    /// </remarks>
    /// <returns>The scope; scopes nest.</returns>
    public static DemotionScope Demote()
    {
        Install();
        _threadDemotions++;
        return new DemotionScope(Environment.CurrentManagedThreadId);
    }

    /// <summary>
    /// Sends FFmpeg's log to loggers from <paramref name="factory"/>, or back to FFmpeg's default (stderr)
    /// when null.
    /// </summary>
    /// <param name="factory">The logger factory, or null.</param>
    public static void UseLoggerFactory(ILoggerFactory? factory)
    {
        lock (_gate)
        {
            _factory = factory;
            _loggers.Clear();
            Install();
        }
    }

    // FFmpeg's own callback, which writes to stderr: where messages go when no factory is set.
    private static nint _default;

    private static bool _installed;

    // Takes FFmpeg's log once, for good: with no factory it still reaches stderr through FFmpeg's own
    // callback, demoted where a scope asks.
    private static void Install()
    {
        lock (_gate)
        {
            if (!_installed)
            {
                _default = FFmpegLibraries.GetExport("avutil", "av_log_default_callback");
                unsafe
                {
                    av_log_set_callback(&Log);
                }

                _installed = true;

                // FFmpeg's and its libraries' threads outlive the runtime when the process exits (a codec
                // thread, a driver's teardown at exit), and a message then would call into managed code that
                // is gone: FFmpeg gets its own callback back first. Likewise when this assembly's load
                // context unloads.
                AppDomain.CurrentDomain.ProcessExit += static (_, _) => Uninstall();
                System
                    .Runtime.Loader.AssemblyLoadContext.GetLoadContext(
                        typeof(FFmpegLogging).Assembly
                    )!
                    .Unloading += static _ => Uninstall();
            }
        }
    }

    private static void Uninstall()
    {
        lock (_gate)
        {
            if (_installed)
            {
                unsafe
                {
                    av_log_set_callback(
                        (delegate* unmanaged[Cdecl]<void*, int, sbyte*, void*, void>)_default
                    );
                }

                _installed = false;
            }
        }
    }

    /// <summary>
    /// Sends FFmpeg's log to loggers from <paramref name="factory"/> until the returned route is disposed,
    /// which sends it back to stderr unless another route or <see cref="UseLoggerFactory"/> has taken
    /// over since: for a container that owns the factory and may be disposed before the process ends.
    /// </summary>
    /// <param name="factory">The logger factory.</param>
    /// <returns>The route.</returns>
    public static IDisposable RouteTo(ILoggerFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        UseLoggerFactory(factory);
        return new Route(factory);
    }

    private sealed class Route(ILoggerFactory factory) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            lock (_gate)
            {
                if (ReferenceEquals(_factory, factory))
                {
                    UseLoggerFactory(null);
                }
            }
        }
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "FFmpeg's C code calls this, and no exception may cross it."
    )]
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Log(void* context, int level, sbyte* format, void* arguments)
    {
        try
        {
            ILoggerFactory? factory = _factory;
            unsafe
            {
                if (factory is null)
                {
                    // Demoted below FFmpeg's default threshold, a probe's expected failure is not printed.
                    int forwarded =
                        IsDemoted((nint)context) && level < AV_LOG_DEBUG ? AV_LOG_DEBUG : level;
                    ((delegate* unmanaged[Cdecl]<void*, int, sbyte*, void*, void>)_default)(
                        context,
                        forwarded,
                        format,
                        arguments
                    );
                    return;
                }

                if (level > av_log_get_level())
                {
                    return;
                }

                AVClass* avClass = context is null ? null : *(AVClass**)context;
                ILogger logger = _loggers.GetOrAdd(
                    avClass is null ? 0 : (nint)avClass->class_name,
                    static (_, state) => state.Factory.CreateLogger(Category(state.Class)),
                    (Factory: factory, Class: (nint)avClass)
                );
                LogLevel logLevel = ToLogLevel(level);
                if (logLevel > LogLevel.Debug && IsDemoted((nint)context))
                {
                    logLevel = LogLevel.Debug;
                }

                if (!logger.IsEnabled(logLevel))
                {
                    return;
                }

                // No FFmpeg prefix ("[h264 @ 0x...]"): the component is a property of its own.
                string? component =
                    avClass is null || avClass->item_name is null
                        ? null
                        : NativeString.Read(avClass->item_name(context));
                byte* line = stackalloc byte[LineCapacity];
                int printPrefix = 0;
                int length = av_log_format_line2(
                    context,
                    level,
                    format,
                    arguments,
                    (sbyte*)line,
                    LineCapacity,
                    &printPrefix
                );
                if (length <= 0)
                {
                    return;
                }

                ReadOnlySpan<byte> text = new(line, Math.Min(length, LineCapacity - 1));
                if (text[^1] != (byte)'\n')
                {
                    (_threadPending ??= new()).Append(Encoding.UTF8.GetString(text));
                    return;
                }

                string message = Encoding.UTF8.GetString(text[..^1]);
                if (_threadPending is { Length: > 0 } pending)
                {
                    message = pending.Append(message).ToString();
                    pending.Clear();
                }

                logger.Log(
                    logLevel,
                    new EventId(level),
                    new LogState(component, message),
                    null,
                    static (state, _) => state.ToString()
                );
            }
        }
        catch (Exception)
        {
            // Deliberately not logged or rethrown: this runs inside FFmpeg's C frames, which an exception
            // must not unwind, and the failure is in the logging path itself, so there is nowhere to report it.
        }
    }

    /// <summary>Notes a new codec context, demoted from here on when its thread is.</summary>
    /// <param name="context">The context.</param>
    internal static void OnCodecContextCreated(nint context)
    {
        if (_threadDemotions > 0)
        {
            _demotedContexts[context] = true;
        }
    }

    /// <summary>Forgets a codec context about to be freed, whose address another may get.</summary>
    /// <param name="context">The context.</param>
    /// <returns>A scope to free it in, where what it still logs is demoted if it was.</returns>
    internal static DemotionScope OnCodecContextFreeing(nint context) =>
        _demotedContexts.TryRemove(context, out _) ? Demote() : default;

    private static bool IsDemoted(nint context) =>
        _threadDemotions > 0
        || (!_demotedContexts.IsEmpty && _demotedContexts.ContainsKey(context));

    // A log context is a struct whose first member is its AVClass: the class names the component type,
    // item_name the instance.
    // The logger category of a context's class: "FFmpeg.<class name>".
    /// <safety>The value is zero, or points at an object whose first field is its AVClass.</safety>
    private static unsafe string Category(nint avClass)
    {
        string? className =
            unsafe(avClass == 0 ? null : NativeString.Read(((AVClass*)avClass)->class_name));
        return className is null ? "FFmpeg" : $"FFmpeg.{className}";
    }

    internal static LogLevel ToLogLevel(int level) =>
        level switch
        {
            <= AV_LOG_FATAL => LogLevel.Critical,
            <= AV_LOG_ERROR => LogLevel.Error,
            <= AV_LOG_WARNING => LogLevel.Warning,
            <= AV_LOG_INFO => LogLevel.Information,
            <= AV_LOG_VERBOSE => LogLevel.Debug,
            _ => LogLevel.Trace,
        };

    /// <summary>The scope of <see cref="Demote"/>.</summary>
    public readonly struct DemotionScope : IDisposable
    {
        private readonly int _thread;

        internal DemotionScope(int thread) => _thread = thread;

        /// <summary>Ends the scope.</summary>
        /// <exception cref="InvalidOperationException">On a thread other than the one that began it.</exception>
        public void Dispose()
        {
            if (_thread == 0)
            {
                return;
            }

            if (_thread != Environment.CurrentManagedThreadId)
            {
                throw new InvalidOperationException(
                    "A demotion scope ends on the thread that began it."
                );
            }

            _threadDemotions--;
        }
    }

    // The structured state: {Component} and {Message}, with the template ILogger providers expect.
    internal sealed class LogState(string? component, string message)
        : IReadOnlyList<KeyValuePair<string, object?>>
    {
        public string Message { get; } = message;

        public int Count => 3;

        public KeyValuePair<string, object?> this[int index] =>
            index switch
            {
                0 => new("Component", component),
                1 => new("Message", Message),
                2 => new("{OriginalFormat}", "{Component}: {Message}"),
                _ => throw new ArgumentOutOfRangeException(nameof(index)),
            };

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
        {
            for (int i = 0; i < Count; i++)
            {
                yield return this[i];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public override string ToString() =>
            component is null ? Message : $"{component}: {Message}";
    }
}
