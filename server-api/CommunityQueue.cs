using System.Text.Json;

public sealed class CommunityQueueService
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private CommunityQueueState _state;

    public CommunityQueueService(string dataDirectory)
    {
        _path = Path.Combine(dataDirectory, "jogar-comigo.json");
        try
        {
            _state = File.Exists(_path)
                ? JsonSerializer.Deserialize<CommunityQueueState>(File.ReadAllText(_path), _json) ?? new()
                : new();
        }
        catch { _state = new(); }
        _state.Queue ??= new();
        _state.Messages ??= new();
        _state.Reports ??= new();
        _state.Moderators ??= new(StringComparer.OrdinalIgnoreCase);
        _state.BannedFriendCodes ??= new(StringComparer.OrdinalIgnoreCase);
        _state.MutedUntil ??= new(StringComparer.OrdinalIgnoreCase);
        _state.Audit ??= new();
        _state.Moderators = new HashSet<string>(_state.Moderators, StringComparer.OrdinalIgnoreCase);
        _state.BannedFriendCodes = new HashSet<string>(_state.BannedFriendCodes, StringComparer.OrdinalIgnoreCase);
        _state.MutedUntil = new Dictionary<string, DateTimeOffset>(_state.MutedUntil, StringComparer.OrdinalIgnoreCase);
        lock (_gate) EnsureCallerLocked();
    }

    public (bool Ok, string Error) OpenRoom(string host, string code, int maxPlayers)
    {
        lock (_gate)
        {
            code = (code ?? "").Trim().ToUpperInvariant();
            if (code.Length is < 4 or > 6 || code.Any(c => !char.IsLetterOrDigit(c)))
                return (false, "O código da sala precisa ter de 4 a 6 letras ou números.");
            if (_state.Room is not null) return (false, "Já existe uma sala Jogar Comigo aberta.");
            _state.Room = new CommunityRoom
            {
                Id = Guid.NewGuid().ToString("N"),
                HostFriendCode = host,
                LobbyCode = code,
                MaxPlayers = Math.Clamp(maxPlayers, 4, 15),
                OpenedAt = DateTimeOffset.UtcNow
            };
            _state.Queue.Clear();
            _state.Messages.Clear();
            _state.CurrentCallerFriendCode = null;
            _state.CurrentCallAt = null;
            _state.NeedsManualFallback = false;
            AddSystemMessageLocked("EoUser abriu uma sala. A fila está aberta!");
            SaveLocked();
            return (true, "");
        }
    }

    public (bool Ok, string Error) CloseRoom(string actor, string owner)
    {
        lock (_gate)
        {
            if (_state.Room is null) return (false, "Não existe uma sala aberta.");
            if (!IsStaffLocked(actor, owner)) return (false, "Sem permissão para fechar a sala.");
            AddSystemMessageLocked("A sala foi encerrada pela equipe.");
            _state.Room = null;
            _state.Queue.Clear();
            _state.CurrentCallerFriendCode = null;
            _state.CurrentCallAt = null;
            _state.NeedsManualFallback = false;
            SaveLocked();
            return (true, "");
        }
    }

    public (bool Ok, string Error, int Position) Join(string friendCode, string displayName)
    {
        lock (_gate)
        {
            if (_state.Room is null) return (false, "Não há sala aberta no momento.", 0);
            if (string.Equals(friendCode, _state.Room.HostFriendCode, StringComparison.OrdinalIgnoreCase))
                return (false, "O anfitrião não pode entrar na própria fila.", 0);
            if (_state.BannedFriendCodes.Contains(friendCode))
                return (false, "Sua participação no Jogar Comigo está bloqueada.", 0);
            if (_state.Queue.Any(q => string.Equals(q.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase)))
                return (true, "", _state.Queue.FindIndex(q => string.Equals(q.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase)) + 1);
            if (_state.Room.JoinedPlayers + _state.Queue.Count >= Math.Max(1, (_state.Room.MaxPlayers - 1)))
                return (false, "A sala já atingiu o limite total de participantes.", 0);
            if (_state.Queue.Count >= 100) return (false, "A fila atingiu o limite temporário.", 0);
            _state.Queue.Add(new CommunityQueueMember
            {
                FriendCode = friendCode,
                DisplayName = CleanName(displayName),
                JoinedAt = DateTimeOffset.UtcNow
            });
            AddSystemMessageLocked(CleanName(displayName) + " entrou na fila.");
            EnsureCallerLocked();
            SaveLocked();
            return (true, "", _state.Queue.Count);
        }
    }

    public (bool Ok, string Error) Leave(string friendCode)
    {
        lock (_gate)
        {
            var member = _state.Queue.FirstOrDefault(q => string.Equals(q.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase));
            if (member is null) return (false, "Você não está na fila.");
            _state.Queue.Remove(member);
            AddSystemMessageLocked(member.DisplayName + " saiu da fila.");
            if (string.Equals(_state.CurrentCallerFriendCode, friendCode, StringComparison.OrdinalIgnoreCase))
                ResetCallerLocked();
            EnsureCallerLocked();
            SaveLocked();
            return (true, "");
        }
    }

    public (bool Ok, string Error) ConfirmEntry(string friendCode, bool joined)
    {
        lock (_gate)
        {
            EnsureCallerLocked();
            if (_state.Room is null || !string.Equals(_state.CurrentCallerFriendCode, friendCode, StringComparison.OrdinalIgnoreCase))
                return (false, "Não é sua vez na fila.");
            var member = _state.Queue.FirstOrDefault(q => string.Equals(q.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase));
            if (member is null) return (false, "Participante não encontrado na fila.");
            if (!joined)
            {
                _state.NeedsManualFallback = true;
                AddSystemMessageLocked(member.DisplayName + " informou que precisa da entrada manual. A equipe foi avisada.");
                SaveLocked();
                return (true, "");
            }
            _state.Queue.Remove(member);
            _state.Room.JoinedPlayers++;
            AddSystemMessageLocked(member.DisplayName + " confirmou que entrou na sala.");
            _state.Audit.Add(new CommunityModerationEntry { ActorFriendCode = _state.Room.HostFriendCode, TargetFriendCode = friendCode, Action = "joined", Reason = "Entrada confirmada pelo participante." });
            ResetCallerLocked();
            EnsureCallerLocked();
            SaveLocked();
            return (true, "");
        }
    }

    public (bool Ok, string Error) Advance(string actor, string owner)
    {
        lock (_gate)
        {
            if (_state.Room is null) return (false, "Não há sala aberta.");
            if (!IsStaffLocked(actor, owner)) return (false, "Somente a equipe pode avançar a fila.");
            EnsureCallerLocked();
            if (!_state.NeedsManualFallback)
                return (false, "A chamada ainda está dentro da janela de dez segundos.");
            var current = _state.Queue.FirstOrDefault(q => string.Equals(q.FriendCode, _state.CurrentCallerFriendCode, StringComparison.OrdinalIgnoreCase));
            if (current is null) return (false, "Não existe chamada ativa.");
            _state.Queue.Remove(current);
            _state.Audit.Add(new CommunityModerationEntry { ActorFriendCode = actor, TargetFriendCode = current.FriendCode, Action = "queue_skip", Reason = "Chamada avançada pela equipe." });
            AddSystemMessageLocked(current.DisplayName + " foi movido para fora da chamada atual.");
            ResetCallerLocked();
            EnsureCallerLocked();
            SaveLocked();
            return (true, "");
        }
    }

    public (bool Ok, string Error) SendMessage(string friendCode, string displayName, string message)
    {
        lock (_gate)
        {
            if (_state.Room is null) return (false, "O chat está fechado.");
            if (!_state.Queue.Any(q => string.Equals(q.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase)) &&
                !string.Equals(_state.Room.HostFriendCode, friendCode, StringComparison.OrdinalIgnoreCase) &&
                !_state.Moderators.Contains(friendCode))
                return (false, "Entre na fila para conversar no chat.");
            if (_state.MutedUntil.TryGetValue(friendCode, out var until) && until > DateTimeOffset.UtcNow)
                return (false, "Você está silenciado até " + until.ToLocalTime().ToString("HH:mm") + ".");
            message = (message ?? "").Trim();
            if (message.Length is < 1 or > 280) return (false, "A mensagem precisa ter de 1 a 280 caracteres.");
            if (System.Text.RegularExpressions.Regex.IsMatch(message, @"(https?://|www\.|discord\.gg/|t\.me/)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return (false, "Links não são permitidos no chat da fila.");
            var blocked = new[] { "porra", "caralho", "fdp", "puta", "merda", "buceta" };
            if (blocked.Any(word => message.Contains(word, StringComparison.OrdinalIgnoreCase)))
                return (false, "A mensagem foi bloqueada pelo filtro de linguagem.");
            var now = DateTimeOffset.UtcNow;
            var recent = _state.Messages.Where(m => !m.Deleted && string.Equals(m.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase)).OrderByDescending(m => m.CreatedAt).Take(3).ToList();
            if (recent.Any(m => string.Equals(m.Text, message, StringComparison.OrdinalIgnoreCase) && now - m.CreatedAt < TimeSpan.FromMinutes(2)))
                return (false, "Mensagem repetida bloqueada.");
            if (recent.FirstOrDefault() is { } last && now - last.CreatedAt < TimeSpan.FromSeconds(2))
                return (false, "Aguarde um instante antes de enviar outra mensagem.");
            _state.Messages.Add(new CommunityChatMessage
            {
                Id = Guid.NewGuid().ToString("N"),
                FriendCode = friendCode,
                DisplayName = CleanName(displayName),
                Text = message,
                CreatedAt = now
            });
            TrimMessagesLocked();
            SaveLocked();
            return (true, "");
        }
    }

    public (bool Ok, string Error) ReportMessage(string reporter, string messageId, string reason)
    {
        lock (_gate)
        {
            var message = _state.Messages.FirstOrDefault(m => m.Id == messageId && !m.Deleted);
            if (message is null) return (false, "Mensagem não encontrada.");
            if (_state.Reports.Any(r => r.MessageId == messageId && string.Equals(r.ReporterFriendCode, reporter, StringComparison.OrdinalIgnoreCase)))
                return (false, "Você já denunciou essa mensagem.");
            _state.Reports.Add(new CommunityMessageReport
            {
                Id = Guid.NewGuid().ToString("N"),
                MessageId = messageId,
                ReporterFriendCode = reporter,
                TargetFriendCode = message.FriendCode,
                Reason = CleanReason(reason),
                CreatedAt = DateTimeOffset.UtcNow
            });
            SaveLocked();
            return (true, "");
        }
    }

    public (bool Ok, string Error) Moderate(string actor, string owner, string action, string target, string reason, int minutes = 10, string messageId = "")
    {
        lock (_gate)
        {
            if (_state.Room is null) return (false, "A sala não está aberta.");
            if (!IsStaffLocked(actor, owner)) return (false, "Sem permissão de moderação.");
            if (action == "delete")
            {
                var msg = _state.Messages.FirstOrDefault(m => m.Id == messageId);
                if (msg is null) return (false, "Mensagem não encontrada.");
                target = msg.FriendCode;
                msg.Deleted = true;
                msg.Text = "Mensagem removida pela moderação.";
            }
            else
            {
                if (!FriendCode.IsValid(target) || string.Equals(target, owner, StringComparison.OrdinalIgnoreCase))
                    return (false, "Friend Code do alvo inválido.");
                if (action == "kick")
                {
                    var member = _state.Queue.FirstOrDefault(q => string.Equals(q.FriendCode, target, StringComparison.OrdinalIgnoreCase));
                    if (member is null) return (false, "Jogador não encontrado na fila.");
                    _state.Queue.Remove(member);
                    if (string.Equals(_state.CurrentCallerFriendCode, target, StringComparison.OrdinalIgnoreCase))
                    { ResetCallerLocked(); EnsureCallerLocked(); }
                }
                else if (action == "mute")
                {
                    _state.MutedUntil[target] = DateTimeOffset.UtcNow.AddMinutes(Math.Clamp(minutes, 1, 1440));
                }
                else if (action == "ban")
                {
                    _state.BannedFriendCodes.Add(target);
                    _state.Queue.RemoveAll(q => string.Equals(q.FriendCode, target, StringComparison.OrdinalIgnoreCase));
                    if (string.Equals(_state.CurrentCallerFriendCode, target, StringComparison.OrdinalIgnoreCase))
                    { ResetCallerLocked(); EnsureCallerLocked(); }
                }
                else return (false, "Ação de moderação desconhecida.");
            }
            _state.Audit.Add(new CommunityModerationEntry { ActorFriendCode = actor, TargetFriendCode = target, Action = action, Reason = CleanReason(reason) });
            AddSystemMessageLocked("Uma ação de moderação foi registrada.");
            SaveLocked();
            return (true, "");
        }
    }

    public (bool Ok, string Error) SetModerator(string actor, string owner, string target, bool enabled)
    {
        lock (_gate)
        {
            if (!string.Equals(actor, owner, StringComparison.OrdinalIgnoreCase)) return (false, "Somente EoUser pode nomear moderadores.");
            if (!FriendCode.IsValid(target) || string.Equals(target, owner, StringComparison.OrdinalIgnoreCase))
                return (false, "Friend Code do moderador inválido.");
            if (enabled) _state.Moderators.Add(target.Trim());
            else _state.Moderators.Remove(target.Trim());
            _state.Audit.Add(new CommunityModerationEntry { ActorFriendCode = actor, TargetFriendCode = target.Trim(), Action = enabled ? "moderator_add" : "moderator_remove", Reason = "Permissão de moderação alterada por EoUser." });
            SaveLocked();
            return (true, "");
        }
    }

    public object GetModerators(string actor, string owner)
    {
        lock (_gate)
        {
            if (!string.Equals(actor, owner, StringComparison.OrdinalIgnoreCase))
                return new { forbidden = true, moderators = Array.Empty<string>() };
            return new { forbidden = false, moderators = _state.Moderators.OrderBy(x => x).ToArray() };
        }
    }

    public object Snapshot(string viewer, string owner)
    {
        lock (_gate)
        {
            EnsureCallerLocked();
            if (_state.Room is not null && _state.CurrentCallAt is not null &&
                DateTimeOffset.UtcNow - _state.CurrentCallAt.Value >= TimeSpan.FromSeconds(10) &&
                !_state.NeedsManualFallback)
            {
                _state.NeedsManualFallback = true;
                AddSystemMessageLocked("O prazo da chamada terminou. A equipe pode orientar a entrada manual ou avançar a fila.");
                SaveLocked();
            }
            var profile = _state.Room;
            var current = _state.Queue.FirstOrDefault(q => string.Equals(q.FriendCode, _state.CurrentCallerFriendCode, StringComparison.OrdinalIgnoreCase));
            var seconds = _state.CurrentCallAt is null ? 0 : Math.Max(0, 10 - (int)(DateTimeOffset.UtcNow - _state.CurrentCallAt.Value).TotalSeconds);
            return new
            {
                room = profile is null ? null : new { profile.Id, profile.HostFriendCode, profile.LobbyCode, profile.MaxPlayers, profile.JoinedPlayers, profile.OpenedAt },
                queue = _state.Queue.Select((item, index) => new { item.FriendCode, item.DisplayName, item.JoinedAt, position = index + 1, isCurrent = string.Equals(item.FriendCode, _state.CurrentCallerFriendCode, StringComparison.OrdinalIgnoreCase) }).ToArray(),
                position = _state.Queue.FindIndex(q => string.Equals(q.FriendCode, viewer, StringComparison.OrdinalIgnoreCase)) + 1,
                currentCallerFriendCode = _state.CurrentCallerFriendCode,
                currentCallerName = current?.DisplayName,
                callSecondsRemaining = seconds,
                needsManualFallback = _state.NeedsManualFallback,
                isOwner = string.Equals(viewer, owner, StringComparison.OrdinalIgnoreCase),
                isModerator = IsStaffLocked(viewer, owner) && !string.Equals(viewer, owner, StringComparison.OrdinalIgnoreCase),
                messages = (_state.Room is not null &&
                    (string.Equals(viewer, _state.Room.HostFriendCode, StringComparison.OrdinalIgnoreCase) ||
                     _state.Queue.Any(q => string.Equals(q.FriendCode, viewer, StringComparison.OrdinalIgnoreCase)) ||
                     IsStaffLocked(viewer, owner)))
                    ? _state.Messages.Where(m => !m.Deleted || IsStaffLocked(viewer, owner)).OrderBy(m => m.CreatedAt).TakeLast(60)
                        .Select(m => new { m.Id, m.FriendCode, m.DisplayName, m.Text, m.CreatedAt, m.Deleted, m.System }).ToArray()
                    : Array.Empty<object>(),
                moderators = string.Equals(viewer, owner, StringComparison.OrdinalIgnoreCase) ? _state.Moderators.OrderBy(x => x).ToArray() : Array.Empty<string>(),
                reports = IsStaffLocked(viewer, owner) ? _state.Reports.TakeLast(100).ToArray() : Array.Empty<CommunityMessageReport>(),
                audit = IsStaffLocked(viewer, owner) ? _state.Audit.TakeLast(100).ToArray() : Array.Empty<CommunityModerationEntry>()
            };
        }
    }

    private bool IsStaffLocked(string friendCode, string owner) =>
        string.Equals(friendCode, owner, StringComparison.OrdinalIgnoreCase) || _state.Moderators.Contains(friendCode);

    private void EnsureCallerLocked()
    {
        if (_state.Room is null) return;
        if (_state.CurrentCallerFriendCode is not null &&
            _state.Queue.Any(q => string.Equals(q.FriendCode, _state.CurrentCallerFriendCode, StringComparison.OrdinalIgnoreCase)))
            return;
        _state.CurrentCallerFriendCode = _state.Queue.FirstOrDefault()?.FriendCode;
        _state.CurrentCallAt = _state.CurrentCallerFriendCode is null ? null : DateTimeOffset.UtcNow;
        _state.NeedsManualFallback = false;
    }

    private void ResetCallerLocked()
    {
        _state.CurrentCallerFriendCode = null;
        _state.CurrentCallAt = null;
        _state.NeedsManualFallback = false;
    }

    private void AddSystemMessageLocked(string message)
    {
        _state.Messages.Add(new CommunityChatMessage { Id = Guid.NewGuid().ToString("N"), FriendCode = "", DisplayName = "SISTEMA", Text = message, CreatedAt = DateTimeOffset.UtcNow, System = true });
        TrimMessagesLocked();
    }

    private void TrimMessagesLocked()
    {
        if (_state.Messages.Count > 300) _state.Messages.RemoveRange(0, _state.Messages.Count - 300);
        if (_state.Reports.Count > 500) _state.Reports.RemoveRange(0, _state.Reports.Count - 500);
        if (_state.Audit.Count > 500) _state.Audit.RemoveRange(0, _state.Audit.Count - 500);
    }

    private void SaveLocked()
    {
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_state, _json));
        File.Move(temp, _path, true);
    }

    private static string CleanName(string value) => string.IsNullOrWhiteSpace(value) ? "Jogador" : value.Trim().Replace("\r", "").Replace("\n", "").Length > 32 ? value.Trim().Substring(0, 32) : value.Trim();
    private static string CleanReason(string? value) => string.IsNullOrWhiteSpace(value) ? "Sem motivo informado." : value.Trim().Replace("\r", " ").Replace("\n", " ").Substring(0, Math.Min(value.Trim().Length, 180));
}

