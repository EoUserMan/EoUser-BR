#!/usr/bin/env bash
set -euo pipefail
APP_DIR="/opt/eouser-br-site"
DATA_DIR="/var/lib/eouser-br-site"
APP_USER="eouser-br-site"
RAW="https://raw.githubusercontent.com/EoUserMan/EoUser-BR/main"
CADDY="/etc/caddy/Caddyfile"

if [ "$(id -u)" -ne 0 ]; then
  echo "Execute como root dentro do VPS."
  exit 1
fi

apt-get update
apt-get install -y curl python3 sudo

id "$APP_USER" >/dev/null 2>&1 || useradd --system --home "$APP_DIR" --shell /usr/sbin/nologin "$APP_USER"
mkdir -p "$APP_DIR" "$DATA_DIR"
chown "$APP_USER:$APP_USER" "$DATA_DIR"

curl -fsSL "$RAW/backend/eouser_api.py" -o "$APP_DIR/eouser_api.py"
chown root:"$APP_USER" "$APP_DIR/eouser_api.py"
chmod 640 "$APP_DIR/eouser_api.py"

printf '%s\n' "$APP_USER ALL=(root) NOPASSWD: /usr/bin/systemctl restart eouser-br.service" > /etc/sudoers.d/eouser-br-site
chmod 440 /etc/sudoers.d/eouser-br-site
visudo -cf /etc/sudoers.d/eouser-br-site >/dev/null

cat > /etc/systemd/system/eouser-br-site.service <<EOF
[Unit]
Description=EoUser-BR Website API
After=network.target eouser-br.service
Wants=eouser-br.service

[Service]
Type=simple
User=$APP_USER
Group=$APP_USER
Environment=EOUSER_DB=$DATA_DIR/site.sqlite3
ExecStart=/usr/bin/python3 $APP_DIR/eouser_api.py
Restart=always
RestartSec=3
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=strict
ProtectHome=true
ReadWritePaths=$DATA_DIR
RestrictAddressFamilies=AF_INET AF_INET6 AF_UNIX

[Install]
WantedBy=multi-user.target
EOF

systemctl daemon-reload
systemctl enable --now eouser-br-site.service

if [ -f "$CADDY" ] && ! grep -q 'handle_path /siteapi/' "$CADDY"; then
  cp "$CADDY" "$CADDY.eouser-backup"
  if python3 - "$CADDY" <<'PY'
import pathlib,re,sys
p=pathlib.Path(sys.argv[1])
text=p.read_text()
pattern=re.compile(r'(?m)^([ \t]*)reverse_proxy[ \t]+(?:127\.0\.0\.1|localhost):22023[ \t]*$')
m=pattern.search(text)
if not m:
    sys.exit(2)
i=m.group(1)
replacement=(i+"handle_path /siteapi/* {\n"+i+"    reverse_proxy 127.0.0.1:22100\n"+i+"}\n"+i+"handle {\n"+i+"    reverse_proxy 127.0.0.1:22023\n"+i+"}")
p.write_text(text[:m.start()]+replacement+text[m.end():])
PY
  then
    if caddy validate --config "$CADDY"; then
      systemctl reload caddy
      echo "Proxy /siteapi conectado ao backend."
    else
      cp "$CADDY.eouser-backup" "$CADDY"
      systemctl reload caddy || true
      echo "Caddy restaurado: a validação falhou. A API continua instalada localmente."
    fi
  else
    cp "$CADDY.eouser-backup" "$CADDY"
    echo "Não encontrei reverse_proxy 127.0.0.1:22023. Caddy não foi alterado; consulte as instruções manuais."
  fi
elif [ -f "$CADDY" ]; then
  echo "A rota /siteapi já está presente no Caddy."
else
  echo "Caddyfile não encontrado. API instalada, mas falta criar o proxy HTTPS /siteapi."
fi

echo
echo "=== EoUser-BR API ==="
systemctl --no-pager --full status eouser-br-site.service || true
echo "Teste local: curl -i http://127.0.0.1:22100/status"
echo "Logs: journalctl -u eouser-br-site.service -n 50 --no-pager"
echo "A senha do Admin Panel é a mesma configurada em /opt/eouser-br/config.json -> Admin.Password."
echo "Friend Code do proprietário: closense#5474 (perfil verificado no portal)."
