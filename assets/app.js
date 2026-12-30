(() => {
  "use strict";
  const API = "https://eouser-br.duckdns.org:20991/siteapi";
  const OWNER_FC = "closesense#5474";
  const TERMS_VERSION = "2026-12-29-v1";
  const $ = (id) => document.getElementById(id);
  let toastTimer = 0;
  const tokenKey = "eouserbr_admin_token";
  const identityInfoKey = "eouserbr_site_identity_info";
  const SUPABASE_URL = "https://esbykzqgrdfpivanbzui.supabase.co";
  const SUPABASE_PUBLISHABLE_KEY = ["sb_publishable_", "AMU5ct0hMPXfqTHbNEjzNw_pGHaq2VU"].join("");
  const supabaseClient = window.supabase?.createClient(SUPABASE_URL, SUPABASE_PUBLISHABLE_KEY, {
    auth: { persistSession: true, autoRefreshToken: true, detectSessionInUrl: false }
  }) || null;
  const getToken = () => sessionStorage.getItem(tokenKey) || "";
  const getIdentityInfo = () => {
    try { return JSON.parse(localStorage.getItem(identityInfoKey) || "null"); }
    catch { return null; }
  };
  let supabaseSessionRead = null;
  let supabaseSessionInit = null;

  async function readSupabaseSession() {
    if (!supabaseClient) throw new Error("Cliente Supabase indisponível.");
    if (supabaseSessionRead) return supabaseSessionRead;

    supabaseSessionRead = (async () => {
      let result = await supabaseClient.auth.getSession();
      // A sessão pode ser atualizada por outra aba enquanto o token está sendo renovado.
      // Releia uma vez em vez de tratar esse conflito transitório como perda definitiva da conta.
      if (result.error && /refresh result discarded|session state changed mid-flight/i.test(result.error.message || "")) {
        await new Promise(resolve => setTimeout(resolve, 180));
        result = await supabaseClient.auth.getSession();
      }
      if (result.error) throw result.error;
      return result.data.session || null;
    })();

    try {
      return await supabaseSessionRead;
    } finally {
      supabaseSessionRead = null;
    }
  }

  async function ensureSupabaseSession() {
    if (!supabaseClient) throw new Error("Não foi possível carregar o cliente Supabase. Atualize a página e tente novamente.");
    if (supabaseSessionInit) return supabaseSessionInit;

    supabaseSessionInit = (async () => {
      let session = await readSupabaseSession();
      if (!session) {
        const result = await supabaseClient.auth.signInAnonymously();
        if (result.error) {
          throw new Error("O Supabase não aceitou a sessão anônima. Ative Auth > Providers > Anonymous no projeto e tente novamente. " + result.error.message);
        }
        session = result.data.session;
      }
      if (!session?.access_token) throw new Error("O Supabase não retornou uma sessão válida.");
      return session;
    })();

    try {
      return await supabaseSessionInit;
    } finally {
      supabaseSessionInit = null;
    }
  }

  async function getSupabaseAccessToken() {
    const session = await readSupabaseSession();
    const accessToken = session?.access_token || "";
    if (!accessToken) throw new Error("Sua sessão do site não está ativa. Entre novamente pelo comando /site no jogo para reconectar sua conta.");
    return accessToken;
  }
  function setTermsGateVisible(show) {
    const gate = $("termsGate");
    if (!gate) return;
    gate.classList.toggle("hidden", !show);
    document.body.classList.toggle("terms-required", show);
  }
  function syncTermsGate(account) {
    const accepted = account?.termsAccepted === true && account?.termsVersion === TERMS_VERSION;
    setTermsGateVisible(!accepted);
    if (!accepted) {
      const checkbox = $("termsConsent");
      const button = $("acceptTermsButton");
      if (checkbox) checkbox.checked = false;
      if (button) button.disabled = true;
      setFeedback("termsFeedback", "A aceitação desta versão é necessária para liberar as partidas.");
    }
  }
  const setFeedback = (id, message, error = false) => {
    const el = $(id); if (!el) return;
    el.textContent = message; el.classList.toggle("error", error);
  };
  const toast = (message) => {
    const el = $("toast"); if (!el) return;
    el.textContent = message; el.classList.add("show");
    clearTimeout(toastTimer); toastTimer = setTimeout(() => el.classList.remove("show"), 2200);
  };
  async function request(path, options = {}, admin = false) {
    const headers = new Headers(options.headers || {});
    if (options.body && !headers.has("Content-Type")) headers.set("Content-Type", "application/json");
    if (admin && getToken()) headers.set("Authorization", "Bearer " + getToken());
    let response;
    try { response = await fetch(API + path, { ...options, headers, cache: "no-store" }); }
    catch (e) { throw new Error("Não foi possível conectar à API do EoUser-BR."); }
    const raw = await response.text();
    let data = null; try { data = raw ? JSON.parse(raw) : {}; } catch { data = { message: raw }; }
    if (!response.ok) {
      if (response.status === 401 && admin) logoutAdmin(false);
      throw new Error(data?.error || data?.message || ("Erro HTTP " + response.status));
    }
    return data;
  }
  const esc = (s) => String(s ?? "").replace(/[&<>"']/g, c => ({ "&":"&amp;", "<":"&lt;", ">":"&gt;", '"':"&quot;", "'":"&#39;" }[c]));
  const badge = (kind, color = "gray") => {
    if (kind !== "verified") return '<span class="creator-mark">CC</span>';
    const safeColor = tagColorPalette[String(color || "").toLowerCase()] ? String(color).toLowerCase() : "gray";
    const palette = tagPaletteColor(safeColor);
    const style = ' style="--verified-bg:' + palette.bg + ';--verified-fg:' + palette.fg + ';--verified-border:' + palette.border + '"';
    return '<span class="verified-badge badge-' + safeColor + '"' + style + ' title="Verificado"><svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="10.2"/><path class="badge-check" d="m7.2 12.3 3.1 3.1 6.7-6.8"/></svg></span>';
  };
  const tagColorPalette = {
    mint:{bg:"#153124",fg:"#9af0c2",border:"#47745c"}, white:{bg:"#20262c",fg:"#f1f4f7",border:"#66717c"},
    red:{bg:"#32191d",fg:"#ff9ca3",border:"#754148"}, blue:{bg:"#17283a",fg:"#9cc9ff",border:"#3e5f80"},
    purple:{bg:"#281d36",fg:"#d8b5ff",border:"#684c83"}, yellow:{bg:"#302714",fg:"#ffe19b",border:"#79653c"},
    orange:{bg:"#352316",fg:"#ffc29b",border:"#805338"}, pink:{bg:"#351b2a",fg:"#ffb5d2",border:"#80445f"},
    cyan:{bg:"#123138",fg:"#9cecf4",border:"#3e7781"}, lime:{bg:"#273416",fg:"#d1f59a",border:"#637b3a"},
    teal:{bg:"#12342f",fg:"#98e6d3",border:"#3e766a"}, indigo:{bg:"#20203e",fg:"#b9baff",border:"#555589"},
    magenta:{bg:"#3b1836",fg:"#f2a8ec",border:"#874a81"}, gold:{bg:"#3a2e13",fg:"#ffe59a",border:"#80652f"},
    gray:{bg:"#2c3035",fg:"#d1d5db",border:"#5d6570"}, black:{bg:"#090a0c",fg:"#f2f3f4",border:"#555b63"},
    coral:{bg:"#3a211f",fg:"#ffb1a6",border:"#87504a"}, sky:{bg:"#172f43",fg:"#a8ddff",border:"#426b87"}
  };
  const tagPaletteColor = (name) => tagColorPalette[String(name || "").toLowerCase()] || tagColorPalette.mint;
  const verifiedColorLabels = {
    gray:"Cinza", mint:"Verde menta", white:"Branco", red:"Vermelho", blue:"Azul",
    purple:"Roxo", yellow:"Amarelo", orange:"Laranja", pink:"Rosa", cyan:"Ciano",
    lime:"Lima", teal:"Verde azulado", indigo:"Índigo", magenta:"Magenta",
    gold:"Dourado", black:"Preto", coral:"Coral", sky:"Azul céu"
  };
  const verifiedColorOptions = (selected) => Object.entries(verifiedColorLabels).map(([value,label]) =>
    '<option value="' + value + '"' + (value === selected ? ' selected' : '') + '>' + label + (value === "gray" ? " (padrão)" : "") + '</option>'
  ).join("");
  const tagStyleAttribute = (color, color2) => {
    const a = tagPaletteColor(color), b = color2 && color2 !== "null" ? tagPaletteColor(color2) : a;
    return ' style="--tag-bg-a:' + a.bg + ';--tag-bg-b:' + b.bg + ';--tag-fg:' + a.fg + ';--tag-text-a:' + a.fg + ';--tag-text-b:' + b.fg + ';--tag-border:' + b.border + '"';
  };
  const applyTagStyle = (element, color, color2) => {
    const a = tagPaletteColor(color), b = color2 && color2 !== "null" ? tagPaletteColor(color2) : a;
    element.style.setProperty("--tag-bg-a", a.bg);
    element.style.setProperty("--tag-bg-b", b.bg);
    element.style.setProperty("--tag-fg", a.fg);
    element.style.setProperty("--tag-text-a", a.fg);
    element.style.setProperty("--tag-text-b", b.fg);
    element.style.setProperty("--tag-border", b.border);
  };
  const renderCcTagPills = (tags) => {
    if (!Array.isArray(tags) || !tags.length) return "";
    return '<span class="cc-player-tags">' + tags.map(tag => {
      const color = tagColorPalette[String(tag.color || "").toLowerCase()] ? String(tag.color).toLowerCase() : "mint";
      const color2 = tagColorPalette[String(tag.color2 || "").toLowerCase()] ? String(tag.color2).toLowerCase() : null;
      return '<span class="cc-player-tag' + (color2 ? ' dual' : '') + '"' + tagStyleAttribute(color, color2) + '>' + esc(tag.name || "TAG") + '</span>';
    }).join("") + '</span>';
  };
  // Keep the verified position as the graphic badge, never as literal text.
  const renderVerifiedLabel = (verified, color) => verified ? badge("verified", color || "gray") : "";
  const fcValid = (fc) => /^[^#\s]{1,32}#\d{4,8}$/i.test(String(fc || "").trim());
  async function accountRequest(path, options = {}) {
    const identityToken = await getSupabaseAccessToken();
    const headers = new Headers(options.headers || {});
    headers.set("Authorization", "Bearer " + identityToken);
    return request(path, { ...options, headers });
  }
  const fmtUptime = (v) => {
    if (typeof v === "string") return v;
    if (typeof v === "number") {
      const d = Math.max(0, v); const h = Math.floor(d / 3600), m = Math.floor((d % 3600) / 60);
      return h ? h + "h " + m + "m" : m + "m";
    }
    return "—";
  };

  async function loadPublicStatus() {
    const statusPill = $("serverStatus");
    try {
      const data = await request("/status");
      const online = data?.online !== false && data?.healthy !== false;
      if (statusPill) {
        statusPill.classList.toggle("offline", false);
        statusPill.classList.toggle("muted", !online);
        statusPill.title = online
          ? "Servidor de partidas respondeu ao monitoramento."
          : "A API do site respondeu, mas ainda não confirmou o monitoramento do servidor de partidas.";
        statusPill.innerHTML = '<i></i> ' + (online ? "Online" : "Monitoramento pendente");
      }
      $("playerCount").textContent = data?.playerCount ?? data?.players ?? "—";
      $("roomCount").textContent = data?.gameCount ?? data?.totalGames ?? "—";
      $("uptime").textContent = fmtUptime(data?.uptimeSeconds ?? data?.uptime);
    } catch {
      if (statusPill) { statusPill.classList.add("offline"); statusPill.innerHTML = "<i></i> API offline"; }
      $("playerCount").textContent = "—"; $("roomCount").textContent = "—"; $("uptime").textContent = "—";
    }
  }
  function renderRoomCard(room) {
    const code = room.code || room.gameCode || "??????";
    const players = room.playerCount ?? room.players?.length ?? 0;
    const max = room.maxPlayers ?? room.maxPlayerCount ?? "—";
    const verified = Array.isArray(room.verifiedPlayers) ? room.verifiedPlayers : [];
    const cc = verified.length
      ? '<div class="room-cc-tags">' + verified.map(player => {
          const item = typeof player === "string"
            ? { displayName: player, creator: true, verified: true }
            : player;
          const name = esc(item.displayName || item.name || "Jogador");
          const creatorMark = item.creator ? '<span class="room-cc-creator">[CC]</span>' : '';
          const verifiedMark = renderVerifiedLabel(item.verified, item.verifiedColor);
          return '<span class="room-cc-person">' + creatorMark + renderCcTagPills(item.tags) + '<b>' + name + '</b>' + verifiedMark + '</span>';
        }).join('') + '</div>'
      : '';
    return '<article class="room-card ' + (room.isFeatured ? 'room-featured' : '') + '">' +
      '<div class="room-card-top"><div><div class="room-card-label">CÓDIGO DA SALA</div><div class="room-code">' + esc(code) +
      '</div><div class="room-map">' + esc(room.map || room.mapName || "Mapa não informado") + '</div></div>' +
      '<button class="copy-code" data-copy="' + esc(code) + '" aria-label="Copiar código ' + esc(code) + '">Copiar</button></div>' +
      cc + '<div class="room-meta"><span>' + esc(room.host || room.hostName || "Anfitrião") +
      '</span><span>' + esc(players) + ' / ' + esc(max) + ' jogadores</span></div></article>';
  }

  let roomsLoading = false;
  async function loadRooms() {
    if (roomsLoading) return;
    roomsLoading = true;
    const list = $("roomsList");
    const homeList = $("homeRoomsList");
    if (!list && !homeList) return;
    try {
      const response = await request("/rooms");
      const rooms = Array.isArray(response) ? response : (response?.games || response?.rooms || []);
      if ($("roomCount")) $("roomCount").textContent = rooms.length;
      if (!rooms.length) {
        const empty = '<div class="empty-state">Nenhuma sala pública aberta agora. Volte daqui a pouco.</div>';
        if (list) list.innerHTML = empty;
        if (homeList) homeList.innerHTML = empty;
      } else {
        const cards = rooms.map(renderRoomCard).join("");
        if (list) list.innerHTML = cards;
        if (homeList) homeList.innerHTML = rooms.slice(0, 3).map(renderRoomCard).join("");
      }
      if ($("roomsUpdated")) $("roomsUpdated").textContent = "Atualizado às " + new Date().toLocaleTimeString("pt-BR");
    } catch (e) {
      const message = '<div class="empty-state">Não foi possível carregar as salas agora. ' + esc(e.message) + '</div>';
      if (list) list.innerHTML = message;
      if (homeList) homeList.innerHTML = message;
      if ($("roomsUpdated")) $("roomsUpdated").textContent = e.message.includes("429")
        ? "O servidor limitou as consultas. Tentaremos novamente em instantes."
        : "A conexão será tentada novamente automaticamente.";
    } finally {
      roomsLoading = false;
    }
  }
  async function refreshPublic() { await Promise.all([loadPublicStatus(), loadRooms()]); }

  $("refreshRooms")?.addEventListener("click", loadRooms);
  document.addEventListener("click", async (event) => {
    const btn = event.target.closest("[data-copy]");
    if (!btn) return;
    try { await navigator.clipboard.writeText(btn.dataset.copy); toast("Copiado: " + btn.dataset.copy); }
    catch { toast("Não foi possível copiar automaticamente."); }
  });

  const creatorStatusLabels = {
    not_started: "NÃO INICIADO",
    code_created: "CÓDIGO GERADO",
    waiting_for_code: "CÓDIGO NÃO ENCONTRADO",
    retry_required: "TENTE NOVAMENTE",
    awaiting_review: "AGUARDANDO EQUIPE",
    approved: "CC APROVADO",
    rejected: "SOLICITAÇÃO RECUSADA",
    verified: "CANAL CONFIRMADO"
  };
  let creatorVerificationLoading = false;

  async function loadCreatorVerification() {
    const form = $("creatorVerificationForm");
    const connection = $("creatorConnectionRequired");
    if (!form || creatorVerificationLoading) return;
    if (!getIdentityInfo()) {
      if (connection) {
        connection.classList.remove("hidden");
        connection.textContent = "Para solicitar o cargo de CC, entre no Among Us da região e digite /site para conectar sua conta.";
      }
      form.querySelectorAll("input,button").forEach(control => control.disabled = true);
      return;
    }

    creatorVerificationLoading = true;
    try {
      const data = await accountRequest("/account/creator-verification");
      if (connection) connection.classList.add("hidden");
      form.querySelectorAll("input,button").forEach(control => control.disabled = false);
      $("creatorVerificationCode").textContent = data.code || "Seu código ainda não foi gerado";
      if (data.channelUrl) $("creatorChannelUrl").value = data.channelUrl;
      $("creatorCopyButton").classList.toggle("hidden", !data.code);
      const status = data.status || "not_started";
      const statusElement = $("creatorVerificationStatus");
      statusElement.textContent = creatorStatusLabels[status] || status.toUpperCase();
      statusElement.classList.toggle("muted", !["awaiting_review","approved"].includes(status));
      const locked = ["awaiting_review","approved"].includes(status) || data.creator === true;
      $("creatorGenerateButton").disabled = locked;
      $("creatorVerifyButton").disabled = locked || !data.code;
      $("creatorChannelUrl").disabled = locked;
      if (status === "awaiting_review") {
        setFeedback("creatorVerificationFeedback", "Canal confirmado! Sua solicitação está aguardando a análise da equipe.");
      } else if (status === "approved" || data.creator === true) {
        setFeedback("creatorVerificationFeedback", "Sua solicitação foi aprovada. Você já faz parte dos Criadores de Conteúdo!");
      } else if (status === "rejected") {
        setFeedback("creatorVerificationFeedback", "A solicitação anterior foi recusada. Gere um novo código para tentar novamente.", true);
      } else if (status === "waiting_for_code") {
        setFeedback("creatorVerificationFeedback", "Ainda não encontrei o código. Confira a descrição pública do canal e tente novamente.", true);
      } else if (status === "retry_required") {
        setFeedback("creatorVerificationFeedback", "Não consegui consultar o canal agora. Confira o link e tente novamente.", true);
      } else {
        setFeedback("creatorVerificationFeedback", "");
      }
    } catch (e) {
      if (connection) {
        connection.classList.remove("hidden");
        connection.textContent = e.message + " Entre novamente pelo comando /site, se necessário.";
      }
      form.querySelectorAll("input,button").forEach(control => control.disabled = true);
    } finally {
      creatorVerificationLoading = false;
    }
  }

  $("creatorGenerateButton")?.addEventListener("click", async () => {
    const channelUrl = $("creatorChannelUrl").value.trim();
    if (!channelUrl) {
      setFeedback("creatorVerificationFeedback", "Informe o link do seu canal do YouTube antes de gerar o código.", true);
      $("creatorChannelUrl").focus();
      return;
    }
    const button = $("creatorGenerateButton");
    button.disabled = true;
    try {
      const result = await accountRequest("/account/creator-verification/start", {
        method:"POST",
        body:JSON.stringify({ channelUrl })
      });
      $("creatorVerificationCode").textContent = result.code || "Código não retornado";
      $("creatorCopyButton").classList.toggle("hidden", !result.code);
      setFeedback("creatorVerificationFeedback", result.message || "Código gerado. Coloque-o na descrição do canal e clique em Conferir.");
      await loadCreatorVerification();
    } catch (e) {
      setFeedback("creatorVerificationFeedback", e.message, true);
    } finally {
      button.disabled = false;
    }
  });

  $("creatorCopyButton")?.addEventListener("click", async () => {
    const code = $("creatorVerificationCode")?.textContent || "";
    if (!code || code === "Seu código ainda não foi gerado") return;
    try {
      await navigator.clipboard.writeText(code);
      toast("Código copiado.");
    } catch {
      setFeedback("creatorVerificationFeedback", "Não foi possível copiar automaticamente. Selecione e copie o código.", true);
    }
  });

  $("creatorVerificationForm")?.addEventListener("submit", async event => {
    event.preventDefault();
    const channelUrl = $("creatorChannelUrl").value.trim();
    if (!channelUrl) {
      setFeedback("creatorVerificationFeedback", "Informe o link do canal do YouTube.", true);
      return;
    }
    const button = $("creatorVerifyButton");
    button.disabled = true;
    try {
      const result = await accountRequest("/account/creator-verification/submit", {
        method:"POST",
        body:JSON.stringify({ channelUrl })
      });
      setFeedback("creatorVerificationFeedback", result.message || "Conferência concluída.");
      await loadCreatorVerification();
    } catch (e) {
      setFeedback("creatorVerificationFeedback", e.message, true);
    } finally {
      button.disabled = false;
    }
  });


  let rankingData = [];
  let rankingLoading = false;
  const rankColors = {1:"#f0c94b",2:"#aeb7c2",3:"#a87550"};
  function rankTag(position, total) {
    if (total < 2 || position > 3) return "";
    const color = rankColors[position];
    return '<span class="rank-tag" style="color:'+color+';border:1px solid '+color+';background:'+color+'20">[ T '+position+' ]</span>';
  }
  function renderRanking() {
    const list = $("rankingList");
    if (!list) return;
    const query = ($("rankingSearch")?.value || "").trim().toLowerCase();
    const filter = $("rankingFilter")?.value || "all";
    const sort = $("rankingSort")?.value || "rank";
    let players = rankingData.filter(p => !query || String(p.displayName||"").toLowerCase().includes(query) || String(p.friendCode||"").toLowerCase().includes(query));
    if (filter === "top3") players = players.filter(p => p.position <= 3);
    if (filter === "level50") players = players.filter(p => Number(p.level||0) >= 50);
    if (sort === "matches") players.sort((a,b)=>b.matchesPlayed-a.matchesPlayed);
    if (sort === "level") players.sort((a,b)=>b.level-a.level);
    if (sort === "name") players.sort((a,b)=>String(a.displayName).localeCompare(String(b.displayName),"pt-BR"));
    if (sort === "rank") players.sort((a,b)=>a.position-b.position);
    const playerName = p => rankTag(p.position, rankingData.length) +
      renderCcTagPills(p.tags) + '<span class="ranking-player-name">' + esc(p.displayName) +
      '</span>' + renderVerifiedLabel(p.verified, p.verifiedColor);
    $("rankingPodium").innerHTML = rankingData.slice(0,3).map(p =>
      '<button type="button" class="ranking-podium-card" data-ranking-profile="'+esc(p.friendCode)+'"><span class="ranking-name-line">'+playerName(p)+'</span><small>Nível '+esc(p.level)+' · '+esc(p.matchesPlayed)+' partidas</small></button>'
    ).join("");
    list.innerHTML = players.map(p =>
      '<button type="button" class="ranking-row" data-ranking-profile="'+esc(p.friendCode)+'"><span class="ranking-position">'+esc(p.position)+'</span><span class="ranking-player"><span class="ranking-name-line">'+playerName(p)+'</span><small>Nível '+esc(p.level)+' · '+esc(p.matchesPlayed)+' partidas</small></span><span>›</span></button>'
    ).join("") || '<div class="empty-state">Ainda não há jogadores ou nenhum resultado para essa busca.</div>';
  }
  async function loadRanking() {
    if (rankingLoading) return;
    const list = $("rankingList"), status = $("rankingStatus");
    if (!list) return;
    rankingLoading = true;
    if (status) status.textContent = "Carregando classificação…";
    try {
      const data = await request("/ranking");
      rankingData = Array.isArray(data?.players) ? data.players : [];
      renderRanking();
      if (status) status.textContent = rankingData.length+" jogador(es) no ranking.";
      if ($("rankingUpdated")) $("rankingUpdated").textContent = data.updatedAt ? "Atualizado em "+new Date(data.updatedAt).toLocaleString("pt-BR") : "";
    } catch (e) {
      if (status) status.textContent = "Não foi possível carregar o ranking.";
      list.innerHTML = '<div class="empty-state">'+esc(e.message)+' <button type="button" id="rankingRetry">Tentar novamente</button></div>';
    } finally { rankingLoading = false; }
  }
  $("rankingRefresh")?.addEventListener("click", loadRanking);
  ["rankingSearch","rankingFilter","rankingSort"].forEach(id => $(id)?.addEventListener(id === "rankingSearch" ? "input" : "change", renderRanking));
  document.addEventListener("click", event => {
    const item = event.target.closest("[data-ranking-profile]");
    if (!item) return;
    $("profileCode").value = item.dataset.rankingProfile;
    history.replaceState(null, "", "#perfil");
    activateTab("perfil");
    $("profileForm")?.requestSubmit();
  });
  document.addEventListener("click", event => { if (event.target.closest("#rankingRetry")) loadRanking(); });

  $("profileForm")?.addEventListener("submit", async (event) => {
    event.preventDefault();
    const fc = $("profileCode").value.trim(), box = $("profileResult");
    if (!fcValid(fc)) { box.classList.remove("hidden"); box.textContent = "Confira o formato do Friend Code."; return; }
    box.classList.remove("hidden"); box.textContent = "Consultando perfil…";
    try {
      const p = await request("/profiles/" + encodeURIComponent(fc));
      if (!p.registered) { box.innerHTML = '<div><b>Perfil ainda não registrado</b><div class="profile-fc">' + esc(fc) + '</div></div><span class="status-pill muted">SEM BADGES</span>'; return; }
      box.innerHTML = '<div><div class="profile-name">' + renderCcTagPills(p.tags) + esc(p.displayName || "Jogador") + renderVerifiedLabel(p.verified, p.verifiedColor) + '</div><div class="profile-fc">' + esc(p.friendCode) + '</div><div class="profile-badges">' + (p.creator ? '<span class="creator-mark">CC</span><span class="small-muted">Criador de conteúdo</span>' : "") + (p.role === "owner" ? '<span class="status-pill">Proprietário</span>' : "") + '</div></div><div>' + (p.verified ? '<span class="status-pill">Perfil verificado</span>' : '<span class="status-pill muted">Não verificado</span>') + '</div><div class="profile-stats"><span><b>' + esc(p.matchesPlayed ?? 0) + '</b> partidas</span><span><b>' + esc(p.level ?? 1) + '</b> nível</span><span><b>—</b> derrotas</span><span><b>—</b> vitórias</span></div>';
    } catch (e) { box.textContent = e.message; }
  });



  let matchHistoryData = [];
  let matchHistoryLoading = false;
  let activeAccountView = "overview";

  function formatMatchDuration(seconds) {
    const total = Math.max(0, Number(seconds) || 0);
    const minutes = Math.floor(total / 60);
    const remaining = total % 60;
    return minutes + ":" + String(remaining).padStart(2, "0");
  }

  function formatMatchDate(value) {
    const date = value ? new Date(value) : null;
    return date && !Number.isNaN(date.getTime())
      ? date.toLocaleString("pt-BR", { dateStyle:"short", timeStyle:"short" })
      : "Data não informada";
  }

  function setAccountView(view) {
    activeAccountView = view === "matches" ? "matches" : "overview";
    const matchesView = activeAccountView === "matches";
    $("accountOverviewView")?.classList.toggle("hidden", matchesView);
    $("accountMatchesView")?.classList.toggle("hidden", !matchesView);
    document.querySelectorAll("[data-account-view]").forEach(button => {
      const selected = button.dataset.accountView === activeAccountView;
      button.classList.toggle("active", selected);
      button.setAttribute("aria-selected", selected ? "true" : "false");
    });
    if (matchesView) loadMatchHistory();
  }

  function renderMatchHistoryList() {
    const list = $("matchHistoryList");
    if (!list) return;
    if (!matchHistoryData.length) {
      list.innerHTML = '<div class="empty-state">Nenhuma partida detalhada foi registrada para sua conta ainda. As partidas concluídas daqui em diante aparecerão aqui.</div>';
      return;
    }

    const friendCode = getIdentityInfo()?.friendCode || "";
    list.innerHTML = matchHistoryData.map((match, index) => {
      const players = Array.isArray(match.players) ? match.players : [];
      const me = players.find(player => String(player.friendCode || "").toLowerCase() === String(friendCode).toLowerCase());
      const role = me?.role || "Participante";
      const xp = Number(match.xpEarned ?? 20);
      return '<button type="button" class="match-history-card" data-match-open="' + index + '">' +
        '<span class="match-history-card-main"><b class="match-history-card-title">Sala ' + esc(match.gameCode || "—") + '</b>' +
        '<span class="match-history-card-meta">' + esc(formatMatchDate(match.endedAt)) + ' · ' +
        esc(formatMatchDuration(match.durationSeconds)) + ' · ' + esc(players.length) + ' jogadores</span></span>' +
        '<span class="match-history-card-side"><b class="match-history-xp">+' + esc(xp) + ' XP</b>' +
        '<span class="match-history-role">' + esc(role) + '</span></span><span aria-hidden="true">›</span></button>';
    }).join("");
  }

  function renderMatchDetails(match) {
    const box = $("matchHistoryDetails");
    if (!box) return;
    const friendCode = getIdentityInfo()?.friendCode || "";
    const players = Array.isArray(match.players) ? match.players : [];
    const kills = Array.isArray(match.kills) ? match.kills : [];
    const me = players.find(player => String(player.friendCode || "").toLowerCase() === String(friendCode).toLowerCase());
    const role = me?.role || "Participante";
    const ownKills = kills.filter(kill => String(kill.killerFriendCode || "").toLowerCase() === String(friendCode).toLowerCase()).length;
    const ownDeaths = kills.filter(kill => String(kill.victimFriendCode || "").toLowerCase() === String(friendCode).toLowerCase()).length;
    const roleClass = value => String(value || "").toLowerCase().includes("impostor") ? "match-role-impostor" : "match-role-crew";
    const playerRows = players.map(player => {
      const state = player.isAliveAtEnd === true ? "Sobreviveu" : player.isAliveAtEnd === false ? "Foi eliminado" : "Estado não informado";
      return '<div class="match-player-row"><span><b>' + esc(player.displayName || "Jogador") + '</b>' +
        (String(player.friendCode || "").toLowerCase() === String(friendCode).toLowerCase() ? ' <small>(Você)</small>' : '') +
        '<br><small>' + esc(state) + '</small></span><span class="match-history-role ' + roleClass(player.role) + '">' + esc(player.role || "Papel não informado") + '</span></div>';
    }).join("");
    const killRows = kills.length ? kills.slice().sort((a,b)=>new Date(a.at||0)-new Date(b.at||0)).map(kill =>
      '<div class="match-kill-row"><span><b>' + esc(kill.killerName || "Jogador") + '</b> eliminou <b>' +
      esc(kill.victimName || "Jogador") + '</b></span><small>' + esc(kill.at ? new Date(kill.at).toLocaleTimeString("pt-BR",{hour:"2-digit",minute:"2-digit"}) : "") + '</small></div>'
    ).join("") : '<div class="match-empty-detail">Nenhuma eliminação foi registrada nesta partida.</div>';

    box.innerHTML =
      '<div class="match-details-heading"><div><div class="eyebrow">DETALHES DA PARTIDA</div><h4>Sala ' + esc(match.gameCode || "—") +
      '</h4><p>' + esc(formatMatchDate(match.startedAt)) + ' até ' + esc(formatMatchDate(match.endedAt)) +
      ' · Código ' + esc(String(match.matchId || "").slice(0,8)) + '</p></div><button type="button" class="button button-outline small" data-match-back>← Voltar</button></div>' +
      '<div class="match-detail-grid">' +
        '<div class="match-detail-stat"><b>+' + esc(match.xpEarned ?? 20) + '</b><span>XP ganho</span></div>' +
        '<div class="match-detail-stat"><b>' + esc(role) + '</b><span>Seu papel</span></div>' +
        '<div class="match-detail-stat"><b>' + esc(ownKills) + '</b><span>Eliminações</span></div>' +
        '<div class="match-detail-stat"><b>' + esc(ownDeaths) + '</b><span>Vezes eliminado</span></div>' +
      '</div>' +
      '<div class="match-detail-section"><h5>Jogadores e funções</h5><div class="match-player-list">' +
      (playerRows || '<div class="match-empty-detail">Lista de jogadores indisponível.</div>') + '</div></div>' +
      '<div class="match-detail-section"><h5>Quem eliminou quem</h5><div class="match-kill-list">' + killRows + '</div></div>' +
      '<p class="match-outcome-note">Partida concluída. O evento disponível no servidor registra papéis e eliminações, mas não informa com segurança a condição final de vitória; por isso, ela não é presumida.</p>';
    box.classList.remove("hidden");
  }

  async function loadMatchHistory(force = false) {
    const list = $("matchHistoryList");
    if (!list || matchHistoryLoading) return;
    if (matchHistoryData.length && !force) {
      renderMatchHistoryList();
      return;
    }
    matchHistoryLoading = true;
    list.innerHTML = '<div class="empty-state">Carregando suas partidas…</div>';
    try {
      const data = await accountRequest("/account/matches");
      matchHistoryData = Array.isArray(data?.matches) ? data.matches : [];
      renderMatchHistoryList();
      $("matchHistoryDetails")?.classList.add("hidden");
    } catch (e) {
      list.innerHTML = '<div class="empty-state">' + esc(e.message) + ' <button type="button" id="matchHistoryRetry">Tentar novamente</button></div>';
    } finally {
      matchHistoryLoading = false;
    }
  }

  document.addEventListener("click", event => {
    const tab = event.target.closest("[data-account-view]");
    if (tab) {
      setAccountView(tab.dataset.accountView);
      return;
    }
    const open = event.target.closest("[data-match-open]");
    if (open) {
      const index = Number(open.dataset.matchOpen);
      if (Number.isInteger(index) && matchHistoryData[index]) renderMatchDetails(matchHistoryData[index]);
      return;
    }
    if (event.target.closest("[data-match-back]")) {
      $("matchHistoryDetails")?.classList.add("hidden");
      return;
    }
    if (event.target.closest("#matchHistoryRetry")) loadMatchHistory(true);
  });
  $("matchHistoryRefresh")?.addEventListener("click", () => loadMatchHistory(true));

  let accountLoadPromise = null;
  async function loadAccount() {
    if (accountLoadPromise) return accountLoadPromise;
    accountLoadPromise = (async () => {
    const disconnected = $("accountDisconnected");
    const panel = $("accountPanel");
    if (!disconnected || !panel) return;

    if (!getIdentityInfo()) {
      setTermsGateVisible(false);
      disconnected.classList.remove("hidden");
      panel.classList.add("hidden");
      return;
    }

    try {
      const account = await accountRequest("/account");
      syncTermsGate(account);
      disconnected.classList.add("hidden");
      panel.classList.remove("hidden");
      window.dispatchEvent(new CustomEvent("eouser:account-loaded", { detail: account }));
      $("accountDisplayName").textContent = account.displayName || "Jogador";
      $("accountDisplayTags").innerHTML = renderCcTagPills(account.tags);
      $("accountDisplayVerified").innerHTML = renderVerifiedLabel(account.verified, account.verifiedColor);
      const accountVerifiedColorCard = $("accountVerifiedColorCard");
      if (accountVerifiedColorCard) {
        accountVerifiedColorCard.classList.toggle("hidden", !account.verified);
        if (account.verified) {
          const currentVerifiedColor = tagColorPalette[String(account.verifiedColor || "gray").toLowerCase()] ? String(account.verifiedColor || "gray").toLowerCase() : "gray";
          $("accountVerifiedColor").innerHTML = verifiedColorOptions(currentVerifiedColor);
          $("accountVerifiedBadgePreview").innerHTML = renderVerifiedLabel(true, currentVerifiedColor);
        }
      }
      $("accountFriendCode").textContent = account.friendCode || "";
      $("accountMatches").textContent = account.matchesPlayed ?? 0;
      const collected = new Set((account.collectedCodes || []).map(code => String(code).toUpperCase()));
      const activeRoomCode = String(account.activeRoomCode || "").toUpperCase();
      $("accountCodeCount").textContent = collected.size + " / 30";
      $("accountRole").textContent = account.role === "owner" ? "Proprietário" : account.creator ? "CC" : account.verified ? "Verificado" : "Jogador";
      $("accountBadges").innerHTML =
        (account.creator ? '<span class="creator-mark">CC</span>' : '');
      $("accountDisplayNameInput").value = account.displayName || "";

      const catalog = Array.isArray(account.codeCatalog) ? account.codeCatalog : [];
      const categories = ["Fácil", "Médio", "Difícil", "Insano", "Mega Insano", "Ultra", "????"];
      const chances = Array.isArray(account.codeCategoryChances) ? account.codeCategoryChances : [];
      $("accountCodeCollection").innerHTML = categories.map(category => {
        const codes = catalog.filter(item => item.category === category);
        if (!codes.length) return "";
        const chance = chances.find(item => item.category === category)?.chancePercent ?? 0;
        return '<section class="account-code-category"><div class="account-code-category-title"><h4>' +
          esc(category) + '</h4><span>' + codes.filter(item => collected.has(String(item.code).toUpperCase())).length +
          ' / ' + codes.length + ' · ' + esc(chance) + '% por partida</span></div><div class="account-code-items">' +
          codes.map(item => {
            const owned = collected.has(String(item.code).toUpperCase());
            const code = String(item.code || "").toUpperCase();
            const action = !owned ? "" : code === activeRoomCode
              ? '<span class="account-code-active">EM USO NAS SUAS SALAS</span>'
              : '<button class="button button-outline small" type="button" data-use-room-code="' + esc(code) + '">Usar nas minhas salas</button>';
            return '<article class="account-code-card ' + (owned ? 'collected' : 'locked') + '">' +
              '<div class="account-code-state">' + (owned ? '✓ COLETADO' : 'NÃO COLETADO') + '</div>' +
              '<b>' + esc(item.name) + '</b><strong>' + esc(code) + '</strong>' + action + '</article>';
          }).join("") + '</div></section>';
      }).join("") || '<div class="empty-state">O catálogo de códigos ainda não foi carregado.</div>';
      const lastReward = account.lastCodeReward;
      $("accountLastReward").innerHTML = lastReward
        ? '<b>Último sorteio:</b> <strong>' + esc(lastReward.code) + '</strong> · ' + esc(lastReward.name) + ' (' + esc(lastReward.category) + ')'
        : 'Finalize uma partida na região para participar do sorteio de códigos.';
    } catch (e) {
      panel.classList.add("hidden");
      disconnected.classList.remove("hidden");
      disconnected.innerHTML = '<b>Não foi possível carregar sua conta</b><p>' + esc(e.message) +
        '</p><p>Digite /site novamente no jogo para gerar um novo link de acesso.</p>';
    }
    })();
    try {
      return await accountLoadPromise;
    } finally {
      accountLoadPromise = null;
    }
  }


  $("accountCodeCollection")?.addEventListener("click", async event => {
    const button = event.target.closest("[data-use-room-code]");
    if (!button) return;
    const roomCode = button.dataset.useRoomCode || "";
    button.disabled = true;
    try {
      await accountRequest("/account/room-code", {
        method:"POST",
        body:JSON.stringify({ roomCode })
      });
      await loadAccount();
      toast("Código " + roomCode + " ativado. Ele será usado nas próximas salas que você criar.");
    } catch (e) {
      toast(e.message);
    } finally {
      button.disabled = false;
    }
  });

  let ccPanelLoading = false;
  async function loadCcPanel() {
    const info = getIdentityInfo();
    const denied = $("ccAccessDenied"), dashboard = $("ccDashboard");
    if (!denied || !dashboard) return;
    const allowed = !!(info && (info.creator || info.owner || info.role === "owner"));
    if (!allowed) {
      denied.classList.remove("hidden");
      dashboard.classList.add("hidden");
      return;
    }
    if (ccPanelLoading) return;
    ccPanelLoading = true;
    denied.classList.add("hidden");
    dashboard.classList.remove("hidden");
    try {
      const data = await accountRequest("/cc/dashboard");
      const managed = Array.isArray(data.managedTags) ? data.managedTags : [];
      const history = Array.isArray(data.history) ? data.history : [];
      $("ccDisplayName").textContent = data.displayName || "Criador";
      $("ccFriendCode").textContent = data.friendCode || "";
      $("ccManagedCount").textContent = managed.length;
      $("ccPlayerCount").textContent = new Set(managed.map(item => item.friendCode)).size;
      $("ccHistoryCount").textContent = history.length;
      const verifiedColorCard = $("ccVerifiedColorCard");
      if (verifiedColorCard) {
        verifiedColorCard.classList.toggle("hidden", !data.verified);
        if (data.verified) {
          const currentColor = tagColorPalette[String(data.verifiedColor || "gray").toLowerCase()] ? String(data.verifiedColor || "gray").toLowerCase() : "gray";
          $("ccVerifiedColor").innerHTML = verifiedColorOptions(currentColor);
          $("ccVerifiedBadgePreview").innerHTML = renderVerifiedLabel(true, currentColor);
        }
      }
      $("ccManagedTags").innerHTML = managed.length ? managed.map(item => {
        const color = tagColorPalette[String(item.color || "").toLowerCase()] ? String(item.color).toLowerCase() : "mint";
        const color2 = tagColorPalette[String(item.color2 || "").toLowerCase()] ? String(item.color2).toLowerCase() : "null";
        return '<div class="admin-row"><div><span class="cc-player-tag' + (color2 !== "null" ? ' dual' : '') + '"' + tagStyleAttribute(color, color2) + '>[' + esc(item.name) + ']</span><p>' + esc(item.displayName || "Jogador") + ' · ' + esc(item.friendCode) + '</p></div><div class="admin-row-actions"><button class="button button-outline small" data-cc-edit-id="' + esc(item.id) + '" data-cc-edit-fc="' + esc(item.friendCode) + '" data-cc-edit-name="' + esc(item.name) + '" data-cc-edit-color="' + color + '" data-cc-edit-color2="' + color2 + '">Editar</button><button class="button button-danger small" data-cc-delete-id="' + esc(item.id) + '" data-cc-delete-fc="' + esc(item.friendCode) + '">Remover</button></div></div>';
      }).join("") : '<div class="empty-state">Você ainda não criou nenhuma tag.</div>';
      const actionLabels = { created:"Criou", updated:"Editou", removed:"Removeu" };
      $("ccAuditHistory").innerHTML = history.length ? history.map(item => {
        const date = item.at ? new Date(item.at).toLocaleString("pt-BR") : "Data indisponível";
        return '<div class="cc-history-row"><div><b>' + esc(actionLabels[item.action] || item.action) + ' [' + esc(item.tagName) + ']</b><p>Jogador: ' + esc(item.friendCode) + '</p></div><span class="cc-history-time">' + esc(date) + '</span></div>';
      }).join("") : '<div class="empty-state">Nenhuma alteração registrada ainda.</div>';
    } catch (e) {
      denied.classList.remove("hidden");
      denied.innerHTML = '<b>Não foi possível abrir o Painel CC</b><p>' + esc(e.message) + '</p><p>Confirme se o perfil está aprovado como CC e entre novamente usando /site no jogo.</p>';
      dashboard.classList.add("hidden");
    } finally { ccPanelLoading = false; }
  }

  $("ccPlayerSearchForm")?.addEventListener("submit", async event => {
    event.preventDefault();
    const query = $("ccPlayerQuery").value.trim();
    const results = $("ccPlayerResults");
    results.innerHTML = '<div class="empty-state">Pesquisando jogadores…</div>';
    try {
      const data = await accountRequest("/cc/players?q=" + encodeURIComponent(query));
      const players = Array.isArray(data) ? data : [];
      results.innerHTML = players.length ? players.map(player =>
        '<div class="cc-player-result"><div><b>' + esc(player.displayName || player.friendCode) + renderVerifiedLabel(player.verified, player.verifiedColor) + '</b><p>' + esc(player.friendCode) + ' · ' + (player.verified ? "Verificado" : "Sem verificação") + (player.creator ? " · CC" : "") + '</p>' + renderCcTagPills(player.tags) + '</div><button class="button button-outline small" type="button" data-cc-use-fc="' + esc(player.friendCode) + '">Selecionar jogador</button></div>'
      ).join("") : '<div class="empty-state">Nenhum jogador encontrado. Confira o Friend Code.</div>';
    } catch (e) { results.innerHTML = '<div class="empty-state">' + esc(e.message) + '</div>'; }
  });

  function resetCcTagForm() {
    $("ccTagForm")?.reset();
    $("ccTagId").value = "";
    $("ccTagFormTitle").textContent = "Criar etiqueta";
    $("ccTagSave").textContent = "Salvar tag";
    $("ccTagCancel").classList.add("hidden");
    updateCcTagPreview();
  }
  function updateCcTagPreview() {
    const name = $("ccTagName")?.value.trim() || "TAG";
    const color = $("ccTagColor")?.value || "mint";
    const color2 = $("ccTagColor2")?.value || "null";
    const preview = $("ccTagPreview");
    if (!preview) return;
    preview.className = "cc-tag-preview" + (color2 !== "null" ? " dual" : "");
    applyTagStyle(preview, color, color2);
    preview.textContent = "[" + name + "]";
  }
  $("ccTagName")?.addEventListener("input", updateCcTagPreview);
  $("ccTagColor")?.addEventListener("change", updateCcTagPreview);
  $("ccTagColor2")?.addEventListener("change", updateCcTagPreview);
  $("ccTagCancel")?.addEventListener("click", resetCcTagForm);
  $("ccVerifiedColor")?.addEventListener("change", () => {
    $("ccVerifiedBadgePreview").innerHTML = renderVerifiedLabel(true, $("ccVerifiedColor").value);
  });
  $("ccVerifiedColorForm")?.addEventListener("submit", async event => {
    event.preventDefault();
    const button = event.currentTarget.querySelector('button[type="submit"]');
    button.disabled = true;
    try {
      const color = $("ccVerifiedColor").value;
      await accountRequest("/account/verified-color", { method:"POST", body:JSON.stringify({ color }) });
      $("ccVerifiedColorFeedback").textContent = "Cor do selo atualizada.";
      await Promise.all([loadCcPanel(), loadAccount(), loadRanking(), loadRooms()]);
      toast("Cor do seu verificado atualizada.");
    } catch (e) {
      $("ccVerifiedColorFeedback").textContent = e.message;
    } finally { button.disabled = false; }
  });
  $("ccTagForm")?.addEventListener("submit", async event => {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    const body = {
      friendCode:String(form.get("friendCode") || "").trim(),
      name:String(form.get("name") || "").trim(),
      color:String(form.get("color") || "mint"),
      color2:String(form.get("color2") || "null"),
      tagId:String(form.get("tagId") || "")
    };
    if (!fcValid(body.friendCode)) return toast("Friend Code inválido.");
    const button = $("ccTagSave");
    button.disabled = true;
    try {
      await accountRequest("/cc/tags", { method:"POST", body:JSON.stringify(body) });
      resetCcTagForm();
      await Promise.all([loadCcPanel(), loadAccount(), loadRooms()]);
      toast("Tag salva no perfil do jogador.");
    } catch (e) { toast(e.message); }
    finally { button.disabled = false; }
  });

  $("ccDashboard")?.addEventListener("click", async event => {
    const use = event.target.closest("[data-cc-use-fc]");
    const edit = event.target.closest("[data-cc-edit-id]");
    const remove = event.target.closest("[data-cc-delete-id]");
    if (use) {
      $("ccTagFriendCode").value = use.dataset.ccUseFc || "";
      $("ccTagFriendCode").focus();
      $("ccTagName").focus();
      toast("Jogador selecionado.");
      return;
    }
    if (edit) {
      $("ccTagId").value = edit.dataset.ccEditId || "";
      $("ccTagFriendCode").value = edit.dataset.ccEditFc || "";
      $("ccTagName").value = edit.dataset.ccEditName || "";
      $("ccTagColor").value = edit.dataset.ccEditColor || "mint";
      $("ccTagColor2").value = edit.dataset.ccEditColor2 || "null";
      $("ccTagFormTitle").textContent = "Editar etiqueta";
      $("ccTagSave").textContent = "Atualizar tag";
      $("ccTagCancel").classList.remove("hidden");
      updateCcTagPreview();
      $("ccTagForm").scrollIntoView({ behavior:"smooth", block:"center" });
      return;
    }
    if (remove) {
      if (!confirm("Remover esta tag do perfil do jogador?")) return;
      try {
        await accountRequest("/cc/tags/delete", { method:"POST", body:JSON.stringify({
          friendCode:remove.dataset.ccDeleteFc, tagId:remove.dataset.ccDeleteId
        }) });
        await Promise.all([loadCcPanel(), loadAccount(), loadRooms()]);
        toast("Tag removida.");
      } catch (e) { toast(e.message); }
    }
  });

  $("accountVerifiedColor")?.addEventListener("change", () => {
    $("accountVerifiedBadgePreview").innerHTML = renderVerifiedLabel(true, $("accountVerifiedColor").value);
  });
  $("accountVerifiedColorForm")?.addEventListener("submit", async event => {
    event.preventDefault();
    const button = event.currentTarget.querySelector('button[type="submit"]');
    button.disabled = true;
    try {
      const color = $("accountVerifiedColor").value;
      await accountRequest("/account/verified-color", { method:"POST", body:JSON.stringify({ color }) });
      $("accountVerifiedColorFeedback").textContent = "Cor do selo atualizada.";
      await Promise.all([loadAccount(), loadRanking(), loadRooms()]);
      toast("Cor do seu verificado atualizada.");
    } catch (e) {
      $("accountVerifiedColorFeedback").textContent = e.message;
    } finally { button.disabled = false; }
  });

  $("accountProfileForm")?.addEventListener("submit", async event => {
    event.preventDefault();
    const form = event.currentTarget;
    const displayName = String(new FormData(form).get("displayName") || "").trim();
    const button = form.querySelector('button[type="submit"]');
    button.disabled = true;
    try {
      const result = await accountRequest("/account/profile", {
        method: "POST",
        body: JSON.stringify({ displayName })
      });
      $("accountDisplayName").textContent = result.displayName;
      setFeedback("accountProfileFeedback", "Nome do portal atualizado.");
    } catch (e) {
      setFeedback("accountProfileFeedback", e.message, true);
    } finally {
      button.disabled = false;
    }
  });

  $("accountLogout")?.addEventListener("click", async () => {
    try { await supabaseClient?.auth.signOut(); } catch { }
    setTermsGateVisible(false);
    localStorage.removeItem(identityInfoKey);
    $("accountPanel")?.classList.add("hidden");
    $("accountDisconnected")?.classList.remove("hidden");
    $("accountDisconnected").innerHTML = '<b>Conta desconectada</b><p>Digite /site em uma sala da região EoUser-BR para entrar novamente.</p>';
    toast("Conta desconectada deste navegador.");
  });

  $("termsConsent")?.addEventListener("change", () => {
    const button = $("acceptTermsButton");
    if (button) button.disabled = !$("termsConsent").checked;
  });
  $("acceptTermsButton")?.addEventListener("click", async () => {
    const button = $("acceptTermsButton");
    if (!$("termsConsent")?.checked) return;
    button.disabled = true;
    setFeedback("termsFeedback", "Registrando sua aceitação…");
    try {
      const result = await accountRequest("/account/accept-terms", {
        method: "POST", body: JSON.stringify({ version: TERMS_VERSION })
      });
      syncTermsGate({ termsAccepted: result.termsAccepted, termsVersion: result.termsVersion });
      setFeedback("termsFeedback", "Aceitação registrada. Você já pode voltar para a região.");
      toast("Termos aceitos. Acesso liberado!");
      await loadAccount();
    } catch (e) {
      setFeedback("termsFeedback", e.message, true);
      button.disabled = !$("termsConsent").checked;
    }
  });

  function showAdminDashboard(show) {
    $("adminLoginCard").classList.toggle("hidden", show);
    $("adminDashboard").classList.toggle("hidden", !show);
  }
  function logoutAdmin(clear = true) {
    if (clear) sessionStorage.removeItem(tokenKey);
    showAdminDashboard(false);
    if (clear) toast("Sessão encerrada.");
  }
  $("adminLogout")?.addEventListener("click", () => logoutAdmin(true));
  $("adminLoginForm")?.addEventListener("submit", async (event) => {
    event.preventDefault();
    const form = event.currentTarget;
    const password = String(new FormData(form).get("password") || "");
    const button = form.querySelector("button"); button.disabled = true;
    try {
      const identityToken = await getSupabaseAccessToken();
      const result = await request("/admin/login", {
        method:"POST",
        body:JSON.stringify({ identityToken, password })
      });
      sessionStorage.setItem(tokenKey, result.token);
      showAdminDashboard(true); setFeedback("adminLoginFeedback", "");
      await loadAdminTab("overview"); toast("Acesso administrativo autorizado.");
    } catch (e) { setFeedback("adminLoginFeedback", e.message, true); }
    finally { button.disabled = false; }
  });
  async function adminRequest(path, method = "GET", body = null) {
    return request(path, { method, ...(body === null ? {} : { body:JSON.stringify(body) }) }, true);
  }
  async function loadAdminTab(tab) {
    document.querySelectorAll(".admin-tab").forEach(b => b.classList.toggle("active", b.dataset.adminTab === tab));
    document.querySelectorAll(".admin-pane").forEach(p => p.classList.toggle("hidden", p.id !== "admin-" + tab));
    try {
      if (tab === "overview") {
        const d = await adminRequest("/admin/status");
        $("adminStats").innerHTML = [
          ["Salas", d.totalGames ?? "—"], ["Jogadores", d.totalPlayers ?? "—"], ["Salas públicas", d.publicGames ?? "—"],
          ["Partidas em andamento", d.activeGames ?? "—"], ["Tempo ligado", esc(d.uptime ?? "—")], ["Runtime", esc(d.runtime ?? "—")]
        ].map(([label,value]) => '<div class="admin-stat"><b>' + value + '</b><span>' + label + '</span></div>').join("");
      }
      if (tab === "requests") {
        const data = await adminRequest("/admin/cc-requests");
        const items = Array.isArray(data) ? data : data.requests || [];
        $("adminRequests").innerHTML = items.length ? items.map(r => '<div class="admin-row"><div><b>' + esc(r.displayName || r.friendCode) + '</b><p>' + esc(r.friendCode) + ' · ' + esc(r.channelUrl) + '</p><p>' + esc(r.description || "") + '</p><p>Status: ' + esc(r.status) + '</p></div><div class="admin-row-actions">' + (r.status === "pending" ? '<button class="button button-light small" data-request-action="approve" data-id="' + esc(r.id) + '">Aprovar CC</button><button class="button button-outline small" data-request-action="reject" data-id="' + esc(r.id) + '">Recusar</button>' : "") + '</div></div>').join("") : '<div class="empty-state">Nenhuma solicitação de CC.</div>';
      }
      if (tab === "profiles") {
        const data = await adminRequest("/admin/profiles");
        const items = Array.isArray(data) ? data : data.profiles || [];
        $("adminProfiles").innerHTML = items.length ? items.map(p => '<div class="admin-row"><div><b>' + esc(p.displayName || p.friendCode) + '</b><p>' + esc(p.friendCode) + ' · ' + (p.verified ? "Verificado" : "Não verificado") + ' · ' + (p.creator ? "CC" : "Sem CC") + '</p></div><div class="admin-row-actions"><span class="status-pill ' + (p.role === "owner" ? "" : "muted") + '">' + esc(p.role || "jogador") + '</span>' + (p.verified ? '<select class="verified-color-admin-select" data-admin-verified-color>' + verifiedColorOptions(tagColorPalette[String(p.verifiedColor || "gray").toLowerCase()] ? String(p.verifiedColor || "gray").toLowerCase() : "gray") + '</select><button type="button" class="button button-outline small" data-admin-save-verified-color="' + esc(p.friendCode) + '">Salvar cor</button>' : '') + '</div></div>').join("") : '<div class="empty-state">Nenhum perfil cadastrado.</div>';
      }
      if (tab === "games") {
        const data = await adminRequest("/admin/games");
        const items = Array.isArray(data) ? data : data.games || [];
        $("adminGames").innerHTML = items.length ? items.map(g => '<div class="admin-row"><div><b>Sala ' + esc(g.code) + '</b><p>' + esc(g.state) + ' · ' + esc(g.playerCount) + '/' + esc(g.maxPlayers) + ' jogadores · Host: ' + esc(g.host) + '</p></div><div class="admin-row-actions"><button class="button button-outline small" data-game-public="' + esc(g.code) + '" data-public="' + (!g.isPublic) + '">' + (g.isPublic ? "Tornar privada" : "Tornar pública") + '</button><button class="button button-danger small" data-game-end="' + esc(g.code) + '">Encerrar sala</button></div></div>').join("") : '<div class="empty-state">Nenhuma sala ativa.</div>';
        const clientData = await adminRequest("/admin/clients");
        const clients = Array.isArray(clientData) ? clientData : (clientData.clients || clientData.items || []);
        $("adminClients").innerHTML = clients.length ? clients.map(c => {
          const id = c.clientId ?? c.id ?? c.clientID;
          const name = c.name || c.playerName || c.player?.name || "Jogador";
          const fc = c.friendCode || c.friendcode || c.player?.friendCode || "";
          const game = c.gameCode || c.game || "Fora de sala";
          return '<div class="admin-row"><div><b>' + esc(name) + '</b><p>Client ID: ' + esc(id ?? "—") + ' · ' + esc(fc) + ' · Sala: ' + esc(game) + '</p></div><div class="admin-row-actions">' + (id != null ? '<button class="button button-danger small" data-client-kick="' + esc(id) + '">Expulsar</button>' : '') + '</div></div>';
        }).join("") : '<div class="empty-state">Nenhum jogador conectado ou a API não retornou clientes.</div>';
        const banData = await adminRequest("/admin/bans");
        const bans = Array.isArray(banData) ? banData : [
          ...(Array.isArray(banData.ips) ? banData.ips.map(b => ({ ...b, value:b.ip || b.value || "IP" })) : []),
          ...(Array.isArray(banData.friendCodes) ? banData.friendCodes.map(b => ({ ...b, value:b.friendCode || b.value || b })) : [])
        ];
        $("adminBans").innerHTML = bans.length ? bans.map(b => {
          const value = b.value || b.friendCode || b.ip || b.target || "Banimento";
          return '<div class="admin-row"><div><b>' + esc(value) + '</b><p>' + esc(b.reason || "Sem motivo informado") + '</p></div><div class="admin-row-actions"><button class="button button-outline small" data-unban="' + esc(value) + '">Remover ban</button></div></div>';
        }).join("") : '<div class="empty-state">Nenhum banimento listado.</div>';
      }
      if (tab === "codes") {
        const data = await adminRequest("/admin/room-codes");
        const items = Array.isArray(data) ? data : data.mappings || [];
        $("roomCodesList").innerHTML = items.length ? items.map(item =>
          '<div class="admin-row"><div><b>' + esc(item.roomCode) + '</b><p>' + esc(item.friendCode) + '</p></div><div class="admin-row-actions"><button class="button button-outline small" data-roomcode-delete="' + esc(item.friendCode) + '">Remover</button></div></div>'
        ).join("") : '<div class="empty-state">Nenhum código personalizado configurado.</div>';
      }
    } catch (e) { toast(e.message); }
  }
  document.querySelectorAll(".admin-tab").forEach(btn => btn.addEventListener("click", () => loadAdminTab(btn.dataset.adminTab)));
  $("adminDashboard")?.addEventListener("click", async (event) => {
    const action = event.target.closest("[data-request-action]");
    const end = event.target.closest("[data-game-end]");
    const privacy = event.target.closest("[data-game-public]");
    const kick = event.target.closest("[data-client-kick]");
    const unban = event.target.closest("[data-unban]");
    const roomCodeDelete = event.target.closest("[data-roomcode-delete]");
    try {
      if (kick) {
        if (!confirm("Expulsar o jogador Client ID " + kick.dataset.clientKick + "?")) return;
        await adminRequest("/admin/kick", "POST", { clientId:Number(kick.dataset.clientKick), reason:"Ação administrativa EoUser-BR" });
        await loadAdminTab("games"); toast("Comando de expulsão enviado.");
      }
      if (unban) {
        if (!confirm("Remover o banimento de " + unban.dataset.unban + "?")) return;
        await adminRequest("/admin/unban/fc", "POST", { value:unban.dataset.unban });
        await loadAdminTab("games"); toast("Solicitação de remoção enviada.");
      }
      if (roomCodeDelete) {
        if (!confirm("Remover o código personalizado de " + roomCodeDelete.dataset.roomcodeDelete + "?")) return;
        await adminRequest("/admin/room-codes/delete", "POST", { friendCode:roomCodeDelete.dataset.roomcodeDelete });
        await loadAdminTab("codes"); toast("Código personalizado removido.");
      }
      if (action) {
        await adminRequest("/admin/cc-requests/" + encodeURIComponent(action.dataset.id) + "/" + action.dataset.requestAction, "POST", {});
        await loadAdminTab("requests"); toast("Solicitação atualizada.");
      }
      if (end) {
        if (!confirm("Encerrar a sala " + end.dataset.gameEnd + "?")) return;
        await adminRequest("/admin/game/end", "POST", { gameCode:end.dataset.gameEnd, reason:"Encerrada pelo Admin Panel EoUser-BR" });
        await loadAdminTab("games"); toast("Comando enviado.");
      }
      if (privacy) {
        await adminRequest("/admin/game/public", "POST", { gameCode:privacy.dataset.gamePublic, isPublic:privacy.dataset.public === "true" });
        await loadAdminTab("games"); toast("Privacidade atualizada.");
      }
    } catch (e) { toast(e.message); }
  });
  $("adminProfiles")?.addEventListener("click", async event => {
    const button = event.target.closest("[data-admin-save-verified-color]");
    if (!button) return;
    const row = button.closest(".admin-row");
    const select = row?.querySelector("[data-admin-verified-color]");
    if (!select) return;
    button.disabled = true;
    try {
      await adminRequest("/admin/profiles/verified-color", "POST", {
        friendCode:button.dataset.adminSaveVerifiedColor,
        color:select.value
      });
      await loadAdminTab("profiles");
      toast("Cor do selo atualizada.");
    } catch (e) { toast(e.message); }
    finally { button.disabled = false; }
  });
  $("profileAdminForm")?.addEventListener("submit", async (event) => {
    event.preventDefault();
    const data = Object.fromEntries(new FormData(event.currentTarget).entries());
    try {
      await adminRequest("/admin/profiles/status", "POST", { friendCode:data.friendCode.trim(), field:data.field, enabled:data.enabled === "true" });
      await loadAdminTab("profiles"); toast("Status do perfil atualizado.");
    } catch (e) { toast(e.message); }
  });
  $("roomCodeForm")?.addEventListener("submit", async (event) => {
    event.preventDefault();
    const data = Object.fromEntries(new FormData(event.currentTarget).entries());
    data.friendCode = String(data.friendCode || "").trim();
    data.roomCode = String(data.roomCode || "").trim().toUpperCase();
    if (!fcValid(data.friendCode)) return toast("Friend Code inválido.");
    if (!/^(?:[A-Z]{4}|[A-Z]{6})$/.test(data.roomCode)) return toast("Use um código de 4 ou 6 letras.");
    try {
      await adminRequest("/admin/room-codes", "POST", data);
      event.currentTarget.reset(); await loadAdminTab("codes");
      toast("Código personalizado salvo.");
    } catch (e) { toast(e.message); }
  });
  $("banForm")?.addEventListener("submit", async (event) => {
    event.preventDefault();
    const data = Object.fromEntries(new FormData(event.currentTarget).entries());
    data.friendCode = String(data.friendCode || "").trim();
    if (!fcValid(data.friendCode)) return toast("Friend Code inválido.");
    if (!data.reason) data.reason = "Banimento administrativo EoUser-BR";
    if (!data.duration) data.duration = null;
    try {
      await adminRequest("/admin/ban/fc", "POST", data);
      event.currentTarget.reset(); await loadAdminTab("games"); toast("Solicitação de banimento enviada.");
    } catch (e) { toast(e.message); }
  });
  $("gameMessageForm")?.addEventListener("submit", async (event) => {
    event.preventDefault();
    const data = Object.fromEntries(new FormData(event.currentTarget).entries());
    try {
      await adminRequest("/admin/game/message", "POST", data);
      setFeedback("gameMessageFeedback", "Mensagem enviada para a sala."); event.currentTarget.reset();
    } catch (e) { setFeedback("gameMessageFeedback", e.message, true); }
  });
  $("broadcastForm")?.addEventListener("submit", async (event) => {
    event.preventDefault();
    const message = new FormData(event.currentTarget).get("message");
    if (!String(message).trim()) return setFeedback("broadcastFeedback", "Digite uma mensagem.", true);
    try { const r = await adminRequest("/admin/broadcast", "POST", { message }); setFeedback("broadcastFeedback", "Mensagem enviada para " + (r.sent ?? "as") + " salas."); }
    catch (e) { setFeedback("broadcastFeedback", e.message, true); }
  });
  $("restartForm")?.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (!confirm("Reiniciar o servidor Empostor? Os jogadores serão desconectados.")) return;
    const message = new FormData(event.currentTarget).get("message");
    const button = event.currentTarget.querySelector("button"); button.disabled = true;
    try { await adminRequest("/admin/server/restart", "POST", { message }); setFeedback("restartFeedback", "Reinicialização solicitada. O servidor está reiniciando."); }
    catch (e) { setFeedback("restartFeedback", e.message, true); }
    finally { button.disabled = false; }
  });
  function ownerIdentity() {
    const info = getIdentityInfo();
    return !!(info && info.owner);
  }
  function ccIdentity() {
    const info = getIdentityInfo();
    return !!(info && (info.creator || info.owner || info.role === "owner"));
  }
  function syncRoleNavigation() {
    $("ccPanelNav")?.classList.toggle("hidden", !ccIdentity());
    $("ownerAdminNav")?.classList.toggle("hidden", !ownerIdentity());
  }

  function activateTab(tab) {
    const id = tab || "inicio";
    if ((id === "admin" && !ownerIdentity()) || (id === "cc-panel" && !ccIdentity())) {
      document.querySelectorAll("main > section").forEach(section => section.classList.toggle("hidden", section.id !== "inicio"));
      return;
    }
    document.querySelectorAll("main > section").forEach(section =>
      section.classList.toggle("hidden", section.id !== id));
    const group = id === "inicio" ? "inicio" : ["salas"].includes(id) ? "jogar" : ["ranking","criadores","ajuda"].includes(id) ? "ranking" : ["minha-conta","perfil","cc-panel","admin"].includes(id) ? "conta" : id;
    document.querySelectorAll("#mainNav a").forEach(link => {
      const target = link.getAttribute("href");
      const key = target === "#inicio" ? "inicio" : target === "#salas" ? "jogar" : target === "#ranking" ? "ranking" : target === "#minha-conta" ? "conta" : "";
      link.classList.toggle("active", key === group);
    });
    document.querySelectorAll(".section-tabs a").forEach(link => link.classList.toggle("active", link.getAttribute("href") === "#" + id));
  }

  function activateFromHash() {
    const requested = (window.location.hash || "#inicio").slice(1);
    activateTab(requested);
    if (requested === "criadores") loadCreatorVerification();
    if (requested === "ranking") loadRanking();
  }
  window.addEventListener("hashchange", activateFromHash);
  document.addEventListener("click", (event) => {
    const link = event.target.closest('a[href^="#"]');
    if (!link) return;
    const id = link.getAttribute("href").slice(1);
    if (!$(id)) return;
    if (id === "admin" && !ownerIdentity()) return;
    if (id === "cc-panel" && !ccIdentity()) return;
    event.preventDefault();
    history.replaceState(null, "", "#" + id);
    activateTab(id);
    if (id === "minha-conta") loadAccount();
    if (id === "criadores") loadCreatorVerification();
    if (id === "ranking") loadRanking();
    if (id === "cc-panel") loadCcPanel();
    $("mainNav")?.classList.remove("open");
  });

  async function exchangeSiteTicket() {
    const url = new URL(window.location.href);
    const ticket = url.searchParams.get("t");
    if (ticket) {
      try {
        const identity = await request("/tickets/exchange", {
          method:"POST", body:JSON.stringify({ ticket })
        });
        const session = await ensureSupabaseSession();
        supabaseClient.functions.setAuth(session.access_token);
        const { data: binding, error: bindingError } = await supabaseClient.functions.invoke(
          "bind-eouser-identity",
          { body: { identityToken: identity.identityToken } }
        );
        if (bindingError) throw new Error(bindingError.message || "Não foi possível vincular sua conta ao Supabase.");
        if (!binding?.ok) throw new Error(binding?.error || "O Supabase não confirmou o vínculo da conta.");
        const savedIdentity = { ...identity, friendCode: binding.friendCode || identity.friendCode };
        delete savedIdentity.identityToken;
        localStorage.setItem(identityInfoKey, JSON.stringify(savedIdentity));
        const termsStatus = await accountRequest("/account");
        syncTermsGate(termsStatus);
        syncRoleNavigation();
        url.searchParams.delete("t");
        history.replaceState(null, "", url.pathname + url.hash);
        if (identity.owner) {
          $("admin").classList.remove("hidden");
          history.replaceState(null, "", "#admin");
          activateTab("admin");
          toast("Identidade do proprietário confirmada. Digite sua senha.");
        } else if (identity.creator) {
          history.replaceState(null, "", "#cc-panel");
          activateTab("cc-panel");
          await loadCcPanel();
          toast("Conta CC conectada: " + (identity.displayName || identity.friendCode));
        } else {
          history.replaceState(null, "", "#minha-conta");
          activateTab("minha-conta");
          await loadAccount();
          toast("Conta conectada: " + (identity.displayName || identity.friendCode));
        }
      } catch (e) {
        url.searchParams.delete("t");
        history.replaceState(null, "", url.pathname + url.hash);
        toast(e.message);
      }
    } else {
      const info = getIdentityInfo();
      syncRoleNavigation();
      if (info && info.owner) {
        $("admin").classList.remove("hidden");
        if (getToken()) { showAdminDashboard(true); loadAdminTab("overview"); }
      }
      if (info) await loadAccount();
      if (info && (info.creator || info.owner || info.role === "owner")) loadCcPanel();
    }
    activateFromHash();
  }

  syncRoleNavigation();
  if (getToken() && ownerIdentity()) { showAdminDashboard(true); loadAdminTab("overview"); }
  $("year").textContent = new Date().getFullYear();
  refreshPublic();
  setInterval(refreshPublic, 45000);
  exchangeSiteTicket();
})();