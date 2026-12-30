(() => {
  "use strict";
  const API = "https://eouser-br.duckdns.org:20991/siteapi";
  const SUPABASE_URL = "https://esbykzqgrdfpivanbzui.supabase.co";
  const SUPABASE_KEY = ["sb_publishable_", "AMU5ct0hMPXfqTHbNEjzNw_pGHaq2VU"].join("");
  const supabase = window.supabase?.createClient(SUPABASE_URL, SUPABASE_KEY, {
    auth: { persistSession: true, autoRefreshToken: true, detectSessionInUrl: false }
  }) || null;
  const $ = id => document.getElementById(id);
  const esc = value => String(value ?? "").replace(/[&<>"']/g, ch => ({
    "&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"
  }[ch]));
  const getIdentity = () => {
    try { return JSON.parse(localStorage.getItem("eouserbr_site_identity_info") || "null"); }
    catch { return null; }
  };
  async function accessToken() {
    if (!supabase) throw new Error("A sessão do site não está disponível. Atualize a página.");
    const { data, error } = await supabase.auth.getSession();
    if (error) throw error;
    const token = data.session?.access_token;
    if (!token) throw new Error("Sua conta não está conectada. Digite /site novamente no jogo.");
    return token;
  }
  async function api(path, options = {}, account = false, admin = false) {
    const headers = new Headers(options.headers || {});
    if (options.body && !headers.has("Content-Type")) headers.set("Content-Type", "application/json");
    if (account) headers.set("Authorization", "Bearer " + await accessToken());
    if (admin) {
      const token = sessionStorage.getItem("eouserbr_admin_token") || "";
      if (!token) throw new Error("Entre no Admin Panel primeiro.");
      headers.set("Authorization", "Bearer " + token);
    }
    const controller = new AbortController();
    const timeout = setTimeout(() => controller.abort(), 15000);
    let response;
    try { response = await fetch(API + path, { ...options, headers, cache: "no-store", signal: controller.signal }); }
    catch (error) { if (error.name === "AbortError") throw new Error("A API demorou mais de 15 segundos para responder."); throw new Error("Não foi possível conectar à API do EoUser-BR."); }
    finally { clearTimeout(timeout); }
    const raw = await response.text();
    let data = {};
    try { data = raw ? JSON.parse(raw) : {}; } catch { data = { message: raw }; }
    if (!response.ok) {
      if (response.status === 429) throw new Error("Aguarde 30 segundos antes de enviar outra mensagem.");
      throw new Error(data.error || data.message || ("Erro HTTP " + response.status));
    }
    return data;
  }
  function toast(message) {
    const element = $("toast");
    if (!element) return;
    element.textContent = message;
    element.classList.add("show");
    clearTimeout(toast._timer);
    toast._timer = setTimeout(() => element.classList.remove("show"), 2600);
  }
  function dateLabel(value) {
    if (!value) return "Data indisponível";
    const date = new Date(value);
    return Number.isNaN(date.getTime()) ? "Data indisponível" : date.toLocaleString("pt-BR");
  }

  let rankingPlayers = [];
  let rankingUpdatedAt = null;
  function renderPodium() {
    const target = $("rankingPodium");
    if (!target) return;
    const top = rankingPlayers.slice(0, 3);
    if (!top.length) { target.innerHTML = ""; return; }
    target.innerHTML = top.map(player => {
      const position = Number(player.position);
      const tone = position === 1 ? "first" : position === 2 ? "second" : "third";
      const tag = position <= 3 ? '<span class="ranking-tag">[ T ' + position + ' ]</span>' : "";
      return '<article class="ranking-podium-card ' + tone + '">' +
        '<span class="ranking-podium-position">TOP ' + position + '</span>' +
        tag + '<strong>' + esc(player.displayName || player.friendCode) + '</strong>' +
        '<small>Nível ' + esc(player.level) + ' · ' + esc(player.matchesPlayed) + ' partidas</small>' +
        '<small>' + esc(player.friendCode) + '</small></article>';
    }).join("");
  }
  function renderRankingRows() {
    const target = $("rankingList");
    if (!target) return;
    const term = String($("rankingSearch")?.value || "").trim().toLocaleLowerCase("pt-BR");
    const filter = $("rankingFilter")?.value || "all";
    const sort = $("rankingSort")?.value || "rank";
    let players = rankingPlayers.filter(player => {
      const text = (String(player.displayName || "") + " " + String(player.friendCode || "")).toLocaleLowerCase("pt-BR");
      if (term && !text.includes(term)) return false;
      if (filter === "top3" && Number(player.position) > 3) return false;
      if (filter === "level50" && Number(player.level) < 50) return false;
      return true;
    });
    if (sort === "matches") players.sort((a,b) => Number(b.matchesPlayed)-Number(a.matchesPlayed) || Number(a.position)-Number(b.position));
    if (sort === "level") players.sort((a,b) => Number(b.level)-Number(a.level) || Number(b.matchesPlayed)-Number(a.matchesPlayed) || Number(a.position)-Number(b.position));
    if (sort === "name") players.sort((a,b) => String(a.displayName).localeCompare(String(b.displayName), "pt-BR"));
    if (!players.length) {
      target.innerHTML = '<div class="empty-state">Nenhum jogador corresponde a essa busca.</div>';
      return;
    }
    const myFc = String(getIdentity()?.friendCode || "").toLowerCase();
    target.innerHTML = players.map(player => {
      const position = Number(player.position);
      const current = String(player.friendCode || "").toLowerCase() === myFc;
      const rankTag = position <= 3 ? '<span class="ranking-tag">[ T ' + position + ' ]</span>' : "";
      return '<article class="ranking-row ranking-player-clickable ' + (current ? "current-player" : "") + '" data-ranking-profile="' + esc(player.friendCode) + '" role="button" tabindex="0" aria-label="Ver perfil de ' + esc(player.displayName || "Jogador") + '">' +
        '<span class="ranking-position">#' + esc(position) + '</span>' +
        '<div><div class="ranking-player-name">' + rankTag + ' ' + esc(player.displayName || "Jogador") + (current ? ' <small>VOCÊ</small>' : '') + '</div>' +
        '<div class="ranking-player-meta">' + esc(player.friendCode) + (player.lastPlayedAt ? ' · Última partida: ' + esc(dateLabel(player.lastPlayedAt)) : '') + '</div></div>' +
        '<div class="ranking-row-stats"><b>Nível ' + esc(player.level) + '</b><small>' + esc(player.matchesPlayed) + ' partidas</small></div>' +
        '<button class="ranking-copy" type="button" data-ranking-copy="' + esc(player.friendCode) + '">Copiar FC</button></article>';
    }).join("");
  }
  async function loadRanking() {
    const status = $("rankingStatus");
    const list = $("rankingList");
    const button = $("rankingRefresh");
    if (button) button.disabled = true;
    if (status) status.textContent = "Atualizando classificação…";
    try {
      const data = await api("/ranking");
      rankingPlayers = Array.isArray(data.players) ? data.players : [];
      rankingUpdatedAt = data.updatedAt || new Date().toISOString();
      renderPodium();
      renderRankingRows();
      if (status) status.textContent = rankingPlayers.length
        ? rankingPlayers.length + " jogadores com partidas registradas."
        : "O ranking aparecerá depois que as primeiras partidas forem concluídas.";
      if ($("rankingUpdated")) $("rankingUpdated").textContent = "Última atualização: " + dateLabel(rankingUpdatedAt);
    } catch (error) {
      if (list) list.innerHTML = '<div class="empty-state">Não foi possível carregar o Ranking. ' + esc(error.message) + '</div>';
      if (status) status.textContent = "Falha ao consultar o Ranking.";
    } finally {
      if (button) button.disabled = false;
    }
  }

  function renderMilestones(matches) {
    const target = $("accountMilestones");
    if (!target) return;
    const thresholds = [5, 10, 25, 50, 100, 250, 500];
    target.innerHTML = thresholds.map(value =>
      '<span class="account-milestone ' + (matches >= value ? "unlocked" : "") + '">' +
      (matches >= value ? "✓ " : "◇ ") + value + " partidas</span>"
    ).join("");
  }
  function renderAccountLevel(account) {
    const level = Math.max(1, Math.min(100, Number(account.level) || 1));
    const progress = level >= 100 ? 100 : Math.max(0, Math.min(100, Number(account.levelProgressPercent) || 0));
    const matches = Math.max(0, Number(account.matchesPlayed) || 0);
    if ($("accountLevel")) $("accountLevel").textContent = level;
    const bar = $("accountLevelProgress");
    if (bar) bar.style.width = progress + "%";
    const track = bar?.parentElement;
    if (track) track.setAttribute("aria-valuenow", String(progress));
    if ($("accountLevelMatches")) $("accountLevelMatches").textContent = level >= 100
      ? "Você alcançou o nível máximo"
      : (Number(account.matchesToNextLevel) || 0) + " partidas para o próximo nível";
    if ($("accountLevelHint")) $("accountLevelHint").textContent = level >= 100
      ? "Nível 100 alcançado. Todas as partidas continuam contando no seu histórico."
      : matches + " partidas concluídas · 5 partidas por nível · limite 100.";
    $("accountLevelMax")?.classList.toggle("hidden", level < 100);
    renderMilestones(matches);
  }

  async function loadCreatorVerification() {
    if (!$("creatorVerificationStatus")) return;
    try {
      const data = await api("/account/creator-verification", {}, true);
      const statusNames = {
        not_started:"NÃO INICIADO", code_created:"CÓDIGO CRIADO",
        waiting_for_code:"AGUARDANDO CÓDIGO", retry_required:"TENTE NOVAMENTE",
        verified:"VERIFICADO"
      };
      const status = data.status || "not_started";
      $("creatorVerificationStatus").textContent = statusNames[status] || status.toUpperCase();
      $("creatorVerificationStatus").classList.toggle("muted", status !== "verified");
      $("creatorVerificationCode").textContent = data.code || "Seu código ainda não foi gerado";
      $("creatorCopyButton")?.classList.toggle("hidden", !data.code);
      $("creatorGenerateButton")?.classList.toggle("hidden", !!data.code);
      $("creatorVerificationForm")?.classList.toggle("hidden", !data.code || status === "verified");
      if (data.channelUrl && $("creatorChannelUrl")) $("creatorChannelUrl").value = data.channelUrl;
      if (status === "verified") setCreatorFeedback("Canal confirmado. O selo de verificado já está ativo.");
      else if (status === "waiting_for_code") setCreatorFeedback("O código ainda não apareceu na página pública. Confira a descrição e tente novamente.");
      else if (status === "retry_required") setCreatorFeedback("Não foi possível consultar o YouTube na última tentativa. Você pode tentar novamente.");
    } catch (error) { setCreatorFeedback(error.message, true); }
  }
  function setCreatorFeedback(message, error = false) {
    const element = $("creatorVerificationFeedback");
    if (!element) return;
    element.textContent = message;
    element.classList.toggle("error", error);
  }
  $("creatorGenerateButton")?.addEventListener("click", async event => {
    const button = event.currentTarget;
    button.disabled = true;
    setCreatorFeedback("Gerando seu código exclusivo…");
    try {
      const data = await api("/account/creator-verification/start", { method:"POST", body:"{}" }, true);
      $("creatorVerificationCode").textContent = data.code;
      $("creatorGenerateButton").classList.add("hidden");
      $("creatorCopyButton")?.classList.remove("hidden");
      $("creatorVerificationForm")?.classList.remove("hidden");
      $("creatorVerificationStatus").textContent = "CÓDIGO CRIADO";
      $("creatorVerificationStatus").classList.add("muted");
      setCreatorFeedback(data.message || "Código criado. Coloque-o na descrição pública do canal.");
    } catch (error) { setCreatorFeedback(error.message, true); }
    finally { button.disabled = false; }
  });
  $("creatorCopyButton")?.addEventListener("click", async () => {
    const code = $("creatorVerificationCode")?.textContent || "";
    try { await navigator.clipboard.writeText(code); toast("Código copiado."); }
    catch { setCreatorFeedback("Não foi possível copiar automaticamente. Selecione o código e copie manualmente.", true); }
  });
  $("creatorVerificationForm")?.addEventListener("submit", async event => {
    event.preventDefault();
    const form = event.currentTarget;
    const button = $("creatorVerifyButton");
    button.disabled = true;
    setCreatorFeedback("Consultando a descrição pública do canal…");
    try {
      const result = await api("/account/creator-verification/submit", {
        method:"POST",
        body:JSON.stringify({ channelUrl:String(new FormData(form).get("channelUrl") || "").trim() })
      }, true);
      $("creatorVerificationStatus").textContent = result.verified ? "VERIFICADO" : (result.status || "PENDENTE").toUpperCase();
      $("creatorVerificationStatus").classList.toggle("muted", !result.verified);
      setCreatorFeedback(result.message || "Verificação consultada.", !result.verified);
      if (result.verified) {
        $("creatorVerificationForm").classList.add("hidden");
        toast("Seu perfil foi verificado!");
        window.dispatchEvent(new Event("eouser:refresh-account"));
      }
    } catch (error) { setCreatorFeedback(error.message, true); }
    finally { button.disabled = false; }
  });

  function renderTeamMessageHistory(messages) {
    const target = $("teamMessageHistory");
    if (!target) return;
    if (!Array.isArray(messages) || !messages.length) {
      target.innerHTML = '<div class="empty-state">Nenhuma mensagem enviada ainda.</div>';
      return;
    }
    target.innerHTML = messages.map(item =>
      '<article class="team-message-item"><b>' + esc(item.subject) +
      '<span class="status-pill ' + (item.status === "read" ? "" : "muted") + '">' +
      (item.status === "read" ? "LIDA PELA EQUIPE" : "ENVIADA") + '</span></b><p>' + esc(item.message) +
      '</p><small>' + esc(dateLabel(item.createdAt)) + '</small></article>'
    ).join("");
  }
  async function loadTeamMessages() {
    try { renderTeamMessageHistory(await api("/account/messages", {}, true)); }
    catch (error) { const target = $("teamMessageHistory"); if (target) target.innerHTML = '<div class="empty-state">' + esc(error.message) + '</div>'; }
  }
  $("teamMessageBody")?.addEventListener("input", event => {
    if ($("teamMessageCounter")) $("teamMessageCounter").textContent = event.currentTarget.value.length + " / 1200";
  });
  $("teamMessageForm")?.addEventListener("submit", async event => {
    event.preventDefault();
    const form = event.currentTarget;
    const fields = Object.fromEntries(new FormData(form).entries());
    const button = $("teamMessageSend");
    button.disabled = true;
    $("teamMessageFeedback").textContent = "Enviando mensagem…";
    try {
      const result = await api("/account/messages", { method:"POST", body:JSON.stringify(fields) }, true);
      $("teamMessageFeedback").textContent = result.message || "Mensagem enviada.";
      form.reset();
      if ($("teamMessageCounter")) $("teamMessageCounter").textContent = "0 / 1200";
      await loadTeamMessages();
      toast("Mensagem enviada para a equipe.");
    } catch (error) {
      $("teamMessageFeedback").textContent = error.message;
      $("teamMessageFeedback").classList.add("error");
    } finally { button.disabled = false; }
  });

  async function refreshAccountFeatures(account = null) {
    if (!$("accountPanel") || $("accountPanel").classList.contains("hidden")) return;
    if (account) renderAccountLevel(account);
    else {
      try { renderAccountLevel(await api("/account", {}, true)); }
      catch (error) { if ($("accountLevelHint")) $("accountLevelHint").textContent = error.message; return; }
    }
    await Promise.all([loadCreatorVerification(), loadTeamMessages()]);
  }
  window.addEventListener("eouser:account-loaded", event => refreshAccountFeatures(event.detail || null));
  window.addEventListener("eouser:refresh-account", () => refreshAccountFeatures());
  window.addEventListener("hashchange", () => {
    if (location.hash === "#minha-conta") setTimeout(() => refreshAccountFeatures(), 250);
    if (location.hash === "#ranking") loadRanking();
  });

  $("rankingRefresh")?.addEventListener("click", loadRanking);
  ["rankingSearch","rankingFilter","rankingSort"].forEach(id => {
    $(id)?.addEventListener(id === "rankingSearch" ? "input" : "change", () => renderRankingRows());
  });
  function openRankingProfile(friendCode) {
    const player = rankingPlayers.find(item => String(item.friendCode).toLowerCase() === String(friendCode).toLowerCase());
    if (!player) return;
    let panel = $("rankingProfilePanel");
    if (!panel) {
      panel = document.createElement("section");
      panel.id = "rankingProfilePanel";
      panel.className = "form-card ranking-profile-panel";
      panel.setAttribute("aria-live", "polite");
      $("ranking")?.appendChild(panel);
    }
    panel.innerHTML = '<div class="account-feature-heading"><div><div class="eyebrow">PERFIL DO JOGADOR</div><h3>' + esc(player.displayName || "Jogador") + '</h3><p>' + esc(player.friendCode) + '</p></div><button class="button button-outline small" type="button" data-ranking-profile-close>Fechar</button></div>' +
      '<div class="cc-dashboard-stats"><article class="admin-stat"><b>' + esc(player.matchesPlayed ?? 0) + '</b><span>PARTIDAS NO EoUSER-BR</span></article><article class="admin-stat"><b>' + esc(player.level ?? 1) + '</b><span>NÍVEL</span></article><article class="admin-stat"><b>—</b><span>DERROTAS NO EoUSER-BR</span></article><article class="admin-stat"><b>—</b><span>VITÓRIAS NO EoUSER-BR</span></article></div><p class="small-muted">Vitórias e derrotas ainda não são registradas pelo servidor; por isso não exibimos números inventados.</p>';
    panel.classList.remove("hidden");
    panel.scrollIntoView({behavior:"smooth",block:"center"});
  }
  $("rankingList")?.addEventListener("click", async event => {
    const copy = event.target.closest("[data-ranking-copy]");
    if (copy) {
      event.stopPropagation();
      try { await navigator.clipboard.writeText(copy.dataset.rankingCopy); toast("Friend Code copiado."); }
      catch { toast("Não foi possível copiar. Friend Code: " + copy.dataset.rankingCopy); }
      return;
    }
    if (event.target.closest("[data-ranking-profile-close]")) {
      $("rankingProfilePanel")?.classList.add("hidden");
      return;
    }
    const row = event.target.closest("[data-ranking-profile]");
    if (row) openRankingProfile(row.dataset.rankingProfile);
  });
  $("rankingList")?.addEventListener("keydown", event => {
    if ((event.key === "Enter" || event.key === " ") && event.target.matches("[data-ranking-profile]")) {
      event.preventDefault();
      openRankingProfile(event.target.dataset.rankingProfile);
    }
  });

  $("adminDashboard")?.addEventListener("click", async event => {
    const button = event.target.closest("[data-community-message-read]");
    if (!button) return;
    button.disabled = true;
    try {
      await api("/admin/messages/" + encodeURIComponent(button.dataset.communityMessageRead) + "/read", { method:"POST", body:"{}" }, false, true);
      await loadAdminMessages();
    } catch (error) { toast(error.message); }
    finally { button.disabled = false; }
  });
  async function loadAdminMessages() {
    const target = $("adminCommunityMessages");
    if (!target) return;
    try {
      const items = await api("/admin/messages", {}, false, true);
      target.innerHTML = items.length ? items.map(item =>
        '<article class="admin-row admin-message-row"><div><b>' + esc(item.subject) + '</b>' +
        '<p>' + esc(item.displayName) + ' · ' + esc(item.friendCode) + ' · ' + esc(dateLabel(item.createdAt)) + '</p>' +
        '<div class="admin-message-body">' + esc(item.message) + '</div><span class="status-pill ' +
        (item.status === "read" ? "" : "muted") + '">' + (item.status === "read" ? "LIDA" : "NOVA") + '</span></div>' +
        (item.status === "new" ? '<button class="button button-outline small" type="button" data-community-message-read="' + esc(item.id) + '">Marcar como lida</button>' : '') +
        '</article>'
      ).join("") : '<div class="empty-state">Nenhuma mensagem recebida.</div>';
    } catch (error) { target.innerHTML = '<div class="empty-state">' + esc(error.message) + '</div>'; }
  }
  document.querySelectorAll('[data-admin-tab="messages"]').forEach(button =>
    button.addEventListener("click", () => setTimeout(loadAdminMessages, 0))
  );

  $("profileForm")?.addEventListener("submit", () => {
    setTimeout(async () => {
      const code = String($("profileCode")?.value || "").trim();
      if (!code) return;
      try {
        const profile = await api("/profiles/" + encodeURIComponent(code));
        const box = $("profileResult");
        if (!box || !profile.registered) return;
        const meta = '<div class="community-profile-meta"><span>Nível <b>' + esc(profile.level) +
          '</b></span><span>Partidas <b>' + esc(profile.matchesPlayed) +
          '</b></span><span>' + (profile.rankPosition ? ' [ T ' + esc(profile.rankPosition) + ' ]' : 'Fora do Top 3') + '</span></div>';
        box.querySelector(".community-profile-meta")?.remove();
        box.insertAdjacentHTML("beforeend", meta);
      } catch { /* existing profile lookup already displays its own error state */ }
    }, 350);
  });

  if (location.hash === "#ranking") loadRanking();
  const currentIdentity = getIdentity();
  if (currentIdentity && location.hash === "#minha-conta") setTimeout(() => refreshAccountFeatures(), 300);
})();