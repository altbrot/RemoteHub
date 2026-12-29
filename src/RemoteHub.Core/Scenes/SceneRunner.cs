using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RemoteHub.Contracts;
using RemoteHub.Core.Data;
using RemoteHub.Core.Devices;

namespace RemoteHub.Core.Scenes;

/// <summary>Zeiten des Ablaufs, Abschnitt <c>RemoteHub:Scenes</c> der Konfiguration.</summary>
public sealed class SceneOptions
{
    public const string Section = "RemoteHub:Scenes";

    /// <summary>
    /// So lange wartet der Ablauf nach dem Einschalten, bis ein Gerät mit Rückmeldung „an“ und verbunden meldet
    /// (der LG braucht nach Wake-on-LAN 10–20 s).
    /// </summary>
    public TimeSpan ReadyTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Versuche zum Einschalten; jeder wartet bis zu <see cref="ReadyTimeout"/>.</summary>
    public int PowerAttempts { get; set; } = 2;

    /// <summary>So lange wartet der Ablauf nach Eingang, Lautstärke oder Ausschalten auf die passende Rückmeldung.</summary>
    public TimeSpan ConfirmTimeout { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>Versuche für Eingang, Lautstärke, Ausschalten und Befehle.</summary>
    public int Attempts { get; set; } = 3;

    /// <summary>Pause nach „nicht erreichbar“, bevor es noch einmal versucht wird.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Pause vor der Endkontrolle. Manche Geräte melden erst den erwarteten Zustand und korrigieren ihn nach einer
    /// Nachfrage (der Denon-Treiber fragt 500 ms nach jedem Befehl nach).
    /// </summary>
    public TimeSpan SettleDelay { get; set; } = TimeSpan.FromSeconds(1.5);

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(200);
}

/// <summary>
/// Startet Szenen: bringt jedes Gerät der Szene in seinen Zielzustand (Einschalten, Eingang, Lautstärke), schaltet
/// alle anderen aus und führt danach die zusätzlichen Schritte aus. Geschaltet wird nur, was sich unterscheidet.
/// Die Geräte laufen parallel, jedes in seiner eigenen Warteschlange. Eine neue Szene bricht den laufenden Ablauf ab.
/// Die aktive Szene übersteht Neustarts (Tabelle HubState).
/// </summary>
public sealed class SceneRunner(
    IDbContextFactory<RemoteHubDb> dbFactory,
    DeviceManager devices,
    IOptions<SceneOptions> options,
    ILogger<SceneRunner> logger) : IHostedService
{
    private const string ActiveSceneKey = "activeScene";
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private SceneStatus _status = SceneStatus.Idle;
    private Run? _current;
    private CancellationTokenSource? _runCts;
    private Task _running = Task.CompletedTask;

    private SceneOptions Options => options.Value;

    public SceneStatus Status
    {
        get { lock (_gate) return _status; }
    }

    /// <summary>Aktive Szene oder Fortschritt haben sich geändert. Kann aus jedem Thread kommen.</summary>
    public event Action<SceneStatus>? StatusChanged;

    public async Task StartAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var entry = await db.HubState.AsNoTracking().FirstOrDefaultAsync(s => s.Key == ActiveSceneKey, ct);
        if (entry is not null && int.TryParse(entry.Value, out var id) && await db.Scenes.AnyAsync(s => s.Id == id, ct))
        {
            SetStatus(SceneStatus.Idle with { ActiveSceneId = id });
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        await _stopping.CancelAsync();
        await _running.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>Startet eine Szene im Hintergrund und liefert den Plan. Ein laufender Ablauf wird abgebrochen.</summary>
    public Task<SceneStatus> StartSceneAsync(int sceneId, CancellationToken ct) => BeginAsync(sceneId, ct);

    /// <summary>Schaltet alle Geräte aus (wie eine leere Szene); danach ist keine Szene aktiv.</summary>
    public Task<SceneStatus> TurnOffAsync(CancellationToken ct) => BeginAsync(null, ct);

    /// <summary>
    /// Bricht einen laufenden Ablauf ab, ohne Geräte zu schalten; danach ist keine Szene aktiv
    /// (vor „Einstellungen laden“, die Szenen werden ersetzt).
    /// </summary>
    public async Task ResetAsync(CancellationToken ct)
    {
        await _startLock.WaitAsync(ct);
        try
        {
            if (_runCts is not null)
            {
                await _runCts.CancelAsync();
                await _running.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                _runCts.Dispose();
                _runCts = null;
            }
            lock (_gate)
            {
                _current = null;
            }
            await SaveActiveSceneAsync(null, ct);
            SetStatus(SceneStatus.Idle);
        }
        finally
        {
            _startLock.Release();
        }
    }

    /// <summary>Eine gelöschte Szene ist nicht mehr aktiv.</summary>
    public async Task OnSceneDeletedAsync(int sceneId, CancellationToken ct)
    {
        if (Status.ActiveSceneId != sceneId)
        {
            return;
        }
        await SaveActiveSceneAsync(null, ct);
        UpdateStatus(s => s.ActiveSceneId == sceneId ? s with { ActiveSceneId = null } : s);
    }

    private async Task<SceneStatus> BeginAsync(int? sceneId, CancellationToken ct)
    {
        await _startLock.WaitAsync(ct);
        try
        {
            SceneEntity? scene = null;
            if (sceneId is { } id)
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                scene = await db.Scenes.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new SceneNotFoundException(id);
            }

            if (_runCts is not null)
            {
                await _runCts.CancelAsync();
                // Läuft gerade ein Befehl, wartet der Abbruch, bis er fertig ist; länger nicht
                await _running.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                _runCts.Dispose();
            }

            await SaveActiveSceneAsync(sceneId, ct);
            var run = Plan(scene);
            lock (_gate)
            {
                _current = run;
            }
            SetStatus(new SceneStatus(sceneId, Running: true, sceneId, run.Tasks, DateTimeOffset.Now));
            logger.LogInformation("{What}: {Count} Schritt(e)", scene is null ? "Alles ausschalten" : $"Szene „{scene.Name}“ starten", run.Tasks.Length);

            _runCts = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
            var token = _runCts.Token;
            _running = Task.Run(() => ExecuteAsync(run, token), CancellationToken.None);
            return Status;
        }
        finally
        {
            _startLock.Release();
        }
    }

    // ---------- Plan ----------

    private sealed class Run(string name)
    {
        public string Name { get; } = name;

        /// <summary>Wird nur unter der Sperre <see cref="_gate"/> ersetzt (neues Array pro Änderung).</summary>
        public SceneTask[] Tasks { get; set; } = [];

        public List<DeviceJob> Jobs { get; } = [];

        public List<StepJob> Steps { get; } = [];
    }

    /// <summary>Was mit einem Gerät passiert. <see cref="Target"/> = null: ausschalten.</summary>
    private sealed record DeviceJob(ManagedDevice Device, SceneDevice? Target, int? PowerTask, int? InputTask, int? VolumeTask);

    private sealed record StepJob(SceneStep Step, int Task);

    /// <summary>Vergleicht Ziel und aktuellen Zustand und legt die nötigen Schritte fest.</summary>
    private Run Plan(SceneEntity? scene)
    {
        var run = new Run(scene?.Name ?? "Aus");
        var tasks = new List<SceneTask>();
        int Add(int? deviceId, string device, string action, SceneTaskState state = SceneTaskState.Pending, string? message = null)
        {
            tasks.Add(new SceneTask(deviceId, device, action, state, message));
            return tasks.Count - 1;
        }

        var all = devices.Devices
            .OrderBy(d => d.Config.SortOrder)
            .ThenBy(d => d.Config.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        foreach (var device in all)
        {
            var id = device.Config.Id;
            var name = device.Config.Name;
            var target = scene?.Devices.FirstOrDefault(t => t.DeviceId == id);
            if (device.Instance is null)
            {
                if (target is not null)
                {
                    Add(id, name, "Einschalten", SceneTaskState.Failed, device.Error ?? "Gerät nicht verfügbar");
                }
                continue;
            }

            var caps = device.Capabilities;
            var state = device.State;
            if (target is null)
            {
                if (caps.Power == PowerControl.None || state.Power == PowerState.Off)
                {
                    continue;
                }
                if (caps.ReportsState && state.Connection == ConnectionState.Disconnected)
                {
                    // Ohne Verbindung lässt es sich nicht ausschalten; vermutlich ist es ohnehin aus (Stecker gezogen)
                    Add(id, name, "Ausschalten", SceneTaskState.Skipped, "nicht erreichbar");
                    continue;
                }
                run.Jobs.Add(new DeviceJob(device, null, Add(id, name, "Ausschalten"), null, null));
                continue;
            }

            int? power = caps.Power != PowerControl.None && state.Power != PowerState.On ? Add(id, name, "Einschalten") : null;
            int? input = target.Input is { } wanted && caps.Inputs.Count > 0 && !InputMatches(state, wanted)
                ? Add(id, name, $"Eingang {caps.Inputs.FirstOrDefault(i => SameInput(i.Id, wanted))?.Label ?? wanted}")
                : null;
            int? volume = target.Volume is { } level && caps.Volume is { } range && !VolumeMatches(state, range, level)
                ? Add(id, name, $"Lautstärke {FormatNumber(ManagedDevice.ClampToRange(range, level))}")
                : null;
            if (power is not null || input is not null || volume is not null)
            {
                run.Jobs.Add(new DeviceJob(device, target, power, input, volume));
            }
        }

        foreach (var missing in scene?.Devices.Where(t => all.All(d => d.Config.Id != t.DeviceId)) ?? [])
        {
            Add(missing.DeviceId, $"Gerät {missing.DeviceId}", "Einschalten", SceneTaskState.Skipped, "Gerät gibt es nicht mehr");
        }

        foreach (var step in scene?.Steps ?? [])
        {
            var device = all.FirstOrDefault(d => d.Config.Id == step.DeviceId);
            var index = step.Kind == SceneStepKind.Delay
                ? Add(null, "", $"Warten {FormatDelay(step.DelayMs ?? 0)}")
                : Add(step.DeviceId, device?.Config.Name ?? $"Gerät {step.DeviceId}",
                    device?.Capabilities.Commands.FirstOrDefault(c => string.Equals(c.Id, step.Command, StringComparison.OrdinalIgnoreCase))?.Label ?? step.Command ?? "");
            run.Steps.Add(new StepJob(step, index));
        }

        run.Tasks = [.. tasks];
        return run;
    }

    /// <summary>Deutsche Schreibweise unabhängig von der Kultur des Prozesses (auf dem Pi invariant).</summary>
    private static string FormatNumber(decimal value) =>
        value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');

    private static string FormatDelay(int milliseconds) =>
        milliseconds < 1000 ? $"{milliseconds} ms" : $"{FormatNumber(milliseconds / 1000m)} s";

    private static bool SameInput(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool InputMatches(DeviceState state, string input) => SameInput(state.Input, input);

    private static bool VolumeMatches(DeviceState state, VolumeRange range, decimal volume) =>
        state.Volume == ManagedDevice.ClampToRange(range, volume);

    /// <summary>Eingeschaltet und verbunden: Jetzt nimmt das Gerät Eingang und Lautstärke an.</summary>
    private static bool IsReady(DeviceState state) =>
        state.Power == PowerState.On && state.Connection is ConnectionState.Connected or ConnectionState.NotApplicable;

    // ---------- Ausführung ----------

    private async Task ExecuteAsync(Run run, CancellationToken ct)
    {
        try
        {
            await Task.WhenAll(run.Jobs.Select(job => RunDeviceAsync(run, job, ct)));
            if (run.Jobs.Count > 0)
            {
                await Task.Delay(Options.SettleDelay, ct);
                await VerifyAsync(run, ct);
            }
            foreach (var step in run.Steps)
            {
                await RunStepAsync(run, step, ct);
            }
            Finish(run, SceneTaskState.Skipped);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Finish(run, SceneTaskState.Cancelled);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Szene „{Scene}“: Ablauf abgebrochen", run.Name);
            Finish(run, SceneTaskState.Failed);
        }
    }

    private async Task RunDeviceAsync(Run run, DeviceJob job, CancellationToken ct)
    {
        var device = job.Device;
        if (job.Target is not { } target)
        {
            await PerformAsync(run, job.PowerTask!.Value, device, () => device.SetPowerAsync(false, ct),
                s => s.Power == PowerState.Off, Options.ConfirmTimeout, Options.Attempts, ct);
            return;
        }

        if (job.PowerTask is { } power
            && !await PerformAsync(run, power, device, () => device.SetPowerAsync(true, ct), IsReady, Options.ReadyTimeout, Options.PowerAttempts, ct))
        {
            Skip(run, job.InputTask, "Gerät ist nicht eingeschaltet");
            Skip(run, job.VolumeTask, "Gerät ist nicht eingeschaltet");
            return;
        }
        if (job.InputTask is { } input)
        {
            // Unbekannter Eingang: Manche Geräte kennen ihre Eingänge erst nach dem Verbinden (Apps des LG)
            await PerformAsync(run, input, device, () => device.SetInputAsync(target.Input!, ct),
                s => InputMatches(s, target.Input!), Options.ConfirmTimeout, Options.Attempts, ct, retryOnValidation: true);
        }
        if (job.VolumeTask is { } volume && device.Capabilities.Volume is { } range)
        {
            await PerformAsync(run, volume, device, () => device.SetVolumeAsync(target.Volume!.Value, ct),
                s => VolumeMatches(s, range, target.Volume!.Value), Options.ConfirmTimeout, Options.Attempts, ct);
        }
    }

    /// <summary>
    /// Führt eine Aktion aus und wartet bei Geräten mit Rückmeldung, bis der Zustand passt. Ist das Gerät nicht erreichbar
    /// oder bestätigt es nicht, wird es erneut versucht. Ist der Zustand schon erreicht, passiert nichts.
    /// </summary>
    private async Task<bool> PerformAsync(
        Run run, int task, ManagedDevice device, Func<Task> action, Func<DeviceState, bool>? confirmed,
        TimeSpan confirmTimeout, int attempts, CancellationToken ct, bool retryOnValidation = false, string? doneMessage = null)
    {
        var reportsState = device.Capabilities.ReportsState && confirmed is not null;
        if (reportsState && confirmed!(device.State))
        {
            UpdateTask(run, task, SceneTaskState.Done, doneMessage);
            return true;
        }
        UpdateTask(run, task, SceneTaskState.Running);
        string? error = null;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                await action();
            }
            catch (Exception ex) when (ex is DeviceUnavailableException || (retryOnValidation && ex is ValidationException))
            {
                error = ex.Message;
                if (attempt < attempts)
                {
                    await Task.Delay(Options.RetryDelay, ct);
                }
                continue;
            }
            catch (Exception ex) when (ex is NotSupportedException or ValidationException)
            {
                error = ex.Message;
                break;
            }

            if (!reportsState || await WaitUntilAsync(device, confirmed!, confirmTimeout, ct))
            {
                UpdateTask(run, task, SceneTaskState.Done, doneMessage ?? (attempt > 1 ? $"im {attempt}. Versuch" : null));
                return true;
            }
            error = "Das Gerät hat den Zustand nicht bestätigt";
        }

        var failed = GetTask(run, task);
        logger.LogWarning("Szene „{Scene}“: {Device} – {Action} fehlgeschlagen: {Message}", run.Name, failed.Device, failed.Action, error);
        UpdateTask(run, task, SceneTaskState.Failed, error);
        return false;
    }

    private async Task<bool> WaitUntilAsync(ManagedDevice device, Func<DeviceState, bool> condition, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition(device.State))
        {
            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }
            await Task.Delay(Options.PollInterval, ct);
        }
        return true;
    }

    /// <summary>
    /// Endkontrolle: Stimmt bei einem Gerät mit Rückmeldung ein erledigter Schritt nicht mehr (z. B. weil der Denon einen
    /// Befehl verschluckt hat), wird er einmal wiederholt.
    /// </summary>
    private async Task VerifyAsync(Run run, CancellationToken ct)
    {
        foreach (var job in run.Jobs.Where(j => j.Device.Capabilities.ReportsState))
        {
            var device = job.Device;
            var state = device.State;
            if (job.Target is not { } target)
            {
                if (IsDone(run, job.PowerTask) && state.Power != PowerState.Off)
                {
                    await PerformAsync(run, job.PowerTask!.Value, device, () => device.SetPowerAsync(false, ct),
                        s => s.Power == PowerState.Off, Options.ConfirmTimeout, 1, ct, doneMessage: "nach Kontrolle wiederholt");
                }
                continue;
            }
            if (IsDone(run, job.PowerTask) && state.Power != PowerState.On)
            {
                await PerformAsync(run, job.PowerTask!.Value, device, () => device.SetPowerAsync(true, ct),
                    IsReady, Options.ReadyTimeout, 1, ct, doneMessage: "nach Kontrolle wiederholt");
            }
            if (IsDone(run, job.InputTask) && !InputMatches(device.State, target.Input!))
            {
                await PerformAsync(run, job.InputTask!.Value, device, () => device.SetInputAsync(target.Input!, ct),
                    s => InputMatches(s, target.Input!), Options.ConfirmTimeout, 1, ct, doneMessage: "nach Kontrolle wiederholt");
            }
            if (IsDone(run, job.VolumeTask) && device.Capabilities.Volume is { } range && !VolumeMatches(device.State, range, target.Volume!.Value))
            {
                await PerformAsync(run, job.VolumeTask!.Value, device, () => device.SetVolumeAsync(target.Volume!.Value, ct),
                    s => VolumeMatches(s, range, target.Volume!.Value), Options.ConfirmTimeout, 1, ct, doneMessage: "nach Kontrolle wiederholt");
            }
        }
    }

    private async Task RunStepAsync(Run run, StepJob job, CancellationToken ct)
    {
        var step = job.Step;
        if (step.Kind == SceneStepKind.Delay)
        {
            UpdateTask(run, job.Task, SceneTaskState.Running);
            await Task.Delay(step.DelayMs ?? 0, ct);
            UpdateTask(run, job.Task, SceneTaskState.Done);
            return;
        }
        var device = devices.Devices.FirstOrDefault(d => d.Config.Id == step.DeviceId);
        if (device is null)
        {
            UpdateTask(run, job.Task, SceneTaskState.Skipped, "Gerät gibt es nicht mehr");
            return;
        }
        await PerformAsync(run, job.Task, device, () => device.SendCommandAsync(step.Command!, ct), null, TimeSpan.Zero, Options.Attempts, ct);
    }

    // ---------- Zustand ----------

    private bool IsDone(Run run, int? task)
    {
        if (task is null)
        {
            return false;
        }
        lock (_gate)
        {
            return run.Tasks[task.Value].State == SceneTaskState.Done;
        }
    }

    private SceneTask GetTask(Run run, int index)
    {
        lock (_gate)
        {
            return run.Tasks[index];
        }
    }

    private void Skip(Run run, int? task, string message)
    {
        if (task is { } index)
        {
            UpdateTask(run, index, SceneTaskState.Skipped, message);
        }
    }

    private void UpdateTask(Run run, int index, SceneTaskState state, string? message = null)
    {
        SceneStatus status;
        lock (_gate)
        {
            var tasks = run.Tasks.ToArray();
            tasks[index] = tasks[index] with { State = state, Message = message };
            run.Tasks = tasks;
            if (_current != run)
            {
                return;
            }
            _status = status = _status with { Tasks = tasks };
        }
        StatusChanged?.Invoke(status);
    }

    /// <summary>Ablauf beendet: Offene Schritte bekommen <paramref name="open"/> (abgebrochen oder fehlgeschlagen).</summary>
    private void Finish(Run run, SceneTaskState open)
    {
        SceneStatus status;
        lock (_gate)
        {
            run.Tasks = [.. run.Tasks.Select(t => t.State is SceneTaskState.Pending or SceneTaskState.Running ? t with { State = open } : t)];
            if (_current != run)
            {
                return;
            }
            _status = status = _status with { Running = false, Tasks = run.Tasks, FinishedAt = DateTimeOffset.Now };
        }
        var failed = status.Tasks.Count(t => t.State == SceneTaskState.Failed);
        logger.Log(failed > 0 ? LogLevel.Warning : LogLevel.Information, "{Scene}: {Result}", run.Name,
            open == SceneTaskState.Cancelled ? "abgebrochen" : failed > 0 ? $"fertig, {failed} Fehler" : "fertig");
        StatusChanged?.Invoke(status);
    }

    private void SetStatus(SceneStatus status)
    {
        lock (_gate)
        {
            _status = status;
        }
        StatusChanged?.Invoke(status);
    }

    private void UpdateStatus(Func<SceneStatus, SceneStatus> update)
    {
        SceneStatus status;
        lock (_gate)
        {
            _status = status = update(_status);
        }
        StatusChanged?.Invoke(status);
    }

    private async Task SaveActiveSceneAsync(int? sceneId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var entry = await db.HubState.FindAsync([ActiveSceneKey], ct);
        if (sceneId is null)
        {
            if (entry is not null)
            {
                db.HubState.Remove(entry);
            }
        }
        else if (entry is null)
        {
            db.HubState.Add(new HubStateEntity { Key = ActiveSceneKey, Value = sceneId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        }
        else
        {
            entry.Value = sceneId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        await db.SaveChangesAsync(ct);
    }
}
