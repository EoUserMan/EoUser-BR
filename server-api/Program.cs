using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Net.Http.Json;

const string defaultOwnerFriendCode = "closesense#5474";
const string empostorBaseUrl = "http://127.0.0.1:22023/";
var ownerFriendCode = Environment.GetEnvironmentVariable("EOUSER_OWNER_FC") ?? defaultOwnerFriendCode;
const string termsVersion = "2026-12-29-v1";
var dataDirectory = Environment.GetEnvironmentVariable("EOUSER_DATA_DIR") ?? "/var/lib/eouser-br-site-api";
var siteOrigin = Environment.GetEnvironmentVariable("EOUSER_SITE_ORIGIN") ?? "https://eouserman.github.io";
var supabaseUrl = Environment.GetEnvironmentVariable("EOUSER_SUPABASE_URL") ?? "https://esbykzqgrdfpivanbzui.supabase.co";
var supabasePublishableKey = Environment.GetEnvironmentVariable("EOUSER_SUPABASE_PUBLISHABLE_KEY") ?? string.Concat("sb_publishable_", "AMU5ct0hMPXfqTHbNEjzNw_pGHaq2VU");
var supabaseHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };

Directory.CreateDirectory(dataDirectory);

var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    PropertyNameCaseInsensitive = true,
    WriteIndented = true
};

var store = new SiteStore(dataDirectory, ownerFriendCode, jsonOptions);
var communityQueue = new CommunityQueueService(dataDirectory);
var publicHttp = new HttpClient { BaseAddress = new Uri(empostorBaseUrl), Timeout = TimeSpan.FromSeconds(8) };
var roomsCacheGate = new SemaphoreSlim(1, 1);
string? cachedPublicRoomsJson = null;
DateTimeOffset cachedPublicRoomsAt = DateTimeOffset.MinValue;
var sessions = new ConcurrentDictionary<string, AdminSession>(StringComparer.Ordinal);
var issuedTickets = new ConcurrentDictionary<string, PendingTicket>(StringComparer.Ordinal);
var siteIdentities = new ConcurrentDictionary<string, SiteIdentitySession>(StringComparer.Ordinal);
var ticketSecretPath = Environment.GetEnvironmentVariable("EOUSER_TICKET_SECRET_FILE") ?? "/etc/eouser-br/ticket.key";
var ticketSecret = File.Exists(ticketSecretPath) ? File.ReadAllText(ticketSecretPath).Trim() : "";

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

app.MapGet("/ranking", async () =>
{
    var accounts = await store.GetLeaderboardAsync(100);
    var profiles = await store.GetProfilesAsync();
    var players = accounts.Select((account, index) =>
    {
        var profile = profiles.FirstOrDefault(item =>
            string.Equals(item.FriendCode, account.FriendCode, StringComparison.OrdinalIgnoreCase));
        return new
        {
            position = index + 1,
            rankTag = accounts.Count >= 2 && index < 3 ? $"T {index + 1}" : null,
            friendCode = account.FriendCode,
            displayName = string.IsNullOrWhiteSpace(account.DisplayName)
                ? account.FriendCode.Split('#')[0]
                : account.DisplayName,
            matchesPlayed = account.MatchesPlayed,
            level = LevelForMatches(account.MatchesPlayed),
            verified = profile?.Verified == true ||
                string.Equals(account.FriendCode, ownerFriendCode, StringComparison.OrdinalIgnoreCase),
            verifiedColor = profile?.VerifiedColor ?? "gray",
            tags = profile?.Tags?.Select(tag => new CcPublicTag(tag.Name, tag.Color, tag.Color2)).ToArray()
                ?? Array.Empty<CcPublicTag>(),
            lastPlayedAt = account.LastPlayedAt
        };
    }).ToArray();

    return Results.Ok(new
    {
        updatedAt = DateTimeOffset.UtcNow,
        totalPlayers = players.Length,
        players
    });
});

app.MapPost("/internal/tickets", (TicketInput input) =>
{
    if (ticketSecret.Length < 32 || !FriendCode.IsValid(input.FriendCode) ||
        string.IsNullOrWhiteSpace(input.Token) || input.Token.Length < 32 || input.Token.Length > 100 ||
        input.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
        input.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds())
        return Results.Unauthorized();

    var canonical = $"{input.Token}\n{input.FriendCode.Trim().ToLowerInvariant()}\n{input.ExpiresAt}";
    var expected = Convert.ToHexString(HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(ticketSecret), Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    if (!FixedEquals(expected, (input.Signature ?? "").ToLowerInvariant()))
        return Results.Unauthorized();

    issuedTickets[input.Token] = new PendingTicket(
        input.FriendCode.Trim(), DateTimeOffset.FromUnixTimeSeconds(input.ExpiresAt));
    return Results.Ok(new { ok = true });
});

app.MapPost("/internal/matches/complete", async (SignedMatchInput input) =>
{
    var friendCode = (input.FriendCode ?? "").Trim();
    var matchId = (input.MatchId ?? "").Trim();
    var gameCode = (input.GameCode ?? "").Trim().ToUpperInvariant();
    if (!FriendCode.IsValid(friendCode) ||
        string.IsNullOrWhiteSpace(matchId) || matchId.Length > 80 ||
        string.IsNullOrWhiteSpace(gameCode) || gameCode.Length > 12)
        return Results.Unauthorized();

    var canonical = $"match\n{friendCode.ToLowerInvariant()}\n{matchId}\n{gameCode}\n{input.Timestamp}";
    if (!VerifyInternalSignature(canonical, input.Timestamp, input.Signature))
        return Results.Unauthorized();

    var reward = await store.RecordMatchAsync(friendCode, matchId, gameCode);
    return Results.Ok(new { ok = true, reward, codeCategoryChances = CustomRoomCodes.Chances });
});

app.MapPost("/internal/matches/history", async (SignedMatchHistoryInput input) =>
{
    var match = input.Match;
    if (match is null ||
        string.IsNullOrWhiteSpace(match.MatchId) || match.MatchId.Length > 80 ||
        string.IsNullOrWhiteSpace(match.GameCode) || match.GameCode.Length > 12 ||
        match.Players is null || match.Players.Count is < 1 or > 20 ||
        match.Kills is null || match.Kills.Count > 250)
        return Results.BadRequest(new { error = "Dados do histórico de partida inválidos." });

    var payload = JsonSerializer.Serialize(match, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    var payloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    var canonical = $"match-history\n{payloadHash}\n{input.Timestamp}";
    if (!VerifyInternalSignature(canonical, input.Timestamp, input.Signature))
        return Results.Unauthorized();

    if (match.Players.Any(player => !FriendCode.IsValid(player.FriendCode)))
        return Results.BadRequest(new { error = "Friend Code inválido no histórico da partida." });

    match.GameCode = match.GameCode.Trim().ToUpperInvariant();
    match.XpEarned = 20;
    match.EndedAt = match.EndedAt < match.StartedAt ? match.StartedAt : match.EndedAt;
    match.DurationSeconds = (int)Math.Clamp((match.EndedAt - match.StartedAt).TotalSeconds, 0, 86400);

    var stored = await store.RecordMatchHistoryAsync(match);
    return Results.Ok(new { ok = true, stored, xpEarned = match.XpEarned });
});

app.MapPost("/internal/codes/collect", async (SignedCodeCollectionInput input) =>
{
    var friendCode = (input.FriendCode ?? "").Trim();
    var code = (input.Code ?? "").Trim().ToUpperInvariant();
    if (!FriendCode.IsValid(friendCode) || !CustomRoomCodes.Contains(code))
        return Results.Unauthorized();

    var canonical = $"code\n{friendCode.ToLowerInvariant()}\n{code}\n{input.Timestamp}";
    if (!VerifyInternalSignature(canonical, input.Timestamp, input.Signature))
        return Results.Unauthorized();

    var added = await store.CollectRoomCodeAsync(friendCode, code);
    return Results.Ok(new { ok = true, collected = added });
});

app.MapPost("/tickets/exchange", async (TicketExchangeInput input) =>
{
    if (string.IsNullOrWhiteSpace(input.Ticket) ||
        !issuedTickets.TryRemove(input.Ticket, out var pending) ||
        pending.ExpiresAt <= DateTimeOffset.UtcNow)
        return Results.Json(new { error = "Link expirado ou já utilizado. Digite #site novamente no jogo." }, statusCode: 401);

    var identityToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    var isOwner = string.Equals(pending.FriendCode, ownerFriendCode, StringComparison.OrdinalIgnoreCase);
    siteIdentities[identityToken] = new SiteIdentitySession(pending.FriendCode,
        DateTimeOffset.UtcNow.AddDays(30));

    var profile = await store.FindProfileAsync(pending.FriendCode);
    return Results.Ok(new
    {
        identityToken,
        friendCode = pending.FriendCode,
        owner = isOwner,
        registered = isOwner || profile is not null,
        displayName = isOwner ? (string.IsNullOrWhiteSpace(profile?.DisplayName) ? "EoUser" : profile.DisplayName) : (profile?.DisplayName ?? pending.FriendCode.Split('#')[0]),
        verified = isOwner || profile?.Verified == true,
        creator = isOwner || profile?.Creator == true,
        role = isOwner ? "owner" : (profile?.Role ?? "player")
    });
});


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
    await roomsCacheGate.WaitAsync();
    try
    {
        if (cachedPublicRoomsJson is not null &&
            DateTimeOffset.UtcNow - cachedPublicRoomsAt < TimeSpan.FromSeconds(15))
            return Results.Content(cachedPublicRoomsJson, "application/json", Encoding.UTF8);

        using var response = await publicHttp.GetAsync("api/games/publicgames");
        var raw = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            if ((int)response.StatusCode == 429 && cachedPublicRoomsJson is not null)
                return Results.Content(cachedPublicRoomsJson, "application/json", Encoding.UTF8);
            return Results.Content(raw, "application/json", Encoding.UTF8, (int)response.StatusCode);
        }

        var root = JsonNode.Parse(raw);
        if (root is JsonObject obj && obj["games"] is JsonArray games)
        {
            var profiles = await store.GetProfilesAsync();
            var decorated = new List<(JsonObject Game, int Count)>();

            foreach (var node in games)
            {
                if (node is not JsonObject game) continue;
                if (game["isPublic"]?.GetValue<bool>() != true) continue;
                var featuredPlayers = new List<JsonObject>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                SiteProfile? FindPlayerProfile(string? fc, string? visibleName)
                {
                    if (!string.IsNullOrWhiteSpace(fc))
                    {
                        var exact = profiles.FirstOrDefault(p =>
                            string.Equals(p.FriendCode, fc.Trim(), StringComparison.OrdinalIgnoreCase));
                        if (exact is not null) return exact;
                    }

                    // Some public-game payloads omit Friend Codes. Fall back only when
                    // the visible name identifies exactly one known profile.
                    if (string.IsNullOrWhiteSpace(visibleName)) return null;
                    var name = visibleName.Trim();
                    var matches = profiles.Where(profile =>
                        string.Equals(profile.DisplayName?.Trim(), name, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(profile.FriendCode.Split('#')[0].Trim(), name, StringComparison.OrdinalIgnoreCase))
                        .Take(2)
                        .ToList();
                    return matches.Count == 1 ? matches[0] : null;
                }

                void AddPlayerProfile(string? fc, string? visibleName)
                {
                    var profile = FindPlayerProfile(fc, visibleName);
                    if (profile is null || !seen.Add(profile.FriendCode)) return;
                    profile.Tags ??= new List<ProfileTag>();
                    if (!profile.Verified && !profile.Creator && profile.Tags.Count == 0) return;

                    var display = string.IsNullOrWhiteSpace(visibleName)
                        ? (string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.FriendCode.Split('#')[0] : profile.DisplayName)
                        : (string.IsNullOrWhiteSpace(profile.DisplayName) ? visibleName : profile.DisplayName);
                    var tags = new JsonArray();
                    foreach (var tag in profile.Tags)
                        tags.Add(new JsonObject { ["name"] = tag.Name, ["color"] = tag.Color, ["color2"] = tag.Color2 });

                    featuredPlayers.Add(new JsonObject
                    {
                        ["friendCode"] = profile.FriendCode,
                        ["displayName"] = display,
                        ["verified"] = profile.Verified,
                        ["verifiedColor"] = profile.VerifiedColor ?? "gray",
                        ["creator"] = profile.Creator,
                        ["tags"] = tags
                    });
                }

                AddPlayerProfile(JsonRead.String(game, "hostFriendCode", "hostFc", "host_friend_code"),
                    JsonRead.String(game, "host", "hostName", "host_name"));

                if (game["players"] is JsonArray players)
                {
                    foreach (var player in players.OfType<JsonObject>())
                    {
                        var client = player["client"] as JsonObject;
                        var friendCode = JsonRead.String(player, "friendCode", "friendcode", "friend_code")
                            ?? (client is null ? null : JsonRead.String(client, "friendCode", "friendcode", "friend_code"));
                        var playerName = JsonRead.String(player, "name", "playerName", "player_name")
                            ?? (client is null ? null : JsonRead.String(client, "name", "playerName", "player_name"));
                        AddPlayerProfile(friendCode, playerName);
                    }
                }

                var badgePlayers = new JsonArray();
                foreach (var player in featuredPlayers)
                    badgePlayers.Add(player);
                game["verifiedPlayers"] = badgePlayers;
                game["isFeatured"] = featuredPlayers.Count > 0;
                decorated.Add((game, featuredPlayers.Count));
            }

            var sorted = decorated
                .OrderByDescending(x => x.Count)
                .ThenBy(x => (string?)x.Game["code"] ?? "", StringComparer.Ordinal)
                .Select(x => (JsonNode?)x.Game.DeepClone())
                .ToArray();
            obj["games"] = new JsonArray(sorted);
            raw = obj.ToJsonString();
        }

        cachedPublicRoomsJson = raw;
        cachedPublicRoomsAt = DateTimeOffset.UtcNow;
        return Results.Content(raw, "application/json", Encoding.UTF8);
    }
    catch (Exception ex)
    {
        if (cachedPublicRoomsJson is not null)
            return Results.Content(cachedPublicRoomsJson, "application/json", Encoding.UTF8);
        return Results.Problem("Não foi possível consultar as salas do Empostor: " + ex.Message, statusCode: 502);
    }
    finally
    {
        roomsCacheGate.Release();
    }
});