public sealed class CommunityQueueState
{
    public CommunityRoom? Room { get; set; }
    public List<CommunityQueueMember> Queue { get; set; } = new();
    public List<CommunityChatMessage> Messages { get; set; } = new();
    public List<CommunityMessageReport> Reports { get; set; } = new();
    public HashSet<string> Moderators { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> BannedFriendCodes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, DateTimeOffset> MutedUntil { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<CommunityModerationEntry> Audit { get; set; } = new();
    public string? CurrentCallerFriendCode { get; set; }
    public DateTimeOffset? CurrentCallAt { get; set; }
    public bool NeedsManualFallback { get; set; }
}

public sealed class CommunityRoom
{
    public string Id { get; set; } = "";
    public string HostFriendCode { get; set; } = "";
    public string LobbyCode { get; set; } = "";
    public int MaxPlayers { get; set; } = 15;
    public int JoinedPlayers { get; set; }
    public DateTimeOffset OpenedAt { get; set; } = DateTimeOffset.UtcNow;
}
public sealed class CommunityQueueMember
{
    public string FriendCode { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public DateTimeOffset JoinedAt { get; set; } = DateTimeOffset.UtcNow;
}
public sealed class CommunityChatMessage
{
    public string Id { get; set; } = "";
    public string FriendCode { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool Deleted { get; set; }
    public bool System { get; set; }
}
public sealed class CommunityMessageReport
{
    public string Id { get; set; } = "";
    public string MessageId { get; set; } = "";
    public string ReporterFriendCode { get; set; } = "";
    public string TargetFriendCode { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
public sealed class CommunityModerationEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ActorFriendCode { get; set; } = "";
    public string TargetFriendCode { get; set; } = "";
    public string Action { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}
