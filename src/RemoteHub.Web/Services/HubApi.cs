using System.Net.Http.Json;
using System.Text.Json;
using RemoteHub.Contracts;

namespace RemoteHub.Web.Services;

/// <summary>Zugriff auf die REST-API des Hubs. Fehler kommen als <see cref="ApiException"/>.</summary>
public sealed class HubApi(HttpClient http)
{
    public Task<List<DriverInfo>> GetDriversAsync() => GetAsync<List<DriverInfo>>("api/drivers");

    public Task<List<DeviceInfo>> GetDevicesAsync() => GetAsync<List<DeviceInfo>>("api/devices");

    public async Task<DeviceInfo> CreateDeviceAsync(DeviceRequest request) =>
        await ReadAsync<DeviceInfo>(await http.PostAsJsonAsync("api/devices", request));

    public async Task<DeviceInfo> UpdateDeviceAsync(int id, DeviceRequest request) =>
        await ReadAsync<DeviceInfo>(await http.PutAsJsonAsync($"api/devices/{id}", request));

    public async Task DeleteDeviceAsync(int id)
    {
        using var response = await http.DeleteAsync($"api/devices/{id}");
        await EnsureSuccessAsync(response);
    }

    public async Task<DeviceState> SetPowerAsync(int id, bool on) =>
        await ReadAsync<DeviceState>(await http.PostAsJsonAsync($"api/devices/{id}/power", new PowerRequest(on)));

    public async Task<DeviceState> SetInputAsync(int id, string input) =>
        await ReadAsync<DeviceState>(await http.PostAsJsonAsync($"api/devices/{id}/input", new InputRequest(input)));

    public async Task<DeviceState> SetVolumeAsync(int id, decimal volume) =>
        await ReadAsync<DeviceState>(await http.PostAsJsonAsync($"api/devices/{id}/volume", new VolumeRequest(volume)));

    public async Task<DeviceState> SendCommandAsync(int id, string command) =>
        await ReadAsync<DeviceState>(await http.PostAsync($"api/devices/{id}/commands/{Uri.EscapeDataString(command)}", null));

    /// <summary>Bei LG wartet der Aufruf, bis am TV bestätigt ist (bis 60 s).</summary>
    public async Task<PairingResult> StartPairingAsync(int id) =>
        await ReadAsync<PairingResult>(await http.PostAsync($"api/devices/{id}/pairing", null));

    public async Task<DeviceState> UnpairAsync(int id) =>
        await ReadAsync<DeviceState>(await http.DeleteAsync($"api/devices/{id}/pairing"));

    public async Task<PairingResult> CompletePairingAsync(int id, string code) =>
        await ReadAsync<PairingResult>(await http.PostAsJsonAsync($"api/devices/{id}/pairing/code", new PairingCodeRequest(code)));

    public Task<List<SceneInfo>> GetScenesAsync() => GetAsync<List<SceneInfo>>("api/scenes");

    public async Task<SceneInfo> CreateSceneAsync(SceneRequest request) =>
        await ReadAsync<SceneInfo>(await http.PostAsJsonAsync("api/scenes", request));

    public async Task<SceneInfo> UpdateSceneAsync(int id, SceneRequest request) =>
        await ReadAsync<SceneInfo>(await http.PutAsJsonAsync($"api/scenes/{id}", request));

    public async Task DeleteSceneAsync(int id)
    {
        using var response = await http.DeleteAsync($"api/scenes/{id}");
        await EnsureSuccessAsync(response);
    }

    public Task<SceneStatus> GetSceneStatusAsync() => GetAsync<SceneStatus>("api/scenes/status");

    /// <summary>Startet im Hintergrund; der Fortschritt kommt über <see cref="LiveConnection.SceneStatus"/>.</summary>
    public async Task<SceneStatus> StartSceneAsync(int id) =>
        await ReadAsync<SceneStatus>(await http.PostAsync($"api/scenes/{id}/start", null));

    public async Task<SceneStatus> TurnOffAsync() =>
        await ReadAsync<SceneStatus>(await http.PostAsync("api/scenes/off", null));

    public Task<IrHardwareInfo> GetIrAsync() => GetAsync<IrHardwareInfo>("api/ir");

    /// <summary>Wartet bis zu 15 s auf eine Taste der Originalfernbedienung.</summary>
    public async Task<IrLearnResponse> LearnIrAsync() =>
        await ReadAsync<IrLearnResponse>(await http.PostAsync("api/ir/learn", null));

    public async Task SendIrAsync(string code, int repeats)
    {
        using var response = await http.PostAsJsonAsync("api/ir/send", new IrSendRequest(code, repeats));
        await EnsureSuccessAsync(response);
    }

    public Task<List<IrCommandCode>> GetIrCodesAsync(int deviceId) => GetAsync<List<IrCommandCode>>($"api/devices/{deviceId}/ir-codes");

    public async Task<List<IrCommandCode>> SetIrCodesAsync(int deviceId, IReadOnlyList<IrCommandCode> codes) =>
        await ReadAsync<List<IrCommandCode>>(await http.PutAsJsonAsync($"api/devices/{deviceId}/ir-codes", codes));

    /// <summary>„Hilfe“: vermuteten Zustand korrigieren, ohne zu senden.</summary>
    public async Task<DeviceState> SetAssumedStateAsync(int deviceId, AssumedStateRequest request) =>
        await ReadAsync<DeviceState>(await http.PutAsJsonAsync($"api/devices/{deviceId}/assumed-state", request));

    /// <summary>Belegte Tasten der aktiven Szene.</summary>
    public Task<RemoteLayout> GetRemoteAsync() => GetAsync<RemoteLayout>("api/remote");

