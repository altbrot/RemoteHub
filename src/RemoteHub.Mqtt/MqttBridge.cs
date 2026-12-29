using System.Globalization;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Adapter;
using MQTTnet.Protocol;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Mqtt;
using RemoteHub.Core.Remotes;
using RemoteHub.Core.Scenes;

namespace RemoteHub.Mqtt;

/// <summary>
/// Verbindung zum MQTT-Broker: meldet Zustände, aktive Szene und Ereignisse der Fernbedienungen und führt Befehle aus.
/// Mit Home Assistant zusätzlich die Discovery.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Alles läuft über eine Warteschlange durch eine Schleife; Ereignisse aus Geräten, Szenen und Fernbedienungen
/// werden kurz gesammelt (<see cref="Coalesce"/>). Retained wird nur gesendet, was sich geändert hat.</item>
/// <item>Verbindung verloren oder nicht möglich: neu verbinden nach 1, 2, 5, 10, 30 s. Nach dem Verbinden geht alles
/// einmal raus. Neue Einstellungen trennen sauber (Status „offline“) und verbinden neu.</item>
/// <item>Befehle werden gestartet, ohne auf das Ergebnis zu warten; die Reihenfolge pro Gerät hält die Warteschlange
/// von <see cref="ManagedDevice"/>. Fehler gehen ins Log und nach <c>&lt;präfix&gt;/error</c>.</item>
/// <item>Retained-Nachrichten, die beim Abonnieren kommen, räumen auf: Zustände und Discovery gelöschter Geräte
/// werden geleert. Retained gespeicherte Befehle führt der Hub nicht aus.</item>
/// </list>
/// </remarks>
public sealed class MqttBridge(
    MqttSettingsService settings,
    DeviceManager devices,
    DriverRegistry drivers,
    SceneService scenes,
    SceneRunner runner,
    IServiceProvider services,
    ILogger<MqttBridge> logger) : BackgroundService, IRemoteEventPublisher
{
    // Erst bei Bedarf: RemoteService braucht über den ButtonDispatcher diese Klasse (Ereignisse der Tasten)
    private RemoteService Remotes => field ??= services.GetRequiredService<RemoteService>();

    private static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Coalesce = TimeSpan.FromMilliseconds(50);
    private const int MaxPayloadLength = 1000;
    private const string Online = "online";
    private const string Offline = "offline";

    public static string Version { get; } = ReadVersion();

    private readonly Channel<Work> _work = Channel.CreateUnbounded<Work>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _statusLock = new();
    private MqttStatus _status = MqttStatus.Disabled;
    private volatile Session? _session;
    private int _sessionCounter;

    public MqttStatus Status
    {
        get
        {
            lock (_statusLock)
            {
                return _status;
            }
        }
    }

    /// <summary>Verbindungszustand geändert. Kann aus einem beliebigen Thread kommen.</summary>
    public event Action<MqttStatus>? StatusChanged;

    public void Publish(RemoteEvent remoteEvent)
    {
        var session = _session ?? throw new InvalidOperationException(Status.State == MqttConnectionState.Disabled
            ? "MQTT ist ausgeschaltet"
            : "MQTT ist nicht verbunden");
        _work.Writer.TryWrite(new Work.Event(session.Number, remoteEvent));
    }

    /// <summary>FHEM-Befehle für die aktuellen Geräte, Szenen und Fernbedienungen (auch bei ausgeschaltetem MQTT).</summary>
    public async Task<string> CreateFhemConfigAsync(CancellationToken ct)
    {
        var stored = await settings.GetAsync(ct);
        var hub = await SnapshotAsync(await settings.GetHubIdAsync(ct), ct);
        return FhemConfig.Generate(new MqttTopics(stored.Settings.Prefix), hub);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        settings.Changed += OnSettingsChanged;
        devices.DeviceChanged += OnDeviceChanged;
        runner.StatusChanged += OnSceneStatus;
        scenes.ScenesChanged += OnScenesChanged;
        Remotes.RemotesChanged += OnRemotesChanged;
        try
        {
            await RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            settings.Changed -= OnSettingsChanged;
            devices.DeviceChanged -= OnDeviceChanged;
            runner.StatusChanged -= OnSceneStatus;
            scenes.ScenesChanged -= OnScenesChanged;
            Remotes.RemotesChanged -= OnRemotesChanged;
        }
    }

    private void OnSettingsChanged() => _work.Writer.TryWrite(Work.Reconfigure.Instance);

    private void OnDeviceChanged(int id) => _work.Writer.TryWrite(new Work.DeviceChanged(id));

    private void OnSceneStatus(SceneStatus status) => _work.Writer.TryWrite(Work.SceneStatusChanged.Instance);

    private void OnScenesChanged() => _work.Writer.TryWrite(Work.ScenesChanged.Instance);

    private void OnRemotesChanged() => _work.Writer.TryWrite(Work.RemotesChanged.Instance);

    private async Task RunAsync(CancellationToken ct)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            StoredMqtt stored;
            try
            {
                stored = await settings.GetAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Ein Fehler hier würde den ganzen Hub beenden (BackgroundService)
                logger.LogError(ex, "MQTT: Einstellungen konnten nicht gelesen werden");
                await WaitForReconfigureAsync(TimeSpan.FromSeconds(30), ct);
                continue;
            }
            var options = stored.Settings;
            if (!options.Enabled || options.Host.Length == 0)
            {
                failures = 0;
                SetStatus(MqttStatus.Disabled);
                await WaitForReconfigureAsync(Timeout.InfiniteTimeSpan, ct);
                continue;
            }
            var broker = options.Host.Contains(':') && !options.Host.StartsWith('[')
                ? $"[{options.Host}]:{options.Port}"
                : $"{options.Host}:{options.Port}";
            try
            {
                SetStatus(new MqttStatus(MqttConnectionState.Connecting, null, DateTimeOffset.Now, broker));
                await RunSessionAsync(stored, broker, () => failures = 0, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var message = Describe(ex);
                if (failures == 0)
                {
                    logger.LogWarning("MQTT: keine Verbindung zu {Broker}: {Message}", broker, message);
                }
                else
                {
                    logger.LogDebug("MQTT: keine Verbindung zu {Broker}: {Message}", broker, message);
                }
                SetStatus(new MqttStatus(MqttConnectionState.Failed, message, DateTimeOffset.Now, broker));
                var delay = RetryDelays[Math.Min(failures, RetryDelays.Length - 1)];
                failures++;
                await WaitForReconfigureAsync(delay, ct);
            }
        }
    }

    /// <summary>Wartet auf neue Einstellungen oder bis die Zeit um ist; alles andere ist ohne Verbindung bedeutungslos.</summary>
    private async Task WaitForReconfigureAsync(TimeSpan delay, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (delay != Timeout.InfiniteTimeSpan)
        {
            timeout.CancelAfter(delay);
        }
        try
        {
            while (await _work.Reader.WaitToReadAsync(timeout.Token))
            {
                while (_work.Reader.TryRead(out var item))
                {
                    if (item is Work.Reconfigure)
                    {
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Zeit um
        }
    }

    private async Task RunSessionAsync(StoredMqtt stored, string broker, Action connected, CancellationToken ct)
    {
        var options = stored.Settings;
        var topics = new MqttTopics(options.Prefix);
        var hubId = await settings.GetHubIdAsync(ct);
        var number = Interlocked.Increment(ref _sessionCounter);

        using var client = new MqttClientFactory().CreateMqttClient();
        client.ApplicationMessageReceivedAsync += e =>
        {
            var message = e.ApplicationMessage;
            if (message.Payload.Length <= MaxPayloadLength)
            {
                _work.Writer.TryWrite(new Work.Incoming(number, message.Topic, message.ConvertPayloadToString() ?? "", message.Retain));
            }
            return Task.CompletedTask;
        };
        client.DisconnectedAsync += e =>
        {
            if (e.ClientWasConnected)
            {
                _work.Writer.TryWrite(new Work.Lost(number, e.Exception is { } ex ? Describe(ex) : e.ReasonString ?? e.Reason.ToString()));
            }
            return Task.CompletedTask;
        };

        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(options.Host, options.Port)
            .WithClientId(topics.ClientId)
            .WithProtocolVersion(MQTTnet.Formatter.MqttProtocolVersion.V311)
            .WithCleanSession()
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30))
            .WithTimeout(ConnectTimeout)
            .WithWillTopic(topics.Status)
            .WithWillPayload(Offline)
            .WithWillRetain()
            .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce);
        if (options.Username is { } username)
        {
            builder.WithCredentials(username, stored.Password ?? "");
        }
        if (options.Tls)
        {
            // Broker im Heimnetz haben meist selbst ausgestellte Zertifikate
            builder.WithTlsOptions(tls => tls.UseTls().WithCertificateValidationHandler(_ => true));
        }

        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(ConnectTimeout);
            try
            {
                var result = await client.ConnectAsync(builder.Build(), timeout.Token);
                if (result.ResultCode != MqttClientConnectResultCode.Success)
                {
                    throw new BrokerRefusedException(result.ResultCode);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("Keine Antwort vom Broker");
            }
        }

        var session = new Session(number, client, topics, options, hubId);
        try
        {
            var subscribe = new MqttClientSubscribeOptionsBuilder()
                .WithTopicFilter(topics.SceneSet)
                .WithTopicFilter(topics.DeviceFilter);
            if (options.HomeAssistant)
            {
                subscribe.WithTopicFilter($"{options.DiscoveryPrefix}/status");
                subscribe.WithTopicFilter($"{options.DiscoveryPrefix}/device/+/config");
            }
            await client.SubscribeAsync(subscribe.Build(), ct);

            await PublishAsync(session, topics.Status, Online, force: true, ct);
            await PublishAsync(session, topics.Version, Version, force: true, ct);
            await PublishAllAsync(session, ct);

            _session = session;
            connected();
            SetStatus(new MqttStatus(MqttConnectionState.Connected, null, DateTimeOffset.Now, broker));
            logger.LogInformation("MQTT: verbunden mit {Broker} (Präfix {Prefix}{HomeAssistant})", broker, topics.Prefix,
                options.HomeAssistant ? ", mit Home Assistant" : "");

            await ProcessAsync(session, ct);
        }
        finally
        {
            _session = null;
            if (client.IsConnected)
            {
                await GoodbyeAsync(session);
            }
        }
    }

    /// <summary>Verarbeitet die Warteschlange, bis neue Einstellungen kommen; bei Verbindungsverlust eine Ausnahme.</summary>
    private async Task ProcessAsync(Session session, CancellationToken ct)
    {
        var pendingDevices = new HashSet<int>();
        while (await _work.Reader.WaitToReadAsync(ct))
        {
            await Task.Delay(Coalesce, ct);
            var scene = false;
            var hub = false;
            while (_work.Reader.TryRead(out var item))
            {
                switch (item)
                {
                    case Work.Reconfigure:
                        return;
                    case Work.Lost lost when lost.Session == session.Number:
                        throw new IOException($"Verbindung verloren: {lost.Reason}");
                    case Work.DeviceChanged changed:
                        pendingDevices.Add(changed.Id);
                        break;
                    case Work.SceneStatusChanged:
                        scene = true;
                        break;
                    case Work.ScenesChanged:
                        session.Scenes = null;
                        scene = true;
                        hub = true;
                        break;
                    case Work.RemotesChanged:
                        hub = true;
                        break;
                    case Work.Incoming incoming when incoming.Session == session.Number:
                        await HandleIncomingAsync(session, incoming, ct);
                        break;
                    case Work.Event remoteEvent when remoteEvent.Session == session.Number:
                        await PublishEventAsync(session, remoteEvent.Value, ct);
                        break;
                    case Work.Rediscover rediscover when rediscover.Session == session.Number:
                        // Home Assistant ist neu gestartet: Discovery und Zustände erneut
                        session.Published.Clear();
                        await PublishAsync(session, session.Topics.Status, Online, force: true, ct);
                        await PublishAsync(session, session.Topics.Version, Version, force: true, ct);
                        await PublishAllAsync(session, ct);
                        pendingDevices.Clear();
                        scene = hub = false;
                        break;
                }
            }
            if (hub && session.Settings.HomeAssistant)
            {
                await PublishHubDiscoveryAsync(session, await SnapshotAsync(session.HubId, ct), ct);
            }
            if (scene)
            {
                await PublishSceneAsync(session, ct);
            }
            foreach (var id in pendingDevices)
            {
                await PublishDeviceAsync(session, id, ct);
            }
            pendingDevices.Clear();
        }
    }

    private async Task PublishAllAsync(Session session, CancellationToken ct)
    {
        var hub = await SnapshotAsync(session.HubId, ct);
        session.Scenes = hub.Scenes;
        if (session.Settings.HomeAssistant)
        {
            await PublishHubDiscoveryAsync(session, hub, ct);
        }
        await PublishSceneAsync(session, ct);
        foreach (var device in hub.Devices)
        {
            await PublishDeviceAsync(session, device, ct);
        }
    }

    private async Task PublishHubDiscoveryAsync(Session session, HubSnapshot hub, CancellationToken ct)
    {
        var node = HomeAssistantDiscovery.Topic(session.Settings.DiscoveryPrefix, HomeAssistantDiscovery.HubNodeId(hub.HubId));
        var message = HomeAssistantDiscovery.Hub(session.Settings.DiscoveryPrefix, session.Topics, hub,
            session.Components.GetValueOrDefault(node));
        await PublishAsync(session, message.Topic, message.Payload, force: false, ct);
        session.Components[message.Topic] = message.Components;
    }

    private async Task PublishSceneAsync(Session session, CancellationToken ct)
    {
        var status = runner.Status;
        session.Scenes ??= await ListScenesAsync(ct);
        var name = status.ActiveSceneId is { } id
            ? session.Scenes.FirstOrDefault(s => s.Id == id)?.Name ?? id.ToString(CultureInfo.InvariantCulture)
            : MqttTopics.Off;
        await PublishAsync(session, session.Topics.Scene, name, force: false, ct);
        await PublishAsync(session, session.Topics.SceneRunning, MqttTopics.Switch(status.Running), force: false, ct);
    }

    private async Task PublishDeviceAsync(Session session, int id, CancellationToken ct)
    {
        if (devices.Devices.FirstOrDefault(d => d.Config.Id == id) is { } managed)
        {
            await PublishDeviceAsync(session, ToMqtt(managed), ct);
            return;
        }
        // Gelöscht: retained Zustände und Discovery leeren
        var prefix = session.Topics.DeviceBase(id);
        foreach (var topic in session.Published.Keys.Where(t => t.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            await ClearAsync(session, topic, ct);
        }
        if (session.Settings.HomeAssistant)
        {
            await ClearAsync(session, HomeAssistantDiscovery.Topic(session.Settings.DiscoveryPrefix,
                HomeAssistantDiscovery.DeviceNodeId(session.HubId, id)), ct);
        }
    }

    private async Task PublishDeviceAsync(Session session, MqttDevice device, CancellationToken ct)
    {
        // Discovery vor den Zuständen, sonst verpasst Home Assistant sie bei einem Broker ohne retain (FHEM)
        if (session.Settings.HomeAssistant)
        {
            var node = HomeAssistantDiscovery.Topic(session.Settings.DiscoveryPrefix, HomeAssistantDiscovery.DeviceNodeId(session.HubId, device.Id));
            var message = HomeAssistantDiscovery.Device(session.Settings.DiscoveryPrefix, session.Topics, session.HubId, Version, device,
                session.Components.GetValueOrDefault(node));
            await PublishAsync(session, message.Topic, message.Payload, force: false, ct);
            session.Components[message.Topic] = message.Components;
        }
        foreach (var (key, value) in device.StateValues())
        {
            await PublishAsync(session, session.Topics.Device(device.Id, key), value, force: false, ct);
        }
    }

    private async Task PublishEventAsync(Session session, RemoteEvent remoteEvent, CancellationToken ct)
    {
        await session.Client.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic(session.Topics.RemoteEvent(remoteEvent.RemoteId))
            .WithPayload(remoteEvent.Name)
            .Build(), ct);
        logger.LogDebug("MQTT: Ereignis {Event} von {Remote}", remoteEvent.Name, remoteEvent.RemoteName);
    }

    /// <summary>Retained senden, wenn sich der Wert geändert hat (oder <paramref name="force"/>).</summary>
    private static async Task PublishAsync(Session session, string topic, string payload, bool force, CancellationToken ct)
    {
        if (!force && session.Published.TryGetValue(topic, out var last) && last == payload)
        {
            return;
        }
        await session.Client.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(payload)
            .WithRetainFlag()
            .Build(), ct);
        session.Published[topic] = payload;
    }

    /// <summary>Leere retained Nachricht: Der Broker vergisst das Topic, Home Assistant entfernt das Gerät.</summary>
    private static async Task ClearAsync(Session session, string topic, CancellationToken ct)
    {
        await session.Client.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(Array.Empty<byte>())
            .WithRetainFlag()
            .Build(), ct);
        session.Published.Remove(topic);
        session.Components.Remove(topic);
    }

    private async Task HandleIncomingAsync(Session session, Work.Incoming incoming, CancellationToken ct)
    {
        var topics = session.Topics;
        var payload = incoming.Payload.Trim();
        if (session.Settings.HomeAssistant && incoming.Topic == $"{session.Settings.DiscoveryPrefix}/status")
        {
            if (payload == Online)
            {
                // Wie empfohlen mit etwas Verzögerung, damit nicht alle Geräte gleichzeitig senden
                var number = session.Number;
                _ = Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(1000, 3000)), ct)
                    .ContinueWith(_ => _work.Writer.TryWrite(new Work.Rediscover(number)), TaskScheduler.Default);
            }
            return;
        }
        if (incoming.Retained)
        {
            await CleanUpAsync(session, incoming, ct);
            return;
        }
        if (incoming.Topic == topics.SceneSet)
        {
            await StartSceneAsync(session, payload, ct);
        }
        else if (topics.TryParseDeviceSet(incoming.Topic, out var id, out var what))
        {
            RunDeviceCommand(session, incoming.Topic, id, what, payload);
        }
    }

    /// <summary>Beim Abonnieren gelieferte retained Nachrichten: Reste gelöschter Geräte leeren, alte Befehle ignorieren.</summary>
    private async Task CleanUpAsync(Session session, Work.Incoming incoming, CancellationToken ct)
    {
        if (incoming.Payload.Length == 0)
        {
            return;
        }
        if (session.Topics.TryParseDeviceSet(incoming.Topic, out _, out _) || incoming.Topic == session.Topics.SceneSet)
        {
            logger.LogDebug("MQTT: retained Befehl auf {Topic} ignoriert", incoming.Topic);
            return;
        }
        if (session.Topics.DeviceIdOf(incoming.Topic) is { } id && !Exists(id))
        {
            await ClearAsync(session, incoming.Topic, ct);
            return;
        }
        var discoveryStart = $"{session.Settings.DiscoveryPrefix}/device/{HomeAssistantDiscovery.HubNodeId(session.HubId)}_";
        if (session.Settings.HomeAssistant
            && incoming.Topic.StartsWith(discoveryStart, StringComparison.Ordinal)
            && incoming.Topic.EndsWith("/config", StringComparison.Ordinal)
            && int.TryParse(incoming.Topic.AsSpan(discoveryStart.Length, incoming.Topic.Length - discoveryStart.Length - "/config".Length),
                NumberStyles.None, CultureInfo.InvariantCulture, out var deviceId)
            && !Exists(deviceId))
        {
            await ClearAsync(session, incoming.Topic, ct);
        }
    }

    private bool Exists(int deviceId) => devices.Devices.Any(d => d.Config.Id == deviceId);

    private async Task StartSceneAsync(Session session, string payload, CancellationToken ct)
    {
        if (payload.Length == 0)
        {
            return;
        }
        if (MqttTopics.Matches(MqttTopics.Off, payload) || MqttTopics.Matches(HomeAssistantDiscovery.NoScene, payload))
        {
            Observe(session, session.Topics.SceneSet, runner.TurnOffAsync(CancellationToken.None));
            return;
        }
        session.Scenes ??= await ListScenesAsync(ct);
        var scene = session.Scenes.FirstOrDefault(s => MqttTopics.Matches(s.Name, payload))
            ?? (int.TryParse(payload, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? session.Scenes.FirstOrDefault(s => s.Id == id) : null);
        if (scene is null)
        {
            Fail(session, session.Topics.SceneSet, $"Szene „{payload}“ gibt es nicht");
            return;
        }
        Observe(session, session.Topics.SceneSet, runner.StartSceneAsync(scene.Id, CancellationToken.None));
    }

    private void RunDeviceCommand(Session session, string topic, int id, string what, string payload)
    {
        if (devices.Devices.FirstOrDefault(d => d.Config.Id == id) is not { } device)
        {
            Fail(session, topic, $"Gerät {id} gibt es nicht");
            return;
        }
        var none = CancellationToken.None;
        Task? task;
        switch (what)
        {
            case "power":
                if (ParseSwitch(payload, device.State.Power == PowerState.On) is not { } on)
                {
                    Fail(session, topic, $"„{payload}“ verstehe ich nicht, möglich: on, off, toggle");
                    return;
                }
                task = device.SetPowerAsync(on, none);
                break;
            case "input":
                var inputs = device.Capabilities.Inputs;
                var input = inputs.FirstOrDefault(i => MqttTopics.Matches(i.Id, payload)) ?? inputs.FirstOrDefault(i => MqttTopics.Matches(i.Label, payload));
                task = device.SetInputAsync(input?.Id ?? payload, none);
                break;
            case "volume":
                if (payload.Equals("up", StringComparison.OrdinalIgnoreCase) || payload == "+")
                {
                    task = device.SendCommandAsync(StandardCommands.VolumeUp.Id, none);
                }
                else if (payload.Equals("down", StringComparison.OrdinalIgnoreCase) || payload == "-")
                {
                    task = device.SendCommandAsync(StandardCommands.VolumeDown.Id, none);
                }
                else if (decimal.TryParse(payload.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var volume))
                {
                    task = device.SetVolumeAsync(volume, none);
                }
                else
                {
                    Fail(session, topic, $"„{payload}“ ist keine Lautstärke, möglich: Zahl, up, down");
                    return;
                }
                break;
            case "muted":
                if (ParseSwitch(payload, device.State.Muted == true) is not { } muted)
                {
                    Fail(session, topic, $"„{payload}“ verstehe ich nicht, möglich: on, off, toggle");
                    return;
                }
                if (device.State.Muted == muted)
                {
                    return;
                }
                // Stumm ist bei allen Treibern ein Umschalter
                task = device.SendCommandAsync(StandardCommands.Mute.Id, none);
                break;
            case "command":
                var commands = device.Capabilities.Commands;
                var command = commands.FirstOrDefault(c => MqttTopics.Matches(c.Id, payload)) ?? commands.FirstOrDefault(c => MqttTopics.Matches(c.Label, payload));
                task = device.SendCommandAsync(command?.Id ?? payload, none);
                break;
            default:
                Fail(session, topic, $"Unbekannter Befehl „{what}“, möglich: power, input, volume, muted, command");
                return;
        }
        Observe(session, topic, task);
    }

    /// <summary>on/off/toggle, auch 1/0, true/false, an/aus, ein/aus.</summary>
    internal static bool? ParseSwitch(string value, bool current) => value.ToLowerInvariant() switch
    {
        "on" or "1" or "true" or "an" or "ein" => true,
        "off" or "0" or "false" or "aus" => false,
        "toggle" or "umschalten" => !current,
        _ => null,
    };

    private void Observe(Session session, string topic, Task task) => _ = ObserveAsync(session, topic, task);

    private async Task ObserveAsync(Session session, string topic, Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex)
        {
            Fail(session, topic, ex.Message);
        }
    }

    /// <summary>Ins Log und nach &lt;präfix&gt;/error, ohne retain.</summary>
    private void Fail(Session session, string topic, string message)
    {
        logger.LogWarning("MQTT: {Topic}: {Message}", topic, message);
        if (!session.Client.IsConnected)
        {
            return;
        }
        _ = session.Client.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic(session.Topics.Error)
            .WithPayload($"{topic}: {message}")
            .Build()).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>Sauber trennen: „offline“ retained, dann DISCONNECT (der Broker sendet den Last Will dann nicht).</summary>
    private async Task GoodbyeAsync(Session session)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await session.Client.PublishAsync(new MqttApplicationMessageBuilder()
                .WithTopic(session.Topics.Status)
                .WithPayload(Offline)
                .WithRetainFlag()
                .Build(), timeout.Token);
            await session.Client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().Build(), timeout.Token);
            logger.LogInformation("MQTT: getrennt");
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "MQTT: Trennen fehlgeschlagen");
        }
    }

    private async Task<HubSnapshot> SnapshotAsync(string hubId, CancellationToken ct)
    {
        var remoteList = await Remotes.ListAsync(ct);
        return new HubSnapshot(
            hubId,
            Version,
            devices.Devices.OrderBy(d => d.Config.SortOrder).ThenBy(d => d.Config.Id).Select(ToMqtt).ToList(),
            await ListScenesAsync(ct),
            remoteList.Where(r => r.Id is not null).Select(r => new MqttRemote(r.Id!.Value, r.Name, EventNames(r))).ToList());
    }

    private async Task<IReadOnlyList<MqttScene>> ListScenesAsync(CancellationToken ct) =>
        (await scenes.ListAsync(ct)).Select(s => new MqttScene(s.Id, s.Name)).ToList();

    private static List<string> EventNames(RemoteInfo remote) => remote.Buttons
        .SelectMany(b => new[] { b.Press, b.Hold })
        .Where(a => a is { Kind: RemoteActionKind.Event, Event: not null })
        .Select(a => a!.Event!)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    private MqttDevice ToMqtt(ManagedDevice device) => new(
        device.Config.Id,
        device.Config.Name,
        drivers.Find(device.Config.DriverType)?.DisplayName ?? device.Config.DriverType,
        device.Capabilities,
        device.State);

    private void SetStatus(MqttStatus status)
    {
        lock (_statusLock)
        {
            if (_status == status)
            {
                return;
            }
            _status = status;
        }
        StatusChanged?.Invoke(status);
    }

    /// <summary>Verständliche Meldung, vor allem für die häufigen Fehler beim Verbinden.</summary>
    internal static string Describe(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case BrokerRefusedException refused:
                    return Refused(refused.Code);
                case MqttConnectingFailedException failed:
                    // MQTTnet 5 nennt den Code nur in der Meldung
                    var code = Enum.GetValues<MqttClientConnectResultCode>()
                        .FirstOrDefault(c => c != MqttClientConnectResultCode.Success && failed.Message.Contains(c.ToString(), StringComparison.Ordinal));
                    return code == MqttClientConnectResultCode.Success ? failed.Message : Refused(code);
                case SocketException socket:
                    return socket.SocketErrorCode switch
                    {
                        SocketError.ConnectionRefused => "Verbindung abgelehnt (läuft der Broker auf diesem Port?)",
                        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => "Adresse nicht gefunden",
                        SocketError.TimedOut => "Keine Antwort vom Broker",
                        SocketError.HostUnreachable or SocketError.NetworkUnreachable => "Broker nicht erreichbar",
                        _ => socket.Message,
                    };
                case TimeoutException timeout:
                    return timeout.Message;
            }
        }
        return ex.Message;
    }

    private static string Refused(MqttClientConnectResultCode code) => code switch
    {
        MqttClientConnectResultCode.BadUserNameOrPassword => "Benutzer oder Passwort falsch",
        MqttClientConnectResultCode.NotAuthorized => "Der Broker lehnt die Anmeldung ab",
        MqttClientConnectResultCode.ClientIdentifierNotValid => "Der Broker lehnt die Client-ID ab",
        MqttClientConnectResultCode.UnsupportedProtocolVersion => "Der Broker kann MQTT 3.1.1 nicht",
        MqttClientConnectResultCode.ServerUnavailable => "Der Broker ist nicht bereit",
        _ => $"Der Broker lehnt die Verbindung ab ({code})",
    };

    private sealed class BrokerRefusedException(MqttClientConnectResultCode code) : Exception($"Verbindung abgelehnt: {code}")
    {
        public MqttClientConnectResultCode Code { get; } = code;
    }

    private static string ReadVersion()
    {
        var version = typeof(MqttBridge).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var plus = version.IndexOf('+');
        return plus < 0 ? version : version[..plus];
    }

    private sealed class Session(int number, IMqttClient client, MqttTopics topics, MqttSettings settings, string hubId)
    {
        public int Number { get; } = number;

        public IMqttClient Client { get; } = client;

        public MqttTopics Topics { get; } = topics;

        public MqttSettings Settings { get; } = settings;

        public string HubId { get; } = hubId;

        /// <summary>Zuletzt retained gesendete Werte pro Topic.</summary>
        public Dictionary<string, string> Published { get; } = new(StringComparer.Ordinal);

        /// <summary>Zuletzt gemeldete Discovery-Komponenten pro Discovery-Topic (Kennung → Plattform).</summary>
        public Dictionary<string, IReadOnlyDictionary<string, string>> Components { get; } = new(StringComparer.Ordinal);

        /// <summary>Für die Namen der Szenen; null nach „ScenesChanged“.</summary>
        public IReadOnlyList<MqttScene>? Scenes { get; set; }
    }

    private abstract record Work
    {
        public sealed record Reconfigure : Work
        {
            public static Reconfigure Instance { get; } = new();
        }

        public sealed record DeviceChanged(int Id) : Work;

        public sealed record SceneStatusChanged : Work
        {
            public static SceneStatusChanged Instance { get; } = new();
        }

        public sealed record ScenesChanged : Work
        {
            public static ScenesChanged Instance { get; } = new();
        }

        public sealed record RemotesChanged : Work
        {
            public static RemotesChanged Instance { get; } = new();
        }

        public sealed record Incoming(int Session, string Topic, string Payload, bool Retained) : Work;

        public sealed record Lost(int Session, string Reason) : Work;

        public sealed record Event(int Session, RemoteEvent Value) : Work;

        public sealed record Rediscover(int Session) : Work;
    }
}
