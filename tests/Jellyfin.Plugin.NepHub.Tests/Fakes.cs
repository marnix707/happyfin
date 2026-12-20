using System.Reflection;
using Jellyfin.Plugin.NepHub.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.NepHub.Tests;

/// <summary>Een commando dat de service naar Jellyfin stuurde.</summary>
public sealed record SentCommand(string Kind, string ControllingSessionId, string TargetSessionId, object Command);

/// <summary>
/// Nep-<see cref="ISessionManager"/> (de echte interface heeft ~45 leden). Alleen wat de
/// service gebruikt is geïmplementeerd; al het andere gooit, zodat het opvalt als de service
/// ineens iets anders aanroept.
/// </summary>
public class SessionManagerFake : DispatchProxy
{
    private readonly object _gate = new();

    public List<SessionInfo> SessionList { get; } = [];
    public List<SentCommand> Sent { get; } = [];
    public bool ThrowOnMessage { get; set; }
    public EventHandler<PlaybackProgressEventArgs>? StartHandlers { get; private set; }
    public EventHandler<PlaybackStopEventArgs>? StoppedHandlers { get; private set; }

    public int Subscribers =>
        (StartHandlers?.GetInvocationList().Length ?? 0) + (StoppedHandlers?.GetInvocationList().Length ?? 0);

    public static (ISessionManager Manager, SessionManagerFake Fake) Create()
    {
        var manager = DispatchProxy.Create<ISessionManager, SessionManagerFake>();
        return (manager, (SessionManagerFake)(object)manager);
    }

    /// <summary>Een sessie komt binnen en begint af te spelen (thread-safe t.o.v. de service).</summary>
    public void Join(SessionInfo session)
    {
        lock (_gate)
        {
            SessionList.Add(session);
        }
    }

    public IReadOnlyList<SentCommand> SentSnapshot()
    {
        lock (_gate)
        {
            return Sent.ToList();
        }
    }

    public void RaisePlaybackStart(SessionInfo session) =>
        StartHandlers?.Invoke(this, new PlaybackProgressEventArgs { Session = session });

    public void RaisePlaybackStopped(SessionInfo session) =>
        StoppedHandlers?.Invoke(this, new PlaybackStopEventArgs { Session = session });

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod!.Name)
        {
            case "get_Sessions":
                lock (_gate)
                {
                    return SessionList.ToList();
                }

            case "SendMessageCommand":
                if (ThrowOnMessage)
                {
                    return Task.FromException(new InvalidOperationException("boem (test)"));
                }

                Record("message", args!);
                return Task.CompletedTask;

            case "SendPlaystateCommand":
                Record("playstate", args!);
                return Task.CompletedTask;

            case "add_PlaybackStart":
                StartHandlers += (EventHandler<PlaybackProgressEventArgs>)args![0]!;
                return null;
            case "remove_PlaybackStart":
                StartHandlers -= (EventHandler<PlaybackProgressEventArgs>)args![0]!;
                return null;
            case "add_PlaybackStopped":
                StoppedHandlers += (EventHandler<PlaybackStopEventArgs>)args![0]!;
                return null;
            case "remove_PlaybackStopped":
                StoppedHandlers -= (EventHandler<PlaybackStopEventArgs>)args![0]!;
                return null;
        }

        throw new NotImplementedException($"ISessionManager.{targetMethod.Name} is niet nagebootst; gebruikt de service iets nieuws?");
    }

    private void Record(string kind, object?[] args)
    {
        lock (_gate)
        {
            Sent.Add(new SentCommand(kind, (string)args[0]!, (string)args[1]!, args[2]!));
        }
    }
}

/// <summary>Nep-controller: "dit is een client die bestuurd kan worden" (zoals een verbonden websocket).</summary>
public class ControllerFake : DispatchProxy
{
    public static ISessionController Create() => DispatchProxy.Create<ISessionController, ControllerFake>();

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
    {
        "get_SupportsMediaControl" => true,
        "get_IsSessionActive" => true,
        _ => throw new NotImplementedException(targetMethod.Name)
    };
}

/// <summary>Logger die alles bewaart, zodat tests op logregels kunnen controleren.</summary>
public sealed class ListLogger<T> : ILogger<T>
{
    private readonly object _gate = new();
    private readonly List<(LogLevel Level, string Message)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Message)> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToList();
            }
        }
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => NullScope.Instance;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_gate)
        {
            _entries.Add((logLevel, formatter(state, exception)));
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}

public static class TestSessions
{
    public static PluginConfiguration ActiveConfig(int limit = 2) => new()
    {
        StreamLimitEnabled = true,
        StreamLimitDryRun = false,
        StreamLimitMaxExternalStreams = limit
    };

    /// <summary>Maakt een echte <see cref="SessionInfo"/> zoals Jellyfin die zou hebben.</summary>
    public static SessionInfo Make(
        ISessionManager manager,
        string id,
        string? ip,
        bool playing = true,
        bool controllable = true)
    {
        var session = new SessionInfo(manager, NullLogger.Instance)
        {
            Id = id,
            UserName = "user-" + id,
            Client = "Jellyfin Web",
            DeviceName = "device-" + id,
            RemoteEndPoint = ip!,
            NowPlayingItem = playing ? new BaseItemDto() : null!,
            Capabilities = new ClientCapabilities { SupportsMediaControl = controllable }
        };

        if (controllable)
        {
            session.AddController(ControllerFake.Create());
        }

        return session;
    }
}
