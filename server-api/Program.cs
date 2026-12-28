using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Net.Http.Json;

const string defaultOwnerFriendCode = "closense#5474";
const string empostorBaseUrl = "http://127.0.0.1:22023/";
var ownerFriendCode = Environment.GetEnvironmentVariable("EOUSER_OWNER_FC") ?? defaultOwnerFriendCode;
var dataDirectory = Environment.GetEnvironmentVariable("EOUSER_DATA_DIR") ?? "/var/lib/eouser-br-site-api";
var siteOrigin = Environment.GetEnvironmentVariable("EOUSER_SITE_ORIGIN") ?? "https://eouserman.github.io";

Directory.CreateDirectory(dataDirectory);

var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    PropertyNameCaseInsensitive = true,
    WriteIndented = true
};

var store = new SiteStore(dataDirectory, ownerFriendCode, jsonOptions);
var publicHttp = new HttpClient { BaseAddress = new Uri(empostorBaseUrl), Timeout = TimeSpan.FromSeconds(8) };
var sessions = new ConcurrentDictionary<string, AdminSession>(StringComparer.Ordinal);

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddCors(options =>
{
    options.AddPolicy("site", policy => policy
        .WithOrigins(siteOrigin)
        .AllowAnyHeader()
        .AllowAnyMethod());
});

var app = builder.Build();
app.UseCors("site");

app.MapGet("/health", () => Results.Ok(new { ok = true, service = "eouser-br-site-api" }));

app.MapGet("/status", async () =>
{
    foreach (var endpoint in new[] { "api/monitor/status", "api/monitor/health" })
    {
        try
        {
            using var response = await publicHttp.GetAsync(endpoint);
            if (!response.IsSuccessStatusCode) continue;
            var raw = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            var playerCount = JsonRead.Int(root, "playerCount", "player_count", "players") ?? 0;
            var gameCount = JsonRead.Int(root, "gameCount", "game_count", "games") ?? 0;
            var uptimeSeconds = JsonRead.Long(root, "uptimeSeconds", "uptime_seconds", "uptime") ?? 0;
            return Results.Ok(new { online = true, healthy = true, playerCount, gameCount, uptimeSeconds, source = endpoint });
        }
        catch { }
    }

    return Results.Ok(new { online = false, healthy = false, playerCount = 0, gameCount = 0, uptimeSeconds = 0 });
});

app.MapGet("/rooms", async () =>
{
    try
    {
        using var response = await publicHttp.GetAsync("api/games/publicgames");
        var raw = await response.Content.ReadAsStringAsync();
        return Results.Content(raw, "application/json", Encoding.UTF8, (int)response.StatusCode);
    }
    catch (Exception ex)
    {
        return Results.Problem("Não foi possível consultar as salas do Empostor: " + ex.Message, statusCode: 502);
    }
});

app.MapGet("/profiles/{friendCode}", async (string friendCode) =>
{
    if (string.IsNullOrWhiteSpace(friendCode) || friendCode.Length > 40)
        return Results.BadRequest(new { error = "Friend Code inválido." });

    var profile = await store.FindProfileAsync(friendCode);
    return Results.Ok(profile is null
        ? new { registered = false, friendCode, displayName = "", verified = false, creator = false, role = "player" }
        : new { registered = true, friendCode = profile.FriendCode, displayName = profile.DisplayName, verified = profile.Verified, creator = profile.Creator, role = profile.Role });
});

app.MapPost("/cc-requests", async (CcRequestInput input) =>
{
    var fc = (input.FriendCode ?? "").Trim();
    if (!FriendCode.IsValid(fc))
        return Results.BadRequest(new { error = "Friend Code inválido. Use o formato Nome#1234." });
    if (string.IsNullOrWhiteSpace(input.DisplayName) || string.IsNullOrWhiteSpace(input.ChannelUrl))
        return Results.BadRequest(new { error = "Informe seu nome e o link do canal." });
    if (input.DisplayName.Length > 40 || input.ChannelUrl.Length > 240 || (input.Description?.Length ?? 0) > 700)
        return Results.BadRequest(new { error = "Um dos campos ultrapassou o limite permitido." });

    var result = await store.CreateCcRequestAsync(input with { FriendCode = fc });
    if (result == "duplicate")
        return Results.Conflict(new { error = "Já existe uma solicitação pendente para esse Friend Code." });
    return Results.Ok(new { ok = true, message = "Solicitação enviada. O proprietário fará a análise pelo Admin Panel." });
});