app.MapGet("/community/state", async (HttpContext context) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    return Results.Ok(communityQueue.Snapshot(identity.FriendCode, ownerFriendCode));
});

app.MapPost("/community/room/open", async (HttpContext context, CommunityOpenRoomInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    if (!string.Equals(identity.FriendCode, ownerFriendCode, StringComparison.OrdinalIgnoreCase))
        return Results.StatusCode(403);
    var result = communityQueue.OpenRoom(identity.FriendCode, input.LobbyCode ?? "", input.MaxPlayers);
    return result.Ok ? Results.Ok(new { ok = true }) : Results.BadRequest(new { error = result.Error });
});

app.MapPost("/community/room/close", async (HttpContext context) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    var result = communityQueue.CloseRoom(identity.FriendCode, ownerFriendCode);
    return result.Ok ? Results.Ok(new { ok = true }) : Results.BadRequest(new { error = result.Error });
});

app.MapPost("/community/queue/join", async (HttpContext context) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    var profile = await store.FindProfileAsync(identity.FriendCode);
    var account = await store.GetAccountAsync(identity.FriendCode);
    var name = string.IsNullOrWhiteSpace(profile?.DisplayName) ? account.DisplayName : profile.DisplayName;
    var result = communityQueue.Join(identity.FriendCode, name);
    return result.Ok
        ? Results.Ok(new { ok = true, position = result.Position })
        : Results.Conflict(new { error = result.Error });
});

app.MapPost("/community/queue/leave", async (HttpContext context) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    var result = communityQueue.Leave(identity.FriendCode);
    return result.Ok ? Results.Ok(new { ok = true }) : Results.BadRequest(new { error = result.Error });
});

app.MapPost("/community/queue/confirm", async (HttpContext context, CommunityConfirmInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    var result = communityQueue.ConfirmEntry(identity.FriendCode, input.Joined);
    return result.Ok ? Results.Ok(new { ok = true }) : Results.BadRequest(new { error = result.Error });
});

app.MapPost("/community/queue/next", async (HttpContext context) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    var result = communityQueue.Advance(identity.FriendCode, ownerFriendCode);
    return result.Ok ? Results.Ok(new { ok = true }) : Results.BadRequest(new { error = result.Error });
});

app.MapPost("/community/chat/send", async (HttpContext context, CommunityChatInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    var profile = await store.FindProfileAsync(identity.FriendCode);
    var account = await store.GetAccountAsync(identity.FriendCode);
    var name = string.IsNullOrWhiteSpace(profile?.DisplayName) ? account.DisplayName : profile.DisplayName;
    var result = communityQueue.SendMessage(identity.FriendCode, name, input.Message ?? "");
    return result.Ok ? Results.Ok(new { ok = true }) : Results.BadRequest(new { error = result.Error });
});

app.MapPost("/community/chat/report", async (HttpContext context, CommunityReportInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    var result = communityQueue.ReportMessage(identity.FriendCode, input.MessageId ?? "", input.Reason ?? "");
    return result.Ok ? Results.Ok(new { ok = true }) : Results.BadRequest(new { error = result.Error });
});

app.MapPost("/community/moderation/{action}", async (HttpContext context, string action, CommunityModerationInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    var result = communityQueue.Moderate(
        identity.FriendCode, ownerFriendCode, action,
        input.TargetFriendCode ?? "", input.Reason ?? "", input.Minutes, input.MessageId ?? "");
    return result.Ok ? Results.Ok(new { ok = true }) : Results.BadRequest(new { error = result.Error });
});

app.MapGet("/community/moderators", async (HttpContext context) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    if (!string.Equals(identity.FriendCode, ownerFriendCode, StringComparison.OrdinalIgnoreCase))
        return Results.StatusCode(403);
    return Results.Ok(communityQueue.GetModerators(identity.FriendCode, ownerFriendCode));
});

app.MapPost("/community/moderators", async (HttpContext context, CommunityModeratorInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    var targetFriendCode = (input.FriendCode ?? "").Trim();
    if (!FriendCode.IsValid(targetFriendCode))
        return Results.BadRequest(new { error = "Friend Code do moderador inválido." });
    var result = communityQueue.SetModerator(identity.FriendCode, ownerFriendCode,
        targetFriendCode, input.Enabled);
    return result.Ok ? Results.Ok(new { ok = true }) : Results.BadRequest(new { error = result.Error });
});

