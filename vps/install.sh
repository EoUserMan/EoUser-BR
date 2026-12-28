#!/usr/bin/env bash
set -Eeuo pipefail

REPO_ARCHIVE="https://github.com/EoUserMan/EoUser-BR/archive/refs/heads/main.tar.gz"
CONFIG="/opt/eouser-br/config.json"
CADDY_FILE="/etc/caddy/Caddyfile"
SERVICE="eouser-br.service"
API_SERVICE="eouser-br-site-api.service"
DOTNET_DIR="/opt/eouser-br-dotnet"
API_DIR="/opt/eouser-br-site-api"
PUBLISH="$API_DIR/publish"
DATA_DIR="/var/lib/eouser-br-site-api"
GROUP="eouserbr-data"
SECRET_DIR="/etc/eouser-br"
SECRET_FILE="$SECRET_DIR/ticket.key"
OWNER_FC="closesense#5474"

say(){ printf '\n[EoUser-BR] %s\n' "$*"; }
fail(){ printf '\nERRO: %s\n' "$*" >&2; exit 1; }

[[ "$(id -u)" -eq 0 ]] || fail "Execute como root."
[[ -f "$CONFIG" ]] || fail "Empostor não encontrado em /opt/eouser-br."
[[ -f "$CADDY_FILE" ]] || fail "Caddyfile não encontrado."
systemctl cat "$SERVICE" >/dev/null 2>&1 || fail "Serviço $SERVICE não encontrado."
command -v caddy >/dev/null || fail "Caddy não está instalado."

exec 9>/run/lock/eouser-br-install.lock
flock -n 9 || fail "Já existe um instalador em execução."

STAMP="$(date +%Y%m%d-%H%M%S)"
BACKUP="/opt/eouser-br-backups/$STAMP"
install -d -m 0700 "$BACKUP"
cp -a "$CONFIG" "$BACKUP/config.json"
cp -a "$CADDY_FILE" "$BACKUP/Caddyfile"
[[ ! -f /opt/eouser-br/plugins/EoUserBRPlugin.dll ]] || cp -a /opt/eouser-br/plugins/EoUserBRPlugin.dll "$BACKUP/"

say "Backup salvo em $BACKUP"
export DEBIAN_FRONTEND=noninteractive
apt-get update -y
apt-get install -y curl ca-certificates tar gzip python3 sudo openssl

say "Baixando a versão atual do repositório..."
ARCHIVE="$(mktemp)"
SRC="$(mktemp -d)"
trap 'rm -f "$ARCHIVE"; rm -rf "$SRC"' EXIT
curl -fsSL "$REPO_ARCHIVE" -o "$ARCHIVE"
tar -xzf "$ARCHIVE" --strip-components=1 -C "$SRC"
for required in server-api/Program.cs plugin/EoUserBRPluginStartup.cs plugin/SiteCommand.cs plugin/SiteChatListener.cs plugin/RoomCodeListener.cs; do
  [[ -s "$SRC/$required" ]] || fail "Arquivo obrigatório ausente: $required"
done
# Limpa fontes antigas para que arquivos removidos (como um startup duplicado)
# não permaneçam no build e façam o Empostor rejeitar o plugin.
rm -rf /opt/eouser-br-site-src
install -d /opt/eouser-br-site-src
cp -a "$SRC/." /opt/eouser-br-site-src/

say "Configurando permissões compartilhadas..."
getent group "$GROUP" >/dev/null || groupadd --system "$GROUP"
id eouserbrapi >/dev/null 2>&1 || useradd --system --home-dir /nonexistent --shell /usr/sbin/nologin eouserbrapi
usermod -aG "$GROUP" eouserbrapi
EMP_USER="$(systemctl show "$SERVICE" -p User --value 2>/dev/null || true)"
EMP_GROUP="$(systemctl show "$SERVICE" -p Group --value 2>/dev/null || true)"
[[ -n "$EMP_USER" ]] || EMP_USER=root
[[ -n "$EMP_GROUP" ]] || EMP_GROUP="$EMP_USER"
id "$EMP_USER" >/dev/null 2>&1 && usermod -aG "$GROUP" "$EMP_USER" || true
install -d -o eouserbrapi -g "$GROUP" -m 2770 "$DATA_DIR"
chown -R eouserbrapi:"$GROUP" "$DATA_DIR"
find "$DATA_DIR" -type d -exec chmod 2770 {} \;
find "$DATA_DIR" -type f -exec chmod 660 {} \;
if [[ ! -f "$DATA_DIR/room-codes.json" ]]; then
  printf '[]\n' > "$DATA_DIR/room-codes.json"
  chown eouserbrapi:"$GROUP" "$DATA_DIR/room-codes.json"
  chmod 660 "$DATA_DIR/room-codes.json"
fi