app.MapPost("/admin/login", async (AdminLoginInput input) =>
{
    if (!string.Equals((input.FriendCode ?? "").Trim(), ownerFriendCode, StringComparison.OrdinalIgnoreCase))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(input.Password) || input.Password.Length > 256)
        return Results.Unauthorized();

    var handler = new HttpClientHandler
    {
        CookieContainer = new CookieContainer(),
        UseCookies = true,
        AllowAutoRedirect = false
    };
    var client = new HttpClient(handler) { BaseAddress = new Uri(empostorBaseUrl), Timeout = TimeSpan.FromSeconds(10) };

    try
    {
        using var form = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("password", input.Password)
        });
        using var response = await client.PostAsync("admin/login", form);
        var hasAdminCookie = handler.CookieContainer.GetCookies(new Uri(empostorBaseUrl))
            .Cast<Cookie>().Any(c => c.Name == "empostor_admin");
        if (!hasAdminCookie)
        {
            client.Dispose();
            return Results.Unauthorized();
        }

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        sessions[token] = new AdminSession(client, DateTimeOffset.UtcNow.AddHours(8));
        return Results.Ok(new { token, expiresIn = 28800 });
    }
    catch
    {
        client.Dispose();
        return Results.Problem("Não foi possível autenticar no Admin Panel do Empostor.", statusCode: 502);
    }
});

app.MapPost("/admin/logout", (HttpContext context) =>
{
    var session = GetSession(context);
    if (session is not null)
    {
        var token = GetBearer(context);
        if (token is not null && sessions.TryRemove(token, out var removed))
            removed.Client.Dispose();
    }
    return Results.Ok(new { ok = true });
});

app.MapGet("/admin/status", (HttpContext context) => Forward(context, "api/admin/status", HttpMethod.Get));
app.MapGet("/admin/games", (HttpContext context) => Forward(context, "api/admin/games", HttpMethod.Get));
app.MapGet("/admin/clients", (HttpContext context) => Forward(context, "api/admin/clients", HttpMethod.Get));
app.MapGet("/admin/bans", (HttpContext context) => Forward(context, "api/admin/bans", HttpMethod.Get));
app.MapGet("/admin/reports", (HttpContext context) => Forward(context, "api/admin/reports", HttpMethod.Get));
app.MapGet("/admin/cc-requests", async (HttpContext context) =>
    GetSession(context) is null ? Results.Unauthorized() : Results.Ok(await store.GetCcRequestsAsync()));
app.MapGet("/admin/profiles", async (HttpContext context) =>
    GetSession(context) is null ? Results.Unauthorized() : Results.Ok(await store.GetProfilesAsync()));

app.MapPost("/admin/cc-requests/{id}/approve", async (HttpContext context, string id) =>
{
    if (GetSession(context) is null) return Results.Unauthorized();
    var ok = await store.ReviewCcRequestAsync(id, true);
    return ok ? Results.Ok(new { ok = true }) : Results.NotFound(new { error = "Solicitação não encontrada." });
});
app.MapPost("/admin/cc-requests/{id}/reject", async (HttpContext context, string id) =>
{
    if (GetSession(context) is null) return Results.Unauthorized();
    var ok = await store.ReviewCcRequestAsync(id, false);
    return ok ? Results.Ok(new { ok = true }) : Results.NotFound(new { error = "Solicitação não encontrada." });
});
app.MapPost("/admin/profiles/status", async (HttpContext context, ProfileStatusInput input) =>
{
    if (GetSession(context) is null) return Results.Unauthorized();
    if (!FriendCode.IsValid(input.FriendCode) || (input.Field != "verified" && input.Field != "creator"))
        return Results.BadRequest(new { error = "Friend Code ou campo inválido." });
    await store.SetProfileStatusAsync(input.FriendCode, input.Field, input.Enabled);
    return Results.Ok(new { ok = true });
});