app.MapGet("/account", async (HttpContext context) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();

    var stats = await store.GetAccountAsync(identity.FriendCode);
    var profile = await store.FindProfileAsync(identity.FriendCode);
    var isOwner = string.Equals(identity.FriendCode, ownerFriendCode, StringComparison.OrdinalIgnoreCase);
    var level = LevelForMatches(stats.MatchesPlayed);
    var matchesIntoLevel = level >= 100 ? 5 : Math.Max(0, stats.MatchesPlayed) % 5;

    return Results.Ok(new
    {
        friendCode = identity.FriendCode,
        displayName = string.IsNullOrWhiteSpace(stats.DisplayName)
            ? identity.FriendCode.Split('#')[0]
            : stats.DisplayName,
        level,
        levelProgressPercent = level >= 100 ? 100 : matchesIntoLevel * 20,
        matchesIntoLevel,
        matchesToNextLevel = level >= 100 ? 0 : 5 - matchesIntoLevel,
        matchesPlayed = stats.MatchesPlayed,
        collectedCodes = stats.CollectedCodes,
        codeCatalog = CustomRoomCodes.All,
        verified = isOwner || profile?.Verified == true,
        verifiedColor = profile?.VerifiedColor ?? "gray",
        creator = isOwner || profile?.Creator == true,
        role = isOwner ? "owner" : (profile?.Role ?? "player"),
        tags = profile?.Tags?.Select(tag => new CcPublicTag(tag.Name, tag.Color, tag.Color2)).ToArray()
            ?? Array.Empty<CcPublicTag>(),
        lastPlayedAt = stats.LastPlayedAt,
        lastCodeReward = stats.RecentCodeRewards.OrderByDescending(reward => reward.AwardedAt).FirstOrDefault(),
        recentCodeRewards = stats.RecentCodeRewards.OrderByDescending(reward => reward.AwardedAt).Take(5).ToArray(),
        codeCategoryChances = CustomRoomCodes.Chances,
        activeRoomCode = await store.GetAssignedRoomCodeAsync(identity.FriendCode),
        termsAccepted = string.Equals(stats.AcceptedTermsVersion, termsVersion, StringComparison.Ordinal),
        termsVersion,
        termsAcceptedAt = stats.TermsAcceptedAt
    });
});

app.MapPost("/account/verified-color", async (HttpContext context, VerifiedColorInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    var color = (input.Color ?? "").Trim().ToLowerInvariant();
    if (!VerifiedBadgeColors.All.Contains(color))
        return Results.BadRequest(new { error = "Escolha uma cor válida para o selo." });
    var isOwner = string.Equals(identity.FriendCode, ownerFriendCode, StringComparison.OrdinalIgnoreCase);
    var profile = await store.FindProfileAsync(identity.FriendCode);
    if (!isOwner && profile?.Verified != true)
        return Results.Conflict(new { error = "Somente contas verificadas podem personalizar o selo." });
    await store.SetVerifiedColorAsync(identity.FriendCode, color, isOwner);
    cachedPublicRoomsJson = null;
    cachedPublicRoomsAt = DateTimeOffset.MinValue;
    return Results.Ok(new { ok = true, verifiedColor = color });
});

app.MapGet("/account/matches", async (HttpContext context) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();

    var matches = await store.GetMatchHistoryAsync(identity.FriendCode, 100);
    return Results.Ok(new
    {
        friendCode = identity.FriendCode,
        total = matches.Count,
        matches
    });
});

app.MapPost("/account/accept-terms", async (HttpContext context, TermsAcceptanceInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    if (!string.Equals((input.Version ?? "").Trim(), termsVersion, StringComparison.Ordinal))
        return Results.Conflict(new { error = "Os termos foram atualizados. Recarregue a página e leia a versão atual." });

    var acceptedAt = await store.AcceptTermsAsync(identity.FriendCode, termsVersion);
    return Results.Ok(new { ok = true, termsAccepted = true, termsVersion, termsAcceptedAt = acceptedAt });
});

app.MapGet("/account/creator-verification", async (HttpContext context) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();

    var profile = await store.FindProfileAsync(identity.FriendCode);
    var verification = await store.GetCreatorVerificationAsync(identity.FriendCode);
    return Results.Ok(new
    {
        verified = profile?.Verified == true,
        creator = profile?.Creator == true,
        code = verification?.Code,
        status = verification?.Status ?? "not_started",
        channelConfirmed = verification?.Status is "awaiting_review" or "approved" or "verified",
        channelUrl = verification?.ChannelUrl,
        createdAt = verification?.CreatedAt,
        lastCheckedAt = verification?.LastCheckedAt,
        verifiedAt = verification?.VerifiedAt
    });
});

app.MapPost("/account/creator-verification/start", async (HttpContext context, CreatorVerificationStartInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();

    var profile = await store.FindProfileAsync(identity.FriendCode);
    if (profile?.Creator == true)
        return Results.Conflict(new { error = "Este perfil já foi aprovado como Criador de Conteúdo." });

    if (!TryBuildYoutubeAboutUrl(input.ChannelUrl, out var channelUrl, out _))
        return Results.BadRequest(new { error = "Informe o link HTTPS do canal do YouTube, por exemplo https://www.youtube.com/@seucanal." });

    var verification = await store.CreateCreatorVerificationAsync(identity.FriendCode);
    if (verification.Status is "awaiting_review" or "approved")
        return Results.Conflict(new { error = "Sua solicitação já está aguardando ou já recebeu análise da equipe." });

    await store.UpdateCreatorVerificationAsync(identity.FriendCode, channelUrl, verification.Status);
    return Results.Ok(new
    {
        code = verification.Code,
        status = verification.Status,
        createdAt = verification.CreatedAt,
        message = "Código exclusivo gerado. Coloque-o na descrição pública do canal e depois clique em Conferir."
    });
});

app.MapPost("/account/creator-verification/submit", async (HttpContext context, CreatorVerificationSubmitInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();

    if (!TryBuildYoutubeAboutUrl(input.ChannelUrl, out var channelUrl, out var aboutUrl))
        return Results.BadRequest(new { error = "Use o link HTTPS do canal do YouTube (@handle, /channel/, /c/ ou /user/)." });

    var profile = await store.FindProfileAsync(identity.FriendCode);
    if (profile?.Creator == true)
        return Results.Ok(new { channelConfirmed = true, status = "approved", message = "Sua solicitação já foi aprovada. Você já é Criador de Conteúdo." });

    var verification = await store.GetCreatorVerificationAsync(identity.FriendCode);
    if (verification is null)
        return Results.Conflict(new { error = "Gere seu código exclusivo antes de conferir o canal." });

    if (verification.Status == "awaiting_review")
        return Results.Ok(new { channelConfirmed = true, status = "awaiting_review", message = "Canal confirmado! Sua solicitação está aguardando a análise da equipe." });

    if (verification.Status == "approved")
        return Results.Ok(new { channelConfirmed = true, status = "approved", message = "Sua solicitação já foi aprovada pela equipe." });

    if (verification.Status == "rejected")
        return Results.Conflict(new { error = "Sua solicitação anterior foi recusada. Gere um novo código para tentar novamente." });

    var check = await CheckYoutubeBioAsync(aboutUrl, verification.Code);
    if (check.Reachable && check.Found)
    {
        var displayName = string.IsNullOrWhiteSpace(profile?.DisplayName)
            ? identity.FriendCode.Split('#')[0]
            : profile.DisplayName;
        var requestResult = await store.CreateCcRequestAsync(new CcRequestInput(
            identity.FriendCode, displayName, channelUrl,
            "Canal do YouTube confirmado pelo código exclusivo do EoUser-BR."));
        if (requestResult == "duplicate")
        {
            await store.UpdateCreatorVerificationAsync(identity.FriendCode, channelUrl, "awaiting_review");
            return Results.Ok(new
            {
                channelConfirmed = true,
                status = "awaiting_review",
                message = "Canal confirmado! Sua solicitação já está na fila. Aguarde a análise da equipe."
            });
        }

        await store.UpdateCreatorVerificationAsync(identity.FriendCode, channelUrl, "awaiting_review");
        return Results.Ok(new
        {
            channelConfirmed = true,
            status = "awaiting_review",
            message = "Canal confirmado! Sua solicitação foi enviada. Agora aguarde a equipe analisar seu pedido de CC."
        });
    }

    var nextStatus = check.Reachable ? "waiting_for_code" : "retry_required";
    await store.UpdateCreatorVerificationAsync(identity.FriendCode, channelUrl, nextStatus);
    return Results.Ok(new
    {
        channelConfirmed = false,
        status = nextStatus,
        message = check.Reachable
            ? "Não encontrei o código na descrição pública desse canal. Confira se o código está lá e tente novamente."
            : "O YouTube não permitiu consultar a página agora. Confira o link e tente novamente."
    });
});

app.MapGet("/account/messages", async (HttpContext context) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    return Results.Ok(await store.GetTeamMessagesAsync(identity.FriendCode, 10));
});

app.MapPost("/account/messages", async (HttpContext context, TeamMessageInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();

    var subject = (input.Subject ?? "").Trim();
    var message = (input.Message ?? "").Trim();
    if (subject.Length is < 3 or > 80 || message.Length is < 5 or > 1200)
        return Results.BadRequest(new { error = "Informe um assunto de 3 a 80 caracteres e uma mensagem de 5 a 1.200 caracteres." });

    var saved = await store.CreateTeamMessageAsync(identity.FriendCode, subject, message);
    if (saved is null)
        return Results.StatusCode(429);

    return Results.Ok(new { ok = true, id = saved.Id, status = saved.Status, message = "Mensagem enviada para a equipe." });
});

app.MapPost("/account/profile", async (HttpContext context, AccountProfileInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();

    var displayName = (input.DisplayName ?? "").Trim();
    if (displayName.Length is < 2 or > 32 ||
        displayName.Any(c => !(char.IsLetterOrDigit(c) || c is ' ' or '_' or '-')))
        return Results.BadRequest(new { error = "Use um nome de 2 a 32 caracteres, com letras, números, espaço, _ ou -." });

    await store.SetAccountDisplayNameAsync(identity.FriendCode, displayName);
    return Results.Ok(new { ok = true, displayName });
});

app.MapPost("/account/room-code", async (HttpContext context, AccountRoomCodeInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();

    var code = (input.RoomCode ?? "").Trim().ToUpperInvariant();
    if (!CustomRoomCodes.Contains(code))
        return Results.BadRequest(new { error = "Escolha um código do catálogo." });

    var account = await store.GetAccountAsync(identity.FriendCode);
    if (!account.CollectedCodes.Contains(code, StringComparer.OrdinalIgnoreCase))
        return Results.Json(new { error = "Você ainda não desbloqueou esse código." }, statusCode: 403);

    var result = await store.UpsertRoomCodeAsync(identity.FriendCode, code);
    if (result == "duplicate")
        return Results.Conflict(new { error = "Esse código já está sendo usado por outro anfitrião. Escolha outro que você desbloqueou." });

    return Results.Ok(new { ok = true, roomCode = code });
});

