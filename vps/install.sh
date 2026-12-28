#!/usr/bin/env bash
set -Eeuo pipefail

REPO_ARCHIVE="https://github.com/EoUserMan/EoUser-BR/archive/refs/heads/main.tar.gz"
SRC_DIR="/opt/eouser-br-site-src"
DOTNET_DIR="/opt/eouser-br-dotnet"
API_DIR="/opt/eouser-br-site-api"
API_PUBLISH="$API_DIR/publish"
DATA_DIR="/var/lib/eouser-br-site-api"
CONFIG="/opt/eouser-br/config.json"
CADDY_FILE="/etc/caddy/Caddyfile"
SERVICE_NAME="eouser-br.service"
API_SERVICE="eouser-br-site-api.service"
OWNER_FC="closense#5474"

say() { printf '\n[ EoUser-BR ] %s\n' "$*"; }
fail() { printf '\nERRO: %s\n' "$*" >&2; exit 1; }

[[ "$(id -u)" -eq 0 ]] || fail "Execute este instalador como root."
command -v systemctl >/dev/null 2>&1 || fail "systemd não foi encontrado."
[[ -f "$CONFIG" ]] || fail "Não encontrei $CONFIG. Confira o caminho do Empostor."
systemctl cat "$SERVICE_NAME" >/dev/null 2>&1 || fail "O serviço $SERVICE_NAME não existe."
[[ -f "$CADDY_FILE" ]] || fail "Não encontrei $CADDY_FILE."

say "Instalando ferramentas necessárias..."
export DEBIAN_FRONTEND=noninteractive
apt-get update -y
apt-get install -y curl ca-certificates tar gzip python3 sudo

say "Baixando os arquivos do site..."
mkdir -p "$SRC_DIR"
TMP_ARCHIVE="$(mktemp)"
TMP_EXTRACT="$(mktemp -d)"
curl -fsSL "$REPO_ARCHIVE" -o "$TMP_ARCHIVE"
tar -xzf "$TMP_ARCHIVE" --strip-components=1 -C "$TMP_EXTRACT"
[[ -f "$TMP_EXTRACT/server-api/Program.cs" && -f "$TMP_EXTRACT/plugin/EoUserBRPlugin.csproj" ]] || fail "O repositório baixado não contém a API ou o plugin esperados."
cp -a "$TMP_EXTRACT/." "$SRC_DIR/"
rm -rf "$TMP_ARCHIVE" "$TMP_EXTRACT"

say "Verificando a senha do Admin Panel do Empostor..."
if python3 - "$CONFIG" <<'PY'
import json, sys
with open(sys.argv[1], encoding="utf-8") as f:
    cfg = json.load(f)
password = (cfg.get("Admin") or {}).get("Password", "")
sys.exit(0 if not password or password in ("CHANGE-ME", "admin123") else 1)
PY
then
  printf 'A senha atual do Admin Panel está vazia ou é padrão.\n'
  printf 'Crie uma senha forte (mínimo 14 caracteres). Ela não será exibida.\n'
  while true; do
    read -r -s -p "Nova senha do Admin Panel: " ADMIN_PASSWORD </dev/tty
    printf '\n'
    [[ "${#ADMIN_PASSWORD}" -ge 14 ]] && break
    printf 'Use pelo menos 14 caracteres.\n'
  done
  read -r -s -p "Repita a senha: " ADMIN_CONFIRM </dev/tty
  printf '\n'
  [[ "$ADMIN_PASSWORD" == "$ADMIN_CONFIRM" ]] || fail "As senhas não coincidem. Nenhuma senha foi alterada."
  EOUSER_NEW_ADMIN_PASSWORD="$ADMIN_PASSWORD" python3 - "$CONFIG" <<'PY'
import json, os, sys
path = sys.argv[1]
with open(path, encoding="utf-8") as f:
    cfg = json.load(f)
cfg.setdefault("Admin", {})["Password"] = os.environ["EOUSER_NEW_ADMIN_PASSWORD"]
with open(path, "w", encoding="utf-8") as f:
    json.dump(cfg, f, ensure_ascii=False, indent=2)
    f.write("\n")
PY
  unset ADMIN_PASSWORD ADMIN_CONFIRM
  say "Senha do Admin Panel configurada no config.json."
else
  say "Já existe uma senha personalizada. Ela será mantida."
fi

say "Configurando o caminho do plugin no Empostor..."
python3 - "$CONFIG" <<'PY'
import json, sys
path = sys.argv[1]
with open(path, encoding="utf-8") as f:
    cfg = json.load(f)
plugin = cfg.setdefault("PluginLoader", {})
paths = plugin.setdefault("Paths", [])
plugin_path = "/opt/eouser-br/plugins"
if plugin_path not in paths:
    paths.append(plugin_path)
with open(path, "w", encoding="utf-8") as f:
    json.dump(cfg, f, ensure_ascii=False, indent=2)
    f.write("\\n")
PY

say "Instalando o .NET 8 SDK se necessário..."
mkdir -p "$DOTNET_DIR"
if [[ ! -x "$DOTNET_DIR/dotnet" ]] || ! "$DOTNET_DIR/dotnet" --list-sdks 2>/dev/null | grep -q '^8\.'; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/eouser-dotnet-install.sh
  bash /tmp/eouser-dotnet-install.sh --channel 8.0 --install-dir "$DOTNET_DIR"
fi
DOTNET="$DOTNET_DIR/dotnet"
[[ -x "$DOTNET" ]] || fail "Não foi possível instalar o .NET SDK."
"$DOTNET" --list-sdks | grep -q '^8\.' || fail "O SDK .NET 8 não foi instalado corretamente."