say "Criando chave privada de tickets..."
install -d -o root -g "$GROUP" -m 0750 "$SECRET_DIR"
[[ -s "$SECRET_FILE" ]] || openssl rand -hex 32 > "$SECRET_FILE"
chown root:"$GROUP" "$SECRET_FILE"
chmod 0640 "$SECRET_FILE"

say "Verificando senha do Admin Panel..."
GENERATED_ADMIN_PASSWORD=""
if python3 - "$CONFIG" <<'PY'
import json, sys
with open(sys.argv[1], encoding="utf-8") as f: cfg=json.load(f)
p=(cfg.get("Admin") or {}).get("Password","")
sys.exit(0 if not p or p in ("CHANGE-ME","admin123") else 1)
PY
then
  GENERATED_ADMIN_PASSWORD="$(openssl rand -hex 18)"
  EOUSER_NEW_ADMIN_PASSWORD="$GENERATED_ADMIN_PASSWORD" python3 - "$CONFIG" <<'PY'
import json, os, sys
p=sys.argv[1]
with open(p,encoding="utf-8") as f: c=json.load(f)
c.setdefault("Admin",{})["Password"]=os.environ["EOUSER_NEW_ADMIN_PASSWORD"]
with open(p,"w",encoding="utf-8") as f:
    json.dump(c,f,ensure_ascii=False,indent=2)
    f.write("\n")
PY
  printf '%s\n' "$GENERATED_ADMIN_PASSWORD" > "$SECRET_DIR/admin-password.txt"
  chmod 0600 "$SECRET_DIR/admin-password.txt"
  say "Senha administrativa forte criada."
else
  say "Senha personalizada existente preservada."
fi

say "Habilitando diretório do plugin..."
python3 - "$CONFIG" <<'PY'
import json,sys
p=sys.argv[1]
with open(p,encoding="utf-8") as f: c=json.load(f)
paths=c.setdefault("PluginLoader",{}).setdefault("Paths",[])
if "/opt/eouser-br/plugins" not in paths: paths.append("/opt/eouser-br/plugins")
with open(p,"w",encoding="utf-8") as f:
    json.dump(c,f,ensure_ascii=False,indent=2)
    f.write("\n")
PY
say "Restaurando permissões privadas da configuração do Empostor..."
chown "$EMP_USER:$EMP_GROUP" "$CONFIG"
chmod 0600 "$CONFIG"
install -d /opt/eouser-br/plugins

say "Instalando SDK .NET 8..."
install -d "$DOTNET_DIR"
if [[ ! -x "$DOTNET_DIR/dotnet" ]] || ! "$DOTNET_DIR/dotnet" --list-sdks 2>/dev/null | grep -q '^8\.'; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/eouser-dotnet-install.sh
  bash /tmp/eouser-dotnet-install.sh --channel 8.0 --install-dir "$DOTNET_DIR"
fi
DOTNET="$DOTNET_DIR/dotnet"
"$DOTNET" --list-sdks | grep -q '^8\.' || fail "SDK .NET 8 indisponível."

say "Compilando API..."
install -d "$PUBLISH"
"$DOTNET" publish /opt/eouser-br-site-src/server-api/EoUserBR.SiteApi.csproj -c Release -o "$PUBLISH"

say "Compilando plugin Empostor..."
PLUGIN_BUILD="$(mktemp -d)"
"$DOTNET" publish /opt/eouser-br-site-src/plugin/EoUserBRPlugin.csproj -c Release -o "$PLUGIN_BUILD"
[[ -s "$PLUGIN_BUILD/EoUserBRPlugin.dll" ]] || fail "Plugin não compilado."
install -o root -g root -m 0644 "$PLUGIN_BUILD/EoUserBRPlugin.dll" /opt/eouser-br/plugins/EoUserBRPlugin.dll
rm -rf "$PLUGIN_BUILD"

say "Instalando serviço da API..."
chown -R root:root "$API_DIR"
find "$API_DIR" -type d -exec chmod 755 {} \;
find "$API_DIR" -type f -exec chmod 644 {} \;
cat > "/etc/systemd/system/$API_SERVICE" <<EOF
[Unit]
Description=EoUser-BR Website API
After=network-online.target $SERVICE
Wants=network-online.target

[Service]
Type=simple
User=eouserbrapi
Group=eouserbrapi
SupplementaryGroups=$GROUP
UMask=0002
WorkingDirectory=$PUBLISH
Environment=DOTNET_ROOT=$DOTNET_DIR
Environment=EOUSER_OWNER_FC=$OWNER_FC
Environment=EOUSER_SITE_ORIGIN=https://eouserman.github.io
Environment=EOUSER_DATA_DIR=$DATA_DIR
Environment=EOUSER_TICKET_SECRET_FILE=$SECRET_FILE
ExecStart=$DOTNET $PUBLISH/EoUserBR.SiteApi.dll
Restart=on-failure
RestartSec=4
ProtectSystem=full
ProtectHome=true
PrivateTmp=true
ReadWritePaths=$DATA_DIR