app.MapPost("/admin/broadcast", async (HttpContext context, BroadcastInput input) =>
{
    if (string.IsNullOrWhiteSpace(input.Message) || input.Message.Length > 400)
        return Results.BadRequest(new { error = "A mensagem deve ter entre 1 e 400 caracteres." });
    return await Forward(context, "api/admin/broadcast", HttpMethod.Post, new { message = input.Message });
});
app.MapPost("/admin/game/message", (HttpContext context, GameMessageInput input) =>
    Forward(context, "api/admin/message", HttpMethod.Post, new { gameCode = input.GameCode, message = input.Message }));
app.MapPost("/admin/kick", (HttpContext context, KickInput input) =>
    Forward(context, "api/admin/kick", HttpMethod.Post, new { clientId = input.ClientId, reason = input.Reason }));
app.MapPost("/admin/ban/fc", (HttpContext context, BanFriendCodeInput input) =>
    Forward(context, "api/admin/ban/fc", HttpMethod.Post, new { friendCode = input.FriendCode, reason = input.Reason, duration = input.Duration }));
app.MapPost("/admin/unban/fc", (HttpContext context, UnbanInput input) =>
    Forward(context, "api/admin/unban/fc", HttpMethod.Post, new { value = input.Value }));
app.MapPost("/admin/game/end", (HttpContext context, EndGameInput input) =>
    Forward(context, "api/admin/game/end", HttpMethod.Post, new { gameCode = input.GameCode, reason = input.Reason }));
app.MapPost("/admin/game/public", (HttpContext context, PublicGameInput input) =>
    Forward(context, "api/admin/game/public", HttpMethod.Post, new { gameCode = input.GameCode, isPublic = input.IsPublic }));