say "Compilando a API do site..."
mkdir -p "$API_PUBLISH"
"$DOTNET" publish "$SRC_DIR/server-api/EoUserBR.SiteApi.csproj" -c Release -o "$API_PUBLISH"

say "Compilando o plugin para Empostor.Api 2.0.2..."
PLUGIN_BUILD="/tmp/eouserbr-plugin-build"
rm -rf "$PLUGIN_BUILD"
mkdir -p "$PLUGIN_BUILD"
"$DOTNET" publish "$SRC_DIR/plugin/EoUserBRPlugin.csproj" -c Release -o "$PLUGIN_BUILD"
[[ -f "$PLUGIN_BUILD/EoUserBRPlugin.dll" ]] || fail "O plugin não gerou EoUserBRPlugin.dll."

say "Instalando o plugin..."
mkdir -p /opt/eouser-br/plugins
cp "$PLUGIN_BUILD/EoUserBRPlugin.dll" /opt/eouser-br/plugins/EoUserBRPlugin.dll
chmod 644 /opt/eouser-br/plugins/EoUserBRPlugin.dll

say "Preparando a conta limitada da API..."
if ! id eouserbrapi >/dev/null 2>&1; then
  useradd --system --home-dir /nonexistent --shell /usr/sbin/nologin eouserbrapi
fi
install -d -o eouserbrapi -g eouserbrapi -m 0750 "$DATA_DIR"
chown -R root:root "$API_DIR"
find "$API_DIR" -type d -exec chmod 755 {} \;
find "$API_DIR" -type f -exec chmod 644 {} \;

say "Permitindo somente reiniciar o serviço do Empostor..."
SYSTEMCTL_BIN="$(command -v systemctl)"
SUDOERS_FILE="/etc/sudoers.d/eouser-br-site-api"
printf 'eouserbrapi ALL=(root) NOPASSWD: %s restart %s\n' "$SYSTEMCTL_BIN" "$SERVICE_NAME" > "$SUDOERS_FILE"
chmod 0440 "$SUDOERS_FILE"
visudo -cf "$SUDOERS_FILE" >/dev/null || fail "A regra sudoers não passou na validação."

say "Criando serviço da API..."
cat > "/etc/systemd/system/$API_SERVICE" <<EOF
[Unit]
Description=EoUser-BR Website API
After=network-online.target $SERVICE_NAME
Wants=network-online.target

[Service]
Type=simple
User=eouserbrapi
Group=eouserbrapi
WorkingDirectory=$API_PUBLISH
Environment=DOTNET_ROOT=$DOTNET_DIR
Environment=EOUSER_OWNER_FC=$OWNER_FC
Environment=EOUSER_SITE_ORIGIN=https://eouserman.github.io
Environment=EOUSER_DATA_DIR=$DATA_DIR
ExecStart=$DOTNET $API_PUBLISH/EoUserBR.SiteApi.dll
Restart=on-failure
RestartSec=4
ProtectSystem=full
ProtectHome=true
PrivateTmp=true
ReadWritePaths=$DATA_DIR

[Install]
WantedBy=multi-user.target
EOF

say "Adicionando a rota /siteapi ao Caddy..."
CADDY_BACKUP="$CADDY_FILE.eouser-backup-$(date +%Y%m%d%H%M%S)"
cp -a "$CADDY_FILE" "$CADDY_BACKUP"
if ! grep -q 'handle_path /siteapi/\*' "$CADDY_FILE"; then
  python3 - "$CADDY_FILE" <<'PY'
import sys
path = sys.argv[1]
with open(path, encoding="utf-8") as f:
    data = f.read()
needle = "reverse_proxy 127.0.0.1:22023"
if needle not in data:
    raise SystemExit("Não encontrei o reverse_proxy original 127.0.0.1:22023. O Caddyfile não foi alterado.")
route = """handle_path /siteapi/* {
    reverse_proxy 127.0.0.1:22024
}

"""
data = data.replace(needle, route + needle, 1)
with open(path, "w", encoding="utf-8") as f:
    f.write(data)
PY
fi

if ! caddy validate --config "$CADDY_FILE" --adapter caddyfile; then
  cp -a "$CADDY_BACKUP" "$CADDY_FILE"
  fail "Caddy rejeitou a configuração. O arquivo original foi restaurado."
fi

say "Ativando os serviços..."
systemctl daemon-reload
systemctl enable --now "$API_SERVICE"
systemctl restart "$API_SERVICE"
systemctl reload caddy
systemctl restart "$SERVICE_NAME"

say "Testando a API local..."
for attempt in $(seq 1 15); do
  if curl -fsS http://127.0.0.1:22024/health >/dev/null; then break; fi
  sleep 2
done
curl -fsS http://127.0.0.1:22024/health >/dev/null || fail "A API não respondeu na porta local 22024. Veja journalctl -u $API_SERVICE."
curl -fsS "http://127.0.0.1:22024/profiles/closense%235474" >/dev/null || true

say "Instalação concluída."
printf '\nSite: https://eouserman.github.io/EoUser-BR/\n'
printf 'API HTTPS: https://eouser-br.duckdns.org:20991/siteapi/health\n'
printf 'Admin Panel do Empostor: https://eouser-br.duckdns.org:20991/admin\n'
printf 'Plugin instalado: /opt/eouser-br/plugins/EoUserBRPlugin.dll\n'
printf 'API local: 127.0.0.1:22024\n'
printf '\nO comando /site e o alias #site respondem com o Friend Code do jogador.\n'
printf 'O painel do site usa a mesma senha protegida do Admin Panel do Empostor.\n'
printf 'Guarde sua senha; não a envie no chat.\n'