app.MapGet("/profiles/{friendCode}", async (string friendCode) =>
{
    if (string.IsNullOrWhiteSpace(friendCode) || friendCode.Length > 40)
        return Results.BadRequest(new { error = "Friend Code inválido." });

    var isOwner = string.Equals(friendCode.Trim(), ownerFriendCode, StringComparison.OrdinalIgnoreCase);
    var profile = await store.FindProfileAsync(friendCode);
    var account = await store.GetAccountAsync(friendCode);
    var topPlayers = await store.GetLeaderboardAsync(3);
    var rankIndex = topPlayers.FindIndex(player =>
        string.Equals(player.FriendCode, friendCode.Trim(), StringComparison.OrdinalIgnoreCase));
    return Results.Ok(new
    {
        registered = isOwner || profile is not null,
        rankPosition = rankIndex >= 0 ? rankIndex + 1 : (int?)null,
        matchesPlayed = account.MatchesPlayed,
        level = LevelForMatches(account.MatchesPlayed),
        termsAccepted = string.Equals(account.AcceptedTermsVersion, termsVersion, StringComparison.Ordinal),
        friendCode = profile?.FriendCode ?? friendCode,
        displayName = isOwner ? (string.IsNullOrWhiteSpace(profile?.DisplayName) ? "EoUser" : profile.DisplayName) : (profile?.DisplayName ?? ""),
        verified = isOwner || profile?.Verified == true,
        verifiedColor = profile?.VerifiedColor ?? "gray",
        creator = isOwner || profile?.Creator == true,
        role = isOwner ? "owner" : (profile?.Role ?? "player"),
        tags = profile?.Tags?.Select(tag => new CcPublicTag(tag.Name, tag.Color, tag.Color2)).ToArray()
            ?? Array.Empty<CcPublicTag>()
    });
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


app.MapGet("/cc/dashboard", async (HttpContext context) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    if (!await HasCcAccessAsync(identity.FriendCode)) return Results.StatusCode(403);
    var profile = await store.FindProfileAsync(identity.FriendCode);
    return Results.Ok(new
    {
        friendCode = identity.FriendCode,
        displayName = profile?.DisplayName ?? identity.FriendCode.Split('#')[0],
        verified = string.Equals(identity.FriendCode, ownerFriendCode, StringComparison.OrdinalIgnoreCase) || profile?.Verified == true,
        verifiedColor = profile?.VerifiedColor ?? "gray",
        managedTags = await store.GetCcManagedTagsAsync(identity.FriendCode),
        history = await store.GetCcAuditAsync(identity.FriendCode, 30),
        tagLimitPerPlayer = 5
    });
});

app.MapPost("/cc/verified-color", async (HttpContext context, VerifiedColorInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    if (!await HasCcAccessAsync(identity.FriendCode)) return Results.StatusCode(403);
    var color = (input.Color ?? "").Trim().ToLowerInvariant();
    if (!VerifiedBadgeColors.All.Contains(color))
        return Results.BadRequest(new { error = "Escolha uma cor válida para o selo." });
    var isOwner = string.Equals(identity.FriendCode, ownerFriendCode, StringComparison.OrdinalIgnoreCase);
    var profile = await store.FindProfileAsync(identity.FriendCode);
    if (!isOwner && profile?.Verified != true)
        return Results.Conflict(new { error = "Somente contas verificadas podem personalizar o selo." });
    await store.SetVerifiedColorAsync(identity.FriendCode, color, isOwner);
    return Results.Ok(new { ok = true, verifiedColor = color });
});

app.MapGet("/cc/players", async (HttpContext context, string? q) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    if (!await HasCcAccessAsync(identity.FriendCode)) return Results.StatusCode(403);
    var query = (q ?? "").Trim();
    if (query.Length < 2) return Results.BadRequest(new { error = "Digite pelo menos 2 caracteres para pesquisar." });
    if (query.Length > 40) return Results.BadRequest(new { error = "A pesquisa é muito longa." });
    return Results.Ok(await store.SearchCcPlayersAsync(query));
});

app.MapPost("/cc/tags", async (HttpContext context, CcTagInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    if (!await HasCcAccessAsync(identity.FriendCode)) return Results.StatusCode(403);
    var target = (input.FriendCode ?? "").Trim();
    var name = (input.Name ?? "").Trim();
    var color = (input.Color ?? "mint").Trim().ToLowerInvariant();
    string? color2 = (input.Color2 ?? "null").Trim().ToLowerInvariant();
    if (string.IsNullOrWhiteSpace(color2) || color2 == "null") color2 = null;
    var tagId = (input.TagId ?? "").Trim();
    var colors = new[] { "mint", "white", "red", "blue", "purple", "yellow", "orange", "pink", "cyan", "lime", "teal", "indigo", "magenta", "gold", "gray", "black", "coral", "sky" };
    if (!FriendCode.IsValid(target)) return Results.BadRequest(new { error = "Friend Code inválido." });
    if (name.Length is < 2 or > 20 || name.Any(ch => !(char.IsLetterOrDigit(ch) || ch is ' ' or '_' or '-')))
        return Results.BadRequest(new { error = "A tag deve ter de 2 a 20 caracteres: letras, números, espaço, _ ou -." });
    if (!colors.Contains(color, StringComparer.Ordinal) ||
        (color2 is not null && !colors.Contains(color2, StringComparer.Ordinal)))
        return Results.BadRequest(new { error = "Escolha uma ou duas cores disponíveis." });
    if (tagId.Length > 40) return Results.BadRequest(new { error = "Identificador de tag inválido." });

    var actorProfile = await store.FindProfileAsync(identity.FriendCode);
    var actorName = string.IsNullOrWhiteSpace(actorProfile?.DisplayName) ? identity.FriendCode.Split('#')[0] : actorProfile.DisplayName;
    var result = await store.UpsertCcTagAsync(identity.FriendCode, actorName, target, name, color, color2, tagId);
    if (result == "saved")
    {
        cachedPublicRoomsJson = null;
        cachedPublicRoomsAt = DateTimeOffset.MinValue;
    }
    return result switch
    {
        "forbidden" => Results.StatusCode(403),
        "notfound" => Results.NotFound(new { error = "A tag que você tentou editar não foi encontrada." }),
        "limit" => Results.Conflict(new { error = "Você já atingiu o limite de 5 tags suas para esse jogador." }),
        _ => Results.Ok(new { ok = true, message = "Tag salva com sucesso." })
    };
});

app.MapPost("/cc/tags/delete", async (HttpContext context, CcTagDeleteInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(GetBearer(context));
    if (identity is null) return Results.Unauthorized();
    if (!await HasCcAccessAsync(identity.FriendCode)) return Results.StatusCode(403);
    var target = (input.FriendCode ?? "").Trim();
    var tagId = (input.TagId ?? "").Trim();
    if (!FriendCode.IsValid(target) || string.IsNullOrWhiteSpace(tagId) || tagId.Length > 40)
        return Results.BadRequest(new { error = "Jogador ou tag inválidos." });
    var removed = await store.RemoveCcTagAsync(identity.FriendCode, target, tagId);
    if (removed)
    {
        cachedPublicRoomsJson = null;
        cachedPublicRoomsAt = DateTimeOffset.MinValue;
    }
    return removed ? Results.Ok(new { ok = true }) : Results.NotFound(new { error = "Tag não encontrada ou não pertence a você." });
});