[Install]
WantedBy=multi-user.target
EOF

say "Configurando permissão limitada para reiniciar o Empostor..."
SYSTEMCTL_BIN="$(command -v systemctl)"
SUDOERS_FILE="/etc/sudoers.d/eouser-br-site-api"
printf 'eouserbrapi ALL=(root) NOPASSWD: %s restart %s\n' "$SYSTEMCTL_BIN" "$SERVICE" > "$SUDOERS_FILE"
chmod 0440 "$SUDOERS_FILE"
visudo -cf "$SUDOERS_FILE" >/dev/null || fail "A regra sudoers não passou na validação."

say "Compartilhando os códigos personalizados com o Empostor..."
install -d "/etc/systemd/system/$SERVICE.d"
cat > "/etc/systemd/system/$SERVICE.d/eouser-br-site.conf" <<EOF
[Service]
Environment=EOUSER_DATA_DIR=$DATA_DIR
SupplementaryGroups=$GROUP
EOF

say "Adicionando /siteapi ao Caddy..."
CADDY_SAVE="$BACKUP/Caddyfile.before-siteapi"
cp -a "$CADDY_FILE" "$CADDY_SAVE"
if ! grep -Fq 'handle_path /siteapi/*' "$CADDY_FILE"; then
  python3 - "$CADDY_FILE" <<'PY'
import sys
p=sys.argv[1]
with open(p,encoding="utf-8") as f: s=f.read()
needle="reverse_proxy 127.0.0.1:22023"
if needle not in s: raise SystemExit("Não encontrei o reverse_proxy Empostor. Caddyfile não foi alterado.")
route="""handle_path /siteapi/* {
    reverse_proxy 127.0.0.1:22024
}

"""
s=s.replace(needle,route+needle,1)
with open(p,"w",encoding="utf-8") as f: f.write(s)
PY
fi
if ! grep -Fq 'handle_path /siteapi/*' "$CADDY_FILE" || ! grep -Fq 'reverse_proxy 127.0.0.1:22024' "$CADDY_FILE"; then
  cp -a "$CADDY_SAVE" "$CADDY_FILE"
  fail "A rota do Caddy não ficou correta; configuração restaurada."
fi
if ! caddy validate --config "$CADDY_FILE" --adapter caddyfile; then
  cp -a "$CADDY_SAVE" "$CADDY_FILE"
  fail "Caddy rejeitou a configuração; arquivo anterior restaurado."
fi

say "Reiniciando serviços para carregar a nova integração..."
systemctl daemon-reload
systemctl enable "$API_SERVICE"
systemctl restart "$API_SERVICE"
systemctl reload caddy
systemctl restart "$SERVICE"

say "Testando API e perfil verificado do proprietário..."
healthy=0
for attempt in $(seq 1 20); do
  if curl -fsS http://127.0.0.1:22024/health >/dev/null; then healthy=1; break; fi
  sleep 2
done
[[ "$healthy" -eq 1 ]] || { journalctl -u "$API_SERVICE" -n 70 --no-pager || true; fail "API não respondeu na porta 22024."; }
OWNER_PROFILE="$(curl -fsS 'http://127.0.0.1:22024/profiles/closesense%235474')" || fail "Não foi possível consultar o perfil do proprietário."
printf '%s' "$OWNER_PROFILE" | python3 -c 'import json,sys; p=json.load(sys.stdin); ok=p.get("registered") and p.get("verified") and p.get("creator") and p.get("role")=="owner"; print("Perfil do proprietário:", "VERIFICADO" if ok else "FALHA"); sys.exit(0 if ok else 1)' || fail "O perfil do proprietário não retornou os status esperados."

say "Instalação concluída."
printf '\nSite: https://eouserman.github.io/EoUser-BR/\n'
printf 'API: https://eouser-br.duckdns.org:20991/siteapi/health\n'
printf 'Admin nativo: https://eouser-br.duckdns.org:20991/admin\n'
printf 'Plugin instalado em /opt/eouser-br/plugins/EoUserBRPlugin.dll\n'
printf 'Comando privado no chat: /site (compatibilidade: #site)\\n'
printf 'CC/verificados: salas destacadas em vermelho e agrupadas no topo.\n'
printf 'Códigos personalizados: 4 ou 6 letras por Friend Code anfitrião.\n'
if [[ -n "$GENERATED_ADMIN_PASSWORD" ]]; then
  printf '\nSENHA NOVA DO ADMIN PANEL (guarde):\n%s\n' "$GENERATED_ADMIN_PASSWORD"
else
  printf '\nA senha atual do Admin Panel foi mantida, sem ser revelada.\n'
fi
printf '\nBackup: %s\n' "$BACKUP"
printf 'API logs: journalctl -u %s -n 80 --no-pager\n' "$API_SERVICE"
printf 'Empostor logs: journalctl -u %s -n 80 --no-pager\n' "$SERVICE"