app.MapPost("/admin/server/restart", async (HttpContext context, RestartInput input) =>
{
    var session = GetSession(context);
    if (session is null) return Results.Unauthorized();

    if (!string.IsNullOrWhiteSpace(input.Message))
    {
        if (input.Message.Length > 400) return Results.BadRequest(new { error = "A mensagem pode ter no máximo 400 caracteres." });
        using var announceRequest = new HttpRequestMessage(HttpMethod.Post, "api/admin/broadcast")
        {
            Content = JsonContent.Create(new { message = input.Message }, options: jsonOptions)
        };
        using var announceResponse = await session.Client.SendAsync(announceRequest);
        if (!announceResponse.IsSuccessStatusCode)
        {
            var errorBody = await announceResponse.Content.ReadAsStringAsync();
            return Results.Content(errorBody, "application/json", Encoding.UTF8, (int)announceResponse.StatusCode);
        }
        await Task.Delay(1800);
    }

    try
    {
        var start = new ProcessStartInfo
        {
            FileName = "/usr/bin/sudo",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("/usr/bin/systemctl");
        start.ArgumentList.Add("restart");
        start.ArgumentList.Add("eouser-br.service");
        using var process = Process.Start(start);
        if (process is null) return Results.Problem("Não foi possível iniciar o comando de reinicialização.", statusCode: 500);
        return Results.Accepted(value: new { ok = true, message = "Reinicialização solicitada." });
    }
    catch
    {
        return Results.Problem("Falha ao solicitar a reinicialização do serviço EoUser-BR.", statusCode: 500);
    }
});

app.Run("http://127.0.0.1:22024");

AdminSession? GetSession(HttpContext context)
{
    var token = GetBearer(context);
    if (token is null || !sessions.TryGetValue(token, out var session)) return null;
    if (session.ExpiresAt <= DateTimeOffset.UtcNow)
    {
        if (sessions.TryRemove(token, out var expired)) expired.Client.Dispose();
        return null;
    }
    return session;
}

string? GetBearer(HttpContext context)
{
    var header = context.Request.Headers["Authorization"].ToString();
    return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
}

async Task<IResult> Forward(HttpContext context, string path, HttpMethod method, object? body = null)
{
    var session = GetSession(context);
    if (session is null) return Results.Unauthorized();

    using var request = new HttpRequestMessage(method, path);
    if (body is not null) request.Content = JsonContent.Create(body, options: jsonOptions);
    try
    {
        using var response = await session.Client.SendAsync(request);
        var content = await response.Content.ReadAsStringAsync();
        var contentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";
        return Results.Content(content, contentType, Encoding.UTF8, (int)response.StatusCode);
    }
    catch
    {
        return Results.Problem("O Admin Panel do Empostor não respondeu.", statusCode: 502);
    }
}

internal sealed record AdminSession(HttpClient Client, DateTimeOffset ExpiresAt);
internal sealed record AdminLoginInput(string? FriendCode, string? Password);
internal sealed record CcRequestInput(string? FriendCode, string? DisplayName, string? ChannelUrl, string? Description);
internal sealed record ProfileStatusInput(string FriendCode, string Field, bool Enabled);
internal sealed record BroadcastInput(string Message);
internal sealed record GameMessageInput(string GameCode, string Message);
internal sealed record KickInput(int ClientId, string? Reason);
internal sealed record BanFriendCodeInput(string FriendCode, string? Reason, string? Duration);
internal sealed record UnbanInput(string Value);
internal sealed record EndGameInput(string GameCode, string? Reason);
internal sealed record PublicGameInput(string GameCode, bool IsPublic);
internal sealed record RestartInput(string? Message);

internal static class FriendCode
{
    public static bool IsValid(string value)
    {
        var parts = value.Split('#');
        return parts.Length == 2 && parts[0].Trim().Length is > 0 and <= 32 &&
               parts[1].Trim().Length is >= 4 and <= 8 &&
               parts.All(p => !p.Any(char.IsWhiteSpace));
    }
}

internal static class JsonRead
{
    public static int? Int(JsonElement root, params string[] names)
    {
        foreach (var name in names)
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.TryGetInt32(out var result))
                return result;
        return null;
    }

    public static long? Long(JsonElement root, params string[] names)
    {
        foreach (var name in names)
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value))
            {
                if (value.TryGetInt64(out var result)) return result;
                if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out result)) return result;
            }
        return null;
    }
}