app.MapPost("/admin/login", async (AdminLoginInput input) =>
{
    var identity = await ResolveSiteIdentityAsync(input.IdentityToken);
    if (identity is null || !string.Equals(identity.FriendCode, ownerFriendCode, StringComparison.OrdinalIgnoreCase))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(input.Password) || input.Password.Length > 256)
        return Results.Unauthorized();

    // Empostor marks its admin session cookie as Secure. Because this API reaches
    // Empostor over loopback HTTP, CookieContainer withholds that cookie.
    // Capture Set-Cookie and explicitly forward the opaque session cookie.
    var handler = new HttpClientHandler
    {
        UseCookies = false,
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
        var setCookies = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values
            : Array.Empty<string>();
        var adminCookie = setCookies
            .Select(value => value.Split(';', 2)[0].Trim())
            .FirstOrDefault(value => value.StartsWith("empostor_admin=", StringComparison.Ordinal));

        if (string.IsNullOrWhiteSpace(adminCookie) || adminCookie.EndsWith("=", StringComparison.Ordinal))
        {
            client.Dispose();
            return Results.Unauthorized();
        }

        client.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", adminCookie);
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

app.MapGet("/admin/status", (Func<HttpContext, Task<IResult>>)(context => Forward(context, "api/admin/status", HttpMethod.Get)));
app.MapGet("/admin/games", (Func<HttpContext, Task<IResult>>)(context => Forward(context, "api/admin/games", HttpMethod.Get)));
app.MapGet("/admin/clients", (Func<HttpContext, Task<IResult>>)(context => Forward(context, "api/admin/clients", HttpMethod.Get)));
app.MapGet("/admin/bans", (Func<HttpContext, Task<IResult>>)(context => Forward(context, "api/admin/bans", HttpMethod.Get)));
app.MapGet("/admin/reports", (Func<HttpContext, Task<IResult>>)(context => Forward(context, "api/admin/reports", HttpMethod.Get)));
app.MapGet("/admin/cc-requests", async (HttpContext context) =>
    GetSession(context) is null ? Results.Unauthorized() : Results.Ok(await store.GetCcRequestsAsync()));
app.MapGet("/admin/profiles", async (HttpContext context) =>
    GetSession(context) is null ? Results.Unauthorized() : Results.Ok(await store.GetProfilesAsync()));
app.MapGet("/admin/messages", async (HttpContext context) =>
    GetSession(context) is null ? Results.Unauthorized() : Results.Ok(await store.GetAllTeamMessagesAsync(200)));
app.MapPost("/admin/messages/{id}/read", async (HttpContext context, string id) =>
{
    if (GetSession(context) is null) return Results.Unauthorized();
    var changed = await store.MarkTeamMessageReadAsync(id);
    return changed ? Results.Ok(new { ok = true }) : Results.NotFound(new { error = "Mensagem não encontrada." });
});

app.MapGet("/admin/room-codes", async (HttpContext context) =>
    GetSession(context) is null ? Results.Unauthorized() : Results.Ok(await store.GetRoomCodesAsync()));

app.MapPost("/admin/room-codes", async (HttpContext context, RoomCodeInput input) =>
{
    if (GetSession(context) is null) return Results.Unauthorized();
    if (!FriendCode.IsValid(input.FriendCode))
        return Results.BadRequest(new { error = "Friend Code inválido." });
    var code = (input.RoomCode ?? "").Trim().ToUpperInvariant();
    if (!CustomRoomCodes.Contains(code))
        return Results.BadRequest(new { error = "Escolha um dos 30 códigos disponíveis no catálogo." });
    var result = await store.UpsertRoomCodeAsync(input.FriendCode.Trim(), code);
    if (result == "duplicate") return Results.Conflict(new { error = "Esse código já está atribuído a outro jogador." });
    return Results.Ok(new { ok = true, message = "Código personalizado salvo. Ele será aplicado quando esse jogador criar uma sala." });
});

app.MapPost("/admin/room-codes/delete", async (HttpContext context, RoomCodeDeleteInput input) =>
{
    if (GetSession(context) is null) return Results.Unauthorized();
    var removed = await store.RemoveRoomCodeAsync(input.FriendCode);
    return Results.Ok(new { ok = true, removed });
});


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

app.MapPost("/admin/profiles/verified-color", async (HttpContext context, ProfileVerifiedColorInput input) =>
{
    if (GetSession(context) is null) return Results.Unauthorized();
    var friendCode = (input.FriendCode ?? "").Trim();
    var color = (input.Color ?? "").Trim().ToLowerInvariant();
    if (!FriendCode.IsValid(friendCode) || !VerifiedBadgeColors.All.Contains(color))
        return Results.BadRequest(new { error = "Friend Code ou cor inválidos." });
    var isOwner = string.Equals(friendCode, ownerFriendCode, StringComparison.OrdinalIgnoreCase);
    var profile = await store.FindProfileAsync(friendCode);
    if (!isOwner && profile?.Verified != true)
        return Results.Conflict(new { error = "Esse perfil não possui verificação ativa." });
    await store.SetVerifiedColorAsync(friendCode, color, isOwner);
    return Results.Ok(new { ok = true, verifiedColor = color });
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

SiteIdentitySession? GetSiteIdentity(string? token)
{
    if (string.IsNullOrWhiteSpace(token) || !siteIdentities.TryGetValue(token, out var identity))
        return null;
    if (identity.ExpiresAt <= DateTimeOffset.UtcNow)
    {
        siteIdentities.TryRemove(token, out _);
        return null;
    }
    return identity;
}

async Task<SiteIdentitySession?> ResolveSiteIdentityAsync(string? token)
{
    var localIdentity = GetSiteIdentity(token);
    if (localIdentity is not null) return localIdentity;
    if (string.IsNullOrWhiteSpace(token) || token.Length > 8192 ||
        string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(supabasePublishableKey))
        return null;

    try
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"{supabaseUrl.TrimEnd('/')}/rest/v1/eouser_site_identities?select=friend_code&limit=1");
        request.Headers.Add("apikey", supabasePublishableKey);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = await supabaseHttp.SendAsync(request);
        if (!response.IsSuccessStatusCode) return null;

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (document.RootElement.ValueKind != JsonValueKind.Array ||
            document.RootElement.GetArrayLength() == 0)
            return null;

        var first = document.RootElement[0];
        if (!first.TryGetProperty("friend_code", out var codeElement))
            return null;

        var friendCode = codeElement.GetString()?.Trim() ?? "";
        if (!FriendCode.IsValid(friendCode)) return null;

        return new SiteIdentitySession(friendCode, DateTimeOffset.UtcNow.AddMinutes(5));
    }
    catch
    {
        return null;
    }
}

async Task<bool> HasCcAccessAsync(string friendCode)
{
    if (string.Equals(friendCode, ownerFriendCode, StringComparison.OrdinalIgnoreCase)) return true;
    var profile = await store.FindProfileAsync(friendCode);
    return profile?.Creator == true;
}

int LevelForMatches(int matchesPlayed) =>
    Math.Clamp(Math.Max(0, matchesPlayed) / 5 + 1, 1, 100);

bool TryBuildYoutubeAboutUrl(string? rawUrl, out string channelUrl, out string aboutUrl)
{
    channelUrl = "";
    aboutUrl = "";
    if (!Uri.TryCreate(rawUrl?.Trim(), UriKind.Absolute, out var uri) ||
        !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
        !uri.IsDefaultPort ||
        uri.UserInfo.Length > 0 ||
        !(string.Equals(uri.Host, "youtube.com", StringComparison.OrdinalIgnoreCase) ||
          string.Equals(uri.Host, "www.youtube.com", StringComparison.OrdinalIgnoreCase) ||
          string.Equals(uri.Host, "m.youtube.com", StringComparison.OrdinalIgnoreCase)))
        return false;

    var path = uri.AbsolutePath.TrimEnd('/');
    if (path.EndsWith("/about", StringComparison.OrdinalIgnoreCase))
        path = path[..^6];

    var supported = path.StartsWith("/@", StringComparison.Ordinal) ||
        path.StartsWith("/channel/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/c/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/user/", StringComparison.OrdinalIgnoreCase);
    if (!supported || path.Length < 3 || path.Contains("..", StringComparison.Ordinal))
        return false;

    channelUrl = "https://www.youtube.com" + path;
    aboutUrl = channelUrl + "/about?hl=en";
    return true;
}

async Task<(bool Reachable, bool Found)> CheckYoutubeBioAsync(string aboutUrl, string code)
{
    try
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; EoUserBR-ChannelCheck/1.0)");
        using var response = await client.GetAsync(aboutUrl);
        if (!response.IsSuccessStatusCode) return (false, false);
        var html = await response.Content.ReadAsStringAsync();
        return (true, html.Contains(code, StringComparison.OrdinalIgnoreCase));
    }
    catch
    {
        return (false, false);
    }
}

bool FixedEquals(string expected, string actual)
{
    if (expected.Length != actual.Length) return false;
    return CryptographicOperations.FixedTimeEquals(
        Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual));
}