    public async Task<RemoteKey> PressKeyAsync(string key) =>
        await ReadAsync<RemoteKey>(await http.PostAsync($"api/remote/keys/{Uri.EscapeDataString(key)}", null));

    public async Task<RemoteExtraKey> PressExtraAsync(int index) =>
        await ReadAsync<RemoteExtraKey>(await http.PostAsync($"api/remote/extras/{index}", null));

    public Task<List<RemoteInfo>> GetRemotesAsync() => GetAsync<List<RemoteInfo>>("api/remotes");

    public Task<List<RemoteButtonDefault>> GetRemoteDefaultsAsync() => GetAsync<List<RemoteButtonDefault>>("api/remotes/defaults");

    public async Task<RemoteInfo> AdoptRemoteAsync(string identity) =>
        await ReadAsync<RemoteInfo>(await http.PostAsJsonAsync("api/remotes", new RemoteAdoptRequest(identity)));

    public async Task<RemoteInfo> UpdateRemoteAsync(int id, RemoteUpdateRequest request) =>
        await ReadAsync<RemoteInfo>(await http.PutAsJsonAsync($"api/remotes/{id}", request));

    public async Task<RemoteInfo> SetRemoteButtonsAsync(int id, IReadOnlyList<RemoteButtonMapping> buttons) =>
        await ReadAsync<RemoteInfo>(await http.PutAsJsonAsync($"api/remotes/{id}/buttons", buttons));

    /// <summary>Wartet bis 20 s auf einen Tastendruck an der Fernbedienung.</summary>
    /// <remarks>Abbrechen beendet auch das Anlernen im Hub, sonst schluckte er den nächsten Druck.</remarks>
    public async Task<RemoteLearnResponse> LearnRemoteButtonAsync(int id, CancellationToken ct) =>
        await ReadAsync<RemoteLearnResponse>(await http.PostAsync($"api/remotes/{id}/learn", null, ct));

    public async Task DeleteRemoteAsync(int id)
    {
        using var response = await http.DeleteAsync($"api/remotes/{id}");
        await EnsureSuccessAsync(response);
    }

    /// <summary>Ersetzt Geräte, Szenen und Fernbedienungen durch die aus der Datei (Inhalt von <c>api/config/export</c>).</summary>
    public async Task<ConfigRestoreResult> ImportConfigAsync(string json) =>
        await ReadAsync<ConfigRestoreResult>(await http.PostAsync("api/config/import", new StringContent(json, System.Text.Encoding.UTF8, "application/json")));

    public Task<UpdateStatus> GetUpdateAsync() => GetAsync<UpdateStatus>("api/update");

    /// <summary>Fragt GitHub nach der neuesten Version; nur auf Knopfdruck.</summary>
    public async Task<UpdateStatus> CheckUpdateAsync() => await ReadAsync<UpdateStatus>(await http.PostAsync("api/update/check", null));

    /// <summary>Startet den Download im Hintergrund; Fortschritt über <see cref="GetUpdateAsync"/>.</summary>
    public async Task<UpdateStatus> DownloadUpdateAsync() => await ReadAsync<UpdateStatus>(await http.PostAsync("api/update/download", null));

    public async Task<UpdateStatus> DiscardUpdateAsync() => await ReadAsync<UpdateStatus>(await http.DeleteAsync("api/update/package"));

    public async Task<UpdateStatus> InstallUpdateAsync() => await ReadAsync<UpdateStatus>(await http.PostAsync("api/update/install", null));

    public Task<MqttSettingsInfo> GetMqttAsync() => GetAsync<MqttSettingsInfo>("api/mqtt");

    /// <summary>Passwort: null = unverändert, leer = entfernen. Der Hub verbindet sich danach neu.</summary>
    public async Task<MqttSettingsInfo> SaveMqttAsync(MqttSettingsRequest request) =>
        await ReadAsync<MqttSettingsInfo>(await http.PutAsJsonAsync("api/mqtt", request));

    public Task<MqttStatus> GetMqttStatusAsync() => GetAsync<MqttStatus>("api/mqtt/status");

    /// <summary>FHEM-Befehle für „Raw definition“.</summary>
    public async Task<string> GetFhemConfigAsync()
    {
        using var response = await http.GetAsync("api/mqtt/fhem");
        await EnsureSuccessAsync(response);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<T> GetAsync<T>(string uri) => await ReadAsync<T>(await http.GetAsync(uri));

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        using (response)
        {
            await EnsureSuccessAsync(response);
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw await ApiException.FromResponseAsync(response);
        }
    }
}

/// <summary>Fehlerantwort des Hubs (Problem Details), bei ungültigen Eingaben mit den betroffenen Feldern.</summary>
public sealed class ApiException(int status, string message, IReadOnlyDictionary<string, string> fieldErrors) : Exception(message)
{
    public int Status { get; } = status;

    /// <summary>Feld (z. B. <c>Name</c>, <c>Settings.host</c>) → Fehlermeldung.</summary>
    public IReadOnlyDictionary<string, string> FieldErrors { get; } = fieldErrors;

    public static async Task<ApiException> FromResponseAsync(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? message = null;
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = json.RootElement;
            message = Text(root, "detail") ?? Text(root, "title");
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in errors.EnumerateObject())
                {
                    fields[field.Name] = string.Join(" ", field.Value.EnumerateArray().Select(e => e.GetString()));
                }
                if (fields.Count > 0)
                {
                    message = string.Join("; ", fields.Values);
                }
            }
        }
        catch (JsonException)
        {
            // Keine Problem Details, z. B. Proxy-Fehlerseite
        }
        return new ApiException(status, message ?? $"Fehler {status} ({response.ReasonPhrase})", fields);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