internal sealed class SiteProfile
{
    public string FriendCode { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool Verified { get; set; }
    public bool Creator { get; set; }
    public string Role { get; set; } = "player";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

internal sealed class CcRequest
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FriendCode { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string ChannelUrl { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = "pending";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ReviewedAt { get; set; }
}

internal sealed class SiteStore
{
    private readonly string _profilesPath;
    private readonly string _requestsPath;
    private readonly string _ownerFriendCode;
    private readonly JsonSerializerOptions _json;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SiteStore(string directory, string ownerFriendCode, JsonSerializerOptions json)
    {
        _profilesPath = Path.Combine(directory, "profiles.json");
        _requestsPath = Path.Combine(directory, "cc-requests.json");
        _ownerFriendCode = ownerFriendCode;
        _json = json;
    }

    public async Task<List<SiteProfile>> GetProfilesAsync()
    {
        await _gate.WaitAsync();
        try { return await LoadProfilesLockedAsync(); }
        finally { _gate.Release(); }
    }

    public async Task<SiteProfile?> FindProfileAsync(string friendCode)
    {
        var profiles = await GetProfilesAsync();
        return profiles.FirstOrDefault(p => string.Equals(p.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<List<CcRequest>> GetCcRequestsAsync()
    {
        await _gate.WaitAsync();
        try { return await ReadListAsync<CcRequest>(_requestsPath); }
        finally { _gate.Release(); }
    }

    public async Task<string> CreateCcRequestAsync(CcRequestInput input)
    {
        await _gate.WaitAsync();
        try
        {
            var requests = await ReadListAsync<CcRequest>(_requestsPath);
            if (requests.Any(r => r.Status == "pending" && string.Equals(r.FriendCode, input.FriendCode, StringComparison.OrdinalIgnoreCase)))
                return "duplicate";

            requests.Add(new CcRequest
            {
                FriendCode = input.FriendCode!.Trim(),
                DisplayName = input.DisplayName!.Trim(),
                ChannelUrl = input.ChannelUrl!.Trim(),
                Description = input.Description?.Trim() ?? ""
            });
            await WriteListAsync(_requestsPath, requests);
            return "created";
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> ReviewCcRequestAsync(string id, bool approve)
    {
        await _gate.WaitAsync();
        try
        {
            var requests = await ReadListAsync<CcRequest>(_requestsPath);
            var item = requests.FirstOrDefault(r => r.Id == id);
            if (item is null || item.Status != "pending") return false;

            item.Status = approve ? "approved" : "rejected";
            item.ReviewedAt = DateTimeOffset.UtcNow;
            await WriteListAsync(_requestsPath, requests);

            if (approve)
            {
                var profiles = await LoadProfilesLockedAsync();
                var profile = profiles.FirstOrDefault(p => string.Equals(p.FriendCode, item.FriendCode, StringComparison.OrdinalIgnoreCase));
                if (profile is null)
                {
                    profile = new SiteProfile { FriendCode = item.FriendCode, DisplayName = item.DisplayName };
                    profiles.Add(profile);
                }
                profile.Creator = true;
                if (string.IsNullOrWhiteSpace(profile.DisplayName)) profile.DisplayName = item.DisplayName;
                await WriteListAsync(_profilesPath, profiles);
            }
            return true;
        }
        finally { _gate.Release(); }
    }

    public async Task SetProfileStatusAsync(string friendCode, string field, bool enabled)
    {
        await _gate.WaitAsync();
        try
        {
            var profiles = await LoadProfilesLockedAsync();
            var profile = profiles.FirstOrDefault(p => string.Equals(p.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase));
            if (profile is null)
            {
                profile = new SiteProfile { FriendCode = friendCode, DisplayName = friendCode.Split('#')[0] };
                profiles.Add(profile);
            }

            if (field == "verified") profile.Verified = enabled;
            if (field == "creator") profile.Creator = enabled;
            await WriteListAsync(_profilesPath, profiles);
        }
        finally { _gate.Release(); }
    }

    private async Task<List<SiteProfile>> LoadProfilesLockedAsync()
    {
        var profiles = await ReadListAsync<SiteProfile>(_profilesPath);
        var owner = profiles.FirstOrDefault(p => string.Equals(p.FriendCode, _ownerFriendCode, StringComparison.OrdinalIgnoreCase));
        if (owner is null)
        {
            profiles.Add(new SiteProfile
            {
                FriendCode = _ownerFriendCode,
                DisplayName = "EoUser",
                Verified = true,
                Creator = true,
                Role = "owner"
            });
            await WriteListAsync(_profilesPath, profiles);
        }
        else
        {
            owner.Verified = true;
            owner.Creator = true;
            owner.Role = "owner";
            await WriteListAsync(_profilesPath, profiles);
        }
        return profiles;
    }

    private async Task<List<T>> ReadListAsync<T>(string path)
    {
        if (!File.Exists(path)) return new List<T>();
        try
        {
            var json = await File.ReadAllTextAsync(path);
            return JsonSerializer.Deserialize<List<T>>(json, _json) ?? new List<T>();
        }
        catch { return new List<T>(); }
    }

    private async Task WriteListAsync<T>(string path, List<T> items)
    {
        var temp = path + ".tmp";
        var json = JsonSerializer.Serialize(items, _json);
        await File.WriteAllTextAsync(temp, json);
        File.Move(temp, path, true);
    }
}