bool VerifyInternalSignature(string canonical, long timestamp, string signature)
{
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    if (ticketSecret.Length < 32 || timestamp < now - 300 || timestamp > now + 60)
        return false;

    var expected = Convert.ToHexString(HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(ticketSecret), Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    return FixedEquals(expected, (signature ?? "").ToLowerInvariant());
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
internal sealed record PendingTicket(string FriendCode, DateTimeOffset ExpiresAt);
internal sealed record SiteIdentitySession(string FriendCode, DateTimeOffset ExpiresAt);
internal sealed record TicketInput(string Token, string FriendCode, long ExpiresAt, string Signature);
internal sealed record TicketExchangeInput(string Ticket);

internal sealed record CommunityOpenRoomInput(string? LobbyCode, int MaxPlayers);
internal sealed record CommunityConfirmInput(bool Joined);
internal sealed record CommunityChatInput(string? Message);
internal sealed record CommunityReportInput(string? MessageId, string? Reason);
internal sealed record CommunityModerationInput(string? TargetFriendCode, string? Reason, int Minutes, string? MessageId);
internal sealed record CommunityModeratorInput(string? FriendCode, bool Enabled);

internal sealed record AccountProfileInput(string? DisplayName);
internal sealed record AccountRoomCodeInput(string? RoomCode);
internal sealed record TermsAcceptanceInput(string? Version);
internal sealed record CreatorVerificationStartInput(string? ChannelUrl);
internal sealed record CreatorVerificationSubmitInput(string? ChannelUrl);
internal sealed record TeamMessageInput(string? Subject, string? Message);
internal sealed record SignedMatchInput(string FriendCode, string MatchId, string GameCode, long Timestamp, string Signature);
internal sealed record SignedMatchHistoryInput(MatchHistoryEntry? Match, long Timestamp, string Signature);
internal sealed class MatchHistoryEntry
{
    public MatchHistoryEntry() { }
    public string MatchId { get; set; } = "";
    public string GameCode { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset EndedAt { get; set; }
    public int DurationSeconds { get; set; }
    public int XpEarned { get; set; } = 20;
    public List<MatchHistoryPlayer> Players { get; set; } = new();
    public List<MatchHistoryKill> Kills { get; set; } = new();
}
internal sealed record MatchHistoryPlayer(string FriendCode, string DisplayName, string Role, bool? IsAliveAtEnd);
internal sealed record MatchHistoryKill(string KillerFriendCode, string KillerName, string VictimFriendCode, string VictimName, DateTimeOffset At);
internal sealed record SignedCodeCollectionInput(string FriendCode, string Code, long Timestamp, string Signature);
internal sealed record AdminLoginInput(string? IdentityToken, string? Password);
internal sealed record RoomCodeInput(string FriendCode, string RoomCode);
internal sealed record RoomCodeDeleteInput(string FriendCode);
internal sealed record CcRequestInput(string? FriendCode, string? DisplayName, string? ChannelUrl, string? Description);
internal sealed record CcTagInput(string? FriendCode, string? Name, string? Color, string? Color2, string? TagId);
internal sealed record CcTagDeleteInput(string? FriendCode, string? TagId);
internal sealed record CcPublicTag(string Name, string Color, string? Color2);
internal sealed record CcPlayerSearchResult(string FriendCode, string DisplayName, bool Verified, string VerifiedColor, bool Creator, string Role, IReadOnlyList<CcPublicTag> Tags);
internal sealed record CcManagedTag(string Id, string FriendCode, string DisplayName, string Name, string Color, string? Color2, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
internal sealed record MatchCodeReward(string MatchId, string Code, string Name, string Category, int ChancePercent, DateTimeOffset AwardedAt);
internal sealed record CcAuditView(string Id, string Action, string FriendCode, string TagName, DateTimeOffset At);
internal sealed record ProfileStatusInput(string FriendCode, string Field, bool Enabled);
internal sealed record VerifiedColorInput(string Color);
internal sealed record ProfileVerifiedColorInput(string FriendCode, string Color);

internal static class VerifiedBadgeColors
{
    public static readonly HashSet<string> All = new(StringComparer.Ordinal)
    {
        "gray", "mint", "white", "red", "blue", "purple", "yellow", "orange", "pink",
        "cyan", "lime", "teal", "indigo", "magenta", "gold", "black", "coral", "sky"
    };
}
internal sealed record BroadcastInput(string Message);
internal sealed record GameMessageInput(string GameCode, string Message);
internal sealed record KickInput(int ClientId, string? Reason);
internal sealed record BanFriendCodeInput(string FriendCode, string? Reason, string? Duration);
internal sealed record UnbanInput(string Value);
internal sealed record EndGameInput(string GameCode, string? Reason);
internal sealed record PublicGameInput(string GameCode, bool IsPublic);
internal sealed record RestartInput(string? Message);

internal sealed record RoomCodeDefinition(string Code, string Name, string Category, int Tier);
internal sealed record RoomCodeChance(string Category, int ChancePercent);

internal static class CustomRoomCodes
{
    public static readonly IReadOnlyList<RoomCodeDefinition> All = new[]
    {
        new RoomCodeDefinition("MINE", "Mine", "Fácil", 1),
        new RoomCodeDefinition("STAR", "Star", "Fácil", 1),
        new RoomCodeDefinition("CREW", "Crewmate", "Fácil", 1),
        new RoomCodeDefinition("TASK", "Tasks", "Fácil", 1),
        new RoomCodeDefinition("PIZZAA", "Pizza", "Fácil", 1),

        new RoomCodeDefinition("EOUSER", "EoUser", "Médio", 2),
        new RoomCodeDefinition("AMNGUS", "Among Us", "Médio", 2),
        new RoomCodeDefinition("PETS", "Pets", "Médio", 2),
        new RoomCodeDefinition("MIRAHQ", "Mira HQ", "Médio", 2),
        new RoomCodeDefinition("POLUSS", "Polus", "Médio", 2),

        new RoomCodeDefinition("VENT", "Vent", "Difícil", 3),
        new RoomCodeDefinition("SABO", "Sabotage", "Difícil", 3),
        new RoomCodeDefinition("IMPO", "Impostor", "Difícil", 3),
        new RoomCodeDefinition("SKELDD", "The Skeld", "Difícil", 3),
        new RoomCodeDefinition("AIRSHP", "Airship", "Difícil", 3),

        new RoomCodeDefinition("GHOSTS", "Ghost", "Insano", 4),
        new RoomCodeDefinition("HIDDEN", "Hidden", "Insano", 4),
        new RoomCodeDefinition("SUSSSY", "Sus", "Insano", 4),
        new RoomCodeDefinition("TASKER", "Tasker", "Insano", 4),
        new RoomCodeDefinition("IMPOST", "Impost", "Insano", 4),

        new RoomCodeDefinition("ABYSSS", "Abyss", "Mega Insano", 5),
        new RoomCodeDefinition("GLITCH", "Glitch", "Mega Insano", 5),
        new RoomCodeDefinition("CHAOSS", "Chaos", "Mega Insano", 5),
        new RoomCodeDefinition("CURSED", "Cursed", "Mega Insano", 5),

        new RoomCodeDefinition("LEGEND", "Legend", "Ultra", 6),
        new RoomCodeDefinition("MYTHIC", "Mythic", "Ultra", 6),
        new RoomCodeDefinition("PHNTOM", "Phantom", "Ultra", 6),

        new RoomCodeDefinition("ENIGMA", "Enigma", "????", 7),
        new RoomCodeDefinition("SECRET", "Secret", "????", 7),
        new RoomCodeDefinition("VOID", "Void", "????", 7)
    };

    public static readonly IReadOnlyList<RoomCodeChance> Chances = new[]
    {
        new RoomCodeChance("Fácil", 40),
        new RoomCodeChance("Médio", 25),
        new RoomCodeChance("Difícil", 15),
        new RoomCodeChance("Insano", 10),
        new RoomCodeChance("Mega Insano", 6),
        new RoomCodeChance("Ultra", 3),
        new RoomCodeChance("????", 1)
    };

    public static MatchCodeReward? RollReward(string matchId, IReadOnlyCollection<string> collectedCodes)
    {
        var available = All.GroupBy(item => item.Category)
            .Select(group => new
            {
                Category = group.Key,
                ChancePercent = Chances.First(item => item.Category == group.Key).ChancePercent,
                Codes = group.Where(item => !collectedCodes.Contains(item.Code, StringComparer.OrdinalIgnoreCase)).ToList()
            })
            .Where(group => group.Codes.Count > 0 && group.ChancePercent > 0)
            .ToList();

        var totalChance = available.Sum(group => group.ChancePercent);
        if (totalChance <= 0) return null;
        var roll = RandomNumberGenerator.GetInt32(totalChance);
        foreach (var group in available)
        {
            if (roll < group.ChancePercent)
            {
                var code = group.Codes[RandomNumberGenerator.GetInt32(group.Codes.Count)];
                return new MatchCodeReward(matchId, code.Code, code.Name, code.Category,
                    group.ChancePercent, DateTimeOffset.UtcNow);
            }
            roll -= group.ChancePercent;
        }
        return null;
    }

    public static bool Contains(string code) =>
        All.Any(item => string.Equals(item.Code, code, StringComparison.OrdinalIgnoreCase));
}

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
    public static string? String(JsonObject root, params string[] names)
    {
        foreach (var pair in root)
        {
            if (!names.Contains(pair.Key, StringComparer.OrdinalIgnoreCase) || pair.Value is null)
                continue;
            try { return pair.Value.GetValue<string>(); }
            catch { return pair.Value.ToString(); }
        }
        return null;
    }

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

internal sealed class RoomCodeMapping
{
    public RoomCodeMapping() { }
    public string FriendCode { get; set; } = "";
    public string RoomCode { get; set; } = "";
}

internal sealed class SiteAccount
{
    public SiteAccount() { }
    public string FriendCode { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public int MatchesPlayed { get; set; }
    public List<string> MatchIds { get; set; } = new();
    public List<string> CollectedCodes { get; set; } = new();
    public List<MatchCodeReward> RecentCodeRewards { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastPlayedAt { get; set; }
    public string? AcceptedTermsVersion { get; set; }
    public DateTimeOffset? TermsAcceptedAt { get; set; }
}

internal sealed class SiteProfile
{
    public SiteProfile() { }
    public string FriendCode { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool Verified { get; set; }
    public string VerifiedColor { get; set; } = "gray";
    public bool Creator { get; set; }
    public string Role { get; set; } = "player";
    public List<ProfileTag> Tags { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

internal sealed class CreatorVerificationRequest
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FriendCode { get; set; } = "";
    public string Code { get; set; } = "";
    public string ChannelUrl { get; set; } = "";
    public string Status { get; set; } = "code_created";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastCheckedAt { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
}

internal sealed class TeamMessageRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FriendCode { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Message { get; set; } = "";
    public string Status { get; set; } = "new";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

internal sealed class ProfileTag
{
    public ProfileTag() { }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Color { get; set; } = "mint";
    public string? Color2 { get; set; }
    public string CreatedBy { get; set; } = "";
    public string CreatedByName { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

internal sealed class CcAuditEntry
{
    public CcAuditEntry() { }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string CreatorFriendCode { get; set; } = "";
    public string TargetFriendCode { get; set; } = "";
    public string Action { get; set; } = "";
    public string TagName { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

internal sealed class CcRequest
{
    public CcRequest() { }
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
    private readonly string _roomCodesPath;
    private readonly string _accountsPath;
    private readonly string _creatorVerificationsPath;
    private readonly string _teamMessagesPath;
    private readonly string _ccAuditPath;
    private readonly string _matchHistoryPath;
    private readonly string _ownerFriendCode;
    private readonly JsonSerializerOptions _json;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SiteStore(string directory, string ownerFriendCode, JsonSerializerOptions json)
    {
        _profilesPath = Path.Combine(directory, "profiles.json");
        _requestsPath = Path.Combine(directory, "cc-requests.json");
        _roomCodesPath = Path.Combine(directory, "room-codes.json");
        _accountsPath = Path.Combine(directory, "accounts.json");
        _creatorVerificationsPath = Path.Combine(directory, "creator-verifications.json");
        _teamMessagesPath = Path.Combine(directory, "team-messages.json");
        _ccAuditPath = Path.Combine(directory, "cc-audit.json");
        _matchHistoryPath = Path.Combine(directory, "match-history.json");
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

    public async Task<List<RoomCodeMapping>> GetRoomCodesAsync()
    {
        await _gate.WaitAsync();
        try { return await ReadListAsync<RoomCodeMapping>(_roomCodesPath); }
        finally { _gate.Release(); }
    }

    public async Task<string?> GetAssignedRoomCodeAsync(string friendCode)
    {
        await _gate.WaitAsync();
        try
        {
            var mappings = await ReadListAsync<RoomCodeMapping>(_roomCodesPath);
            return mappings.FirstOrDefault(mapping =>
                string.Equals(mapping.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase))?.RoomCode;
        }
        finally { _gate.Release(); }
    }

    public async Task<SiteAccount> GetAccountAsync(string friendCode)
    {
        await _gate.WaitAsync();
        try
        {
            var accounts = await ReadListAsync<SiteAccount>(_accountsPath);
            var account = accounts.FirstOrDefault(a =>
                string.Equals(a.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase));
            if (account is null)
            {
                account = new SiteAccount { FriendCode = friendCode, DisplayName = friendCode.Split('#')[0] };
                accounts.Add(account);
                await WriteListAsync(_accountsPath, accounts);
            }
            return account;
        }
        finally { _gate.Release(); }
    }

    public async Task<DateTimeOffset> AcceptTermsAsync(string friendCode, string version)
    {
        await _gate.WaitAsync();
        try
        {
            var accounts = await ReadListAsync<SiteAccount>(_accountsPath);
            var account = accounts.FirstOrDefault(a =>
                string.Equals(a.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase));
            if (account is null)
            {
                account = new SiteAccount { FriendCode = friendCode, DisplayName = friendCode.Split('#')[0] };
                accounts.Add(account);
            }

            account.AcceptedTermsVersion = version;
            account.TermsAcceptedAt = DateTimeOffset.UtcNow;
            await WriteListAsync(_accountsPath, accounts);
            return account.TermsAcceptedAt.Value;
        }
        finally { _gate.Release(); }
    }

    public async Task SetAccountDisplayNameAsync(string friendCode, string displayName)
    {
        await _gate.WaitAsync();
        try
        {
            var accounts = await ReadListAsync<SiteAccount>(_accountsPath);
            var account = accounts.FirstOrDefault(a =>
                string.Equals(a.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase));
            if (account is null)
            {
                account = new SiteAccount { FriendCode = friendCode };
                accounts.Add(account);
            }
            account.DisplayName = displayName;
            await WriteListAsync(_accountsPath, accounts);
        }
        finally { _gate.Release(); }
    }

    public async Task<MatchCodeReward?> RecordMatchAsync(string friendCode, string matchId, string gameCode)
    {
        await _gate.WaitAsync();
        try
        {
            var accounts = await ReadListAsync<SiteAccount>(_accountsPath);
            var account = accounts.FirstOrDefault(a =>
                string.Equals(a.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase));
            if (account is null)
            {
                account = new SiteAccount { FriendCode = friendCode, DisplayName = friendCode.Split('#')[0] };
                accounts.Add(account);
            }

            account.MatchIds ??= new List<string>();
            account.CollectedCodes ??= new List<string>();
            account.RecentCodeRewards ??= new List<MatchCodeReward>();
            if (account.MatchIds.Contains(matchId, StringComparer.Ordinal))
                return account.RecentCodeRewards.FirstOrDefault(reward =>
                    string.Equals(reward.MatchId, matchId, StringComparison.Ordinal));

            account.MatchIds.Add(matchId);
            account.MatchesPlayed = account.MatchIds.Count;
            account.LastPlayedAt = DateTimeOffset.UtcNow;

            var reward = CustomRoomCodes.RollReward(matchId, account.CollectedCodes);
            if (reward is not null)
            {
                account.CollectedCodes.Add(reward.Code);
                account.RecentCodeRewards.Add(reward);
                if (account.RecentCodeRewards.Count > 25)
                    account.RecentCodeRewards.RemoveRange(0, account.RecentCodeRewards.Count - 25);
            }

            await WriteListAsync(_accountsPath, accounts);
            return reward;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> RecordMatchHistoryAsync(MatchHistoryEntry match)
    {
        await _gate.WaitAsync();
        try
        {
            var history = await ReadListAsync<MatchHistoryEntry>(_matchHistoryPath);
            if (history.Any(item => string.Equals(item.MatchId, match.MatchId, StringComparison.Ordinal)))
                return false;

            match.XpEarned = 20;
            match.DurationSeconds = (int)Math.Clamp((match.EndedAt - match.StartedAt).TotalSeconds, 0, 86400);
            match.Players ??= new List<MatchHistoryPlayer>();
            match.Kills ??= new List<MatchHistoryKill>();
            history.Add(match);
            if (history.Count > 5000)
                history = history.OrderByDescending(item => item.EndedAt).Take(5000).ToList();

            await WriteListAsync(_matchHistoryPath, history);
            return true;
        }
        finally { _gate.Release(); }
    }

    public async Task<List<MatchHistoryEntry>> GetMatchHistoryAsync(string friendCode, int limit)
    {
        await _gate.WaitAsync();
        try
        {
            var history = await ReadListAsync<MatchHistoryEntry>(_matchHistoryPath);
            return history
                .Where(match => (match.Players ?? new List<MatchHistoryPlayer>())
                    .Any(player => string.Equals(player.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(match => match.EndedAt)
                .Take(Math.Clamp(limit, 1, 100))
                .ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> CollectRoomCodeAsync(string friendCode, string code)
    {
        await _gate.WaitAsync();
        try
        {
            var accounts = await ReadListAsync<SiteAccount>(_accountsPath);
            var account = accounts.FirstOrDefault(a =>
                string.Equals(a.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase));
            if (account is null)
            {
                account = new SiteAccount { FriendCode = friendCode, DisplayName = friendCode.Split('#')[0] };
                accounts.Add(account);
            }
            if (account.CollectedCodes.Contains(code, StringComparer.OrdinalIgnoreCase))
                return false;

            account.CollectedCodes.Add(code);
            await WriteListAsync(_accountsPath, accounts);
            return true;
        }
        finally { _gate.Release(); }
    }

    public async Task<string> UpsertRoomCodeAsync(string friendCode, string roomCode)
    {
        await _gate.WaitAsync();
        try
        {
            var mappings = await ReadListAsync<RoomCodeMapping>(_roomCodesPath);
            if (mappings.Any(m => !string.Equals(m.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase)
                && string.Equals(m.RoomCode, roomCode, StringComparison.OrdinalIgnoreCase)))
                return "duplicate";

            var existing = mappings.FirstOrDefault(m =>
                string.Equals(m.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
                mappings.Add(new RoomCodeMapping { FriendCode = friendCode, RoomCode = roomCode });
            else
                existing.RoomCode = roomCode;

            await WriteListAsync(_roomCodesPath, mappings);
            return "saved";
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> RemoveRoomCodeAsync(string friendCode)
    {
        await _gate.WaitAsync();
        try
        {
            var mappings = await ReadListAsync<RoomCodeMapping>(_roomCodesPath);
            var removed = mappings.RemoveAll(m =>
                string.Equals(m.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) await WriteListAsync(_roomCodesPath, mappings);
            return removed;
        }
        finally { _gate.Release(); }
    }


    public async Task<List<CcManagedTag>> GetCcManagedTagsAsync(string creatorFriendCode)
    {
        await _gate.WaitAsync();
        try
        {
            var profiles = await LoadProfilesLockedAsync();
            return profiles.SelectMany(profile => (profile.Tags ?? new List<ProfileTag>())
                    .Where(tag => string.Equals(tag.CreatedBy, creatorFriendCode, StringComparison.OrdinalIgnoreCase))
                    .Select(tag => new CcManagedTag(tag.Id, profile.FriendCode,
                        string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.FriendCode.Split('#')[0] : profile.DisplayName,
                        tag.Name, tag.Color, tag.Color2, tag.CreatedAt, tag.UpdatedAt)))
                .OrderByDescending(tag => tag.UpdatedAt).ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task<List<CcAuditView>> GetCcAuditAsync(string creatorFriendCode, int limit)
    {
        await _gate.WaitAsync();
        try
        {
            var entries = await ReadListAsync<CcAuditEntry>(_ccAuditPath);
            return entries.Where(item => string.Equals(item.CreatorFriendCode, creatorFriendCode, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => item.At).Take(Math.Clamp(limit, 1, 100))
                .Select(item => new CcAuditView(item.Id, item.Action, item.TargetFriendCode, item.TagName, item.At)).ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task<List<CcPlayerSearchResult>> SearchCcPlayersAsync(string query)
    {
        await _gate.WaitAsync();
        try
        {
            var profiles = await LoadProfilesLockedAsync();
            var accounts = await ReadListAsync<SiteAccount>(_accountsPath);
            var results = new List<CcPlayerSearchResult>();
            foreach (var profile in profiles)
            {
                profile.Tags ??= new List<ProfileTag>();
                var account = accounts.FirstOrDefault(item => string.Equals(item.FriendCode, profile.FriendCode, StringComparison.OrdinalIgnoreCase));
                var displayName = !string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.DisplayName :
                    (!string.IsNullOrWhiteSpace(account?.DisplayName) ? account.DisplayName : profile.FriendCode.Split('#')[0]);
                if (!profile.FriendCode.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !displayName.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                results.Add(new CcPlayerSearchResult(profile.FriendCode, displayName, profile.Verified, profile.VerifiedColor ?? "gray", profile.Creator,
                    profile.Role, profile.Tags.Select(tag => new CcPublicTag(tag.Name, tag.Color, tag.Color2)).ToArray()));
            }
            foreach (var account in accounts)
            {
                if (results.Any(item => string.Equals(item.FriendCode, account.FriendCode, StringComparison.OrdinalIgnoreCase))) continue;
                var displayName = string.IsNullOrWhiteSpace(account.DisplayName) ? account.FriendCode.Split('#')[0] : account.DisplayName;
                if (!account.FriendCode.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !displayName.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                results.Add(new CcPlayerSearchResult(account.FriendCode, displayName, false, "gray", false, "player", Array.Empty<CcPublicTag>()));
            }
            return results.OrderBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase).Take(30).ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task<string> UpsertCcTagAsync(string creatorFriendCode, string creatorName, string targetFriendCode,
        string name, string color, string? color2, string tagId)
    {
        await _gate.WaitAsync();
        try
        {
            var profiles = await LoadProfilesLockedAsync();
            var profile = profiles.FirstOrDefault(item => string.Equals(item.FriendCode, targetFriendCode, StringComparison.OrdinalIgnoreCase));
            if (profile is null)
            {
                profile = new SiteProfile { FriendCode = targetFriendCode, DisplayName = targetFriendCode.Split('#')[0] };
                profiles.Add(profile);
            }
            profile.Tags ??= new List<ProfileTag>();
            var ownTags = profile.Tags.Where(tag => string.Equals(tag.CreatedBy, creatorFriendCode, StringComparison.OrdinalIgnoreCase)).ToList();
            ProfileTag? existing = null;
            if (!string.IsNullOrWhiteSpace(tagId))
            {
                existing = profile.Tags.FirstOrDefault(tag => string.Equals(tag.Id, tagId, StringComparison.Ordinal));
                if (existing is null) return "notfound";
                if (!string.Equals(existing.CreatedBy, creatorFriendCode, StringComparison.OrdinalIgnoreCase)) return "forbidden";
            }
            else
            {
                existing = ownTags.FirstOrDefault(tag => string.Equals(tag.Name, name, StringComparison.OrdinalIgnoreCase));
                if (existing is null && ownTags.Count >= 5) return "limit";
                if (existing is null && profile.Tags.Count >= 10) return "limit";
            }

            var now = DateTimeOffset.UtcNow;
            var action = existing is null ? "created" : "updated";
            if (existing is null)
            {
                existing = new ProfileTag { Name = name, Color = color, Color2 = color2, CreatedBy = creatorFriendCode, CreatedByName = creatorName, CreatedAt = now, UpdatedAt = now };
                profile.Tags.Add(existing);
            }
            else
            {
                existing.Name = name; existing.Color = color; existing.Color2 = color2; existing.CreatedByName = creatorName; existing.UpdatedAt = now;
            }
            await WriteListAsync(_profilesPath, profiles);
            await AppendCcAuditLockedAsync(new CcAuditEntry { CreatorFriendCode = creatorFriendCode, TargetFriendCode = targetFriendCode, Action = action, TagName = name, At = now });
            return "saved";
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> RemoveCcTagAsync(string creatorFriendCode, string targetFriendCode, string tagId)
    {
        await _gate.WaitAsync();
        try
        {
            var profiles = await LoadProfilesLockedAsync();
            var profile = profiles.FirstOrDefault(item => string.Equals(item.FriendCode, targetFriendCode, StringComparison.OrdinalIgnoreCase));
            if (profile is null) return false;
            profile.Tags ??= new List<ProfileTag>();
            var tag = profile.Tags.FirstOrDefault(item => string.Equals(item.Id, tagId, StringComparison.Ordinal));
            if (tag is null || !string.Equals(tag.CreatedBy, creatorFriendCode, StringComparison.OrdinalIgnoreCase)) return false;
            profile.Tags.Remove(tag);
            await WriteListAsync(_profilesPath, profiles);
            await AppendCcAuditLockedAsync(new CcAuditEntry { CreatorFriendCode = creatorFriendCode, TargetFriendCode = targetFriendCode, Action = "removed", TagName = tag.Name, At = DateTimeOffset.UtcNow });
            return true;
        }
        finally { _gate.Release(); }
    }

    private async Task AppendCcAuditLockedAsync(CcAuditEntry entry)
    {
        var items = await ReadListAsync<CcAuditEntry>(_ccAuditPath);
        items.Add(entry);
        if (items.Count > 1000) items = items.Skip(items.Count - 1000).ToList();
        await WriteListAsync(_ccAuditPath, items);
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
                // Creator approval and channel ownership verification are separate checks.
                if (profile.Role == "player") profile.Role = "creator";
                if (string.IsNullOrWhiteSpace(profile.DisplayName)) profile.DisplayName = item.DisplayName;
                await WriteListAsync(_profilesPath, profiles);
            }

            var verifications = await ReadListAsync<CreatorVerificationRequest>(_creatorVerificationsPath);
            var latestVerification = verifications
                .Where(entry => string.Equals(entry.FriendCode, item.FriendCode, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(entry => entry.CreatedAt)
                .FirstOrDefault();
            if (latestVerification is not null && latestVerification.Status == "awaiting_review")
            {
                latestVerification.Status = approve ? "approved" : "rejected";
                await WriteListAsync(_creatorVerificationsPath, verifications);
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

    public async Task SetVerifiedColorAsync(string friendCode, string color, bool createAsVerified = false)
    {
        await _gate.WaitAsync();
        try
        {
            var profiles = await LoadProfilesLockedAsync();
            var profile = profiles.FirstOrDefault(item =>
                string.Equals(item.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase));
            if (profile is null)
            {
                profile = new SiteProfile
                {
                    FriendCode = friendCode,
                    DisplayName = friendCode.Split('#')[0],
                    Verified = createAsVerified,
                    VerifiedColor = color
                };
                profiles.Add(profile);
            }
            else
            {
                profile.VerifiedColor = color;
            }
            await WriteListAsync(_profilesPath, profiles);
        }
        finally { _gate.Release(); }
    }

    public async Task<List<SiteAccount>> GetLeaderboardAsync(int limit)
    {
        await _gate.WaitAsync();
        try
        {
            var accounts = await ReadListAsync<SiteAccount>(_accountsPath);
            return accounts
                .Where(account => account.MatchesPlayed > 0 && FriendCode.IsValid(account.FriendCode))
                .OrderByDescending(account => account.MatchesPlayed)
                .ThenByDescending(account => account.LastPlayedAt ?? DateTimeOffset.MinValue)
                .ThenBy(account => account.FriendCode, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Clamp(limit, 1, 500))
                .ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task<CreatorVerificationRequest?> GetCreatorVerificationAsync(string friendCode)
    {
        await _gate.WaitAsync();
        try
        {
            var requests = await ReadListAsync<CreatorVerificationRequest>(_creatorVerificationsPath);
            return requests
                .Where(item => string.Equals(item.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => item.CreatedAt)
                .FirstOrDefault();
        }
        finally { _gate.Release(); }
    }

    public async Task<CreatorVerificationRequest> CreateCreatorVerificationAsync(string friendCode)
    {
        await _gate.WaitAsync();
        try
        {
            var requests = await ReadListAsync<CreatorVerificationRequest>(_creatorVerificationsPath);
            var existing = requests
                .Where(item => string.Equals(item.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase)
                    && item.Status != "rejected")
                .OrderByDescending(item => item.CreatedAt)
                .FirstOrDefault();
            if (existing is not null) return existing;

            string code;
            do
            {
                var digits = string.Concat(Enumerable.Range(0, 10)
                    .Select(_ => RandomNumberGenerator.GetInt32(0, 10).ToString()));
                code = "EOUSER-" + digits;
            }
            while (requests.Any(item => string.Equals(item.Code, code, StringComparison.OrdinalIgnoreCase)));

            var created = new CreatorVerificationRequest
            {
                FriendCode = friendCode,
                Code = code,
                Status = "code_created"
            };
            requests.Add(created);
            await WriteListAsync(_creatorVerificationsPath, requests);
            return created;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> UpdateCreatorVerificationAsync(string friendCode, string channelUrl, string status)
    {
        await _gate.WaitAsync();
        try
        {
            var requests = await ReadListAsync<CreatorVerificationRequest>(_creatorVerificationsPath);
            var item = requests
                .Where(entry => string.Equals(entry.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(entry => entry.CreatedAt)
                .FirstOrDefault();
            if (item is null) return false;

            item.ChannelUrl = channelUrl;
            item.Status = status;
            item.LastCheckedAt = DateTimeOffset.UtcNow;
            if (status == "verified" || status == "awaiting_review" || status == "approved") item.VerifiedAt = item.VerifiedAt ?? DateTimeOffset.UtcNow;
            await WriteListAsync(_creatorVerificationsPath, requests);
            return true;
        }
        finally { _gate.Release(); }
    }

    public async Task<TeamMessageRecord?> CreateTeamMessageAsync(string friendCode, string subject, string message)
    {
        await _gate.WaitAsync();
        try
        {
            var messages = await ReadListAsync<TeamMessageRecord>(_teamMessagesPath);
            var now = DateTimeOffset.UtcNow;
            if (messages.Any(item =>
                string.Equals(item.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase) &&
                now - item.CreatedAt < TimeSpan.FromSeconds(30)))
                return null;

            var saved = new TeamMessageRecord
            {
                FriendCode = friendCode,
                DisplayName = friendCode.Split('#')[0],
                Subject = subject,
                Message = message,
                CreatedAt = now
            };
            messages.Add(saved);
            if (messages.Count > 2000)
                messages = messages.OrderByDescending(item => item.CreatedAt).Take(2000).ToList();
            await WriteListAsync(_teamMessagesPath, messages);
            return saved;
        }
        finally { _gate.Release(); }
    }

    public async Task<List<TeamMessageRecord>> GetTeamMessagesAsync(string friendCode, int limit)
    {
        await _gate.WaitAsync();
        try
        {
            var messages = await ReadListAsync<TeamMessageRecord>(_teamMessagesPath);
            return messages
                .Where(item => string.Equals(item.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => item.CreatedAt)
                .Take(Math.Clamp(limit, 1, 50))
                .ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task<List<TeamMessageRecord>> GetAllTeamMessagesAsync(int limit)
    {
        await _gate.WaitAsync();
        try
        {
            var messages = await ReadListAsync<TeamMessageRecord>(_teamMessagesPath);
            return messages
                .OrderBy(item => item.Status == "new" ? 0 : 1)
                .ThenByDescending(item => item.CreatedAt)
                .Take(Math.Clamp(limit, 1, 500))
                .ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> MarkTeamMessageReadAsync(string id)
    {
        await _gate.WaitAsync();
        try
        {
            var messages = await ReadListAsync<TeamMessageRecord>(_teamMessagesPath);
            var item = messages.FirstOrDefault(entry => string.Equals(entry.Id, id, StringComparison.Ordinal));
            if (item is null) return false;
            item.Status = "read";
            await WriteListAsync(_teamMessagesPath, messages);
            return true;
        }
        finally { _gate.Release(); }
    }

    private async Task<List<SiteProfile>> LoadProfilesLockedAsync()
    {
        var profiles = await ReadListAsync<SiteProfile>(_profilesPath);
        foreach (var profile in profiles) profile.Tags ??= new List<ProfileTag>();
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