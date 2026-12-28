#!/usr/bin/env python3
"""EoUser-BR bridge API: public room data + authenticated Empostor Admin API."""
import http.client
import json
import os
import re
import secrets
import sqlite3
import subprocess
import time
from datetime import datetime, timezone
from http.cookies import SimpleCookie
from pathlib import Path
from urllib.parse import parse_qs, unquote, urlencode, urlparse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

HOST = "127.0.0.1"
PORT = 22100
EMP_HOST = "127.0.0.1"
EMP_PORT = 22023
DB_PATH = Path(os.environ.get("EOUSER_DB", "/var/lib/eouser-br-site/site.sqlite3"))
SITE_ORIGIN = "https://eouserman.github.io"
OWNER_FC = "closense#5474"
SESSIONS = {}
SESSION_SECONDS = 8 * 60 * 60

def utcnow():
    return datetime.now(timezone.utc).isoformat(timespec="seconds")

def database():
    DB_PATH.parent.mkdir(parents=True, exist_ok=True)
    c = sqlite3.connect(DB_PATH, timeout=10)
    c.row_factory = sqlite3.Row
    return c

def init_db():
    with database() as c:
        c.execute("""CREATE TABLE IF NOT EXISTS profiles(
            friend_code TEXT PRIMARY KEY, display_name TEXT NOT NULL,
            verified INTEGER NOT NULL DEFAULT 0, creator INTEGER NOT NULL DEFAULT 0,
            role TEXT NOT NULL DEFAULT 'player', points INTEGER NOT NULL DEFAULT 0,
            updated_at TEXT NOT NULL)""")
        c.execute("""CREATE TABLE IF NOT EXISTS cc_requests(
            id INTEGER PRIMARY KEY AUTOINCREMENT, friend_code TEXT NOT NULL,
            display_name TEXT NOT NULL, channel_url TEXT NOT NULL,
            description TEXT NOT NULL DEFAULT '', status TEXT NOT NULL DEFAULT 'pending',
            created_at TEXT NOT NULL)""")
        c.execute("""INSERT INTO profiles(friend_code,display_name,verified,creator,role,points,updated_at)
            VALUES(?,?,1,0,'owner',0,?)
            ON CONFLICT(friend_code) DO UPDATE SET verified=1,role='owner',updated_at=excluded.updated_at""",
            (OWNER_FC, OWNER_FC.split("#")[0], utcnow()))

def valid_fc(value):
    return re.fullmatch(r"[^#\s]{1,32}#\d{4,8}", str(value or "").strip(), re.IGNORECASE) is not None

def games_public():
    data = emp_request("GET", "/api/games/publicgames")
    if isinstance(data, list):
        items = data
    elif isinstance(data, dict):
        items = data.get("games") or data.get("Games") or []
    else:
        items = []
    return [g for g in items if isinstance(g, dict) and g.get("isPublic", g.get("IsPublic", True))]

def emp_request(method, path, payload=None, cookie=None, form=False):
    conn = http.client.HTTPConnection(EMP_HOST, EMP_PORT, timeout=8)
    body = None
    headers = {"Accept": "application/json"}
    if cookie:
        headers["Cookie"] = cookie
    if form:
        body = urlencode(payload or {}).encode("utf-8")
        headers["Content-Type"] = "application/x-www-form-urlencoded"
    elif payload is not None:
        body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        headers["Content-Type"] = "application/json"
    try:
        conn.request(method, path, body=body, headers=headers)
        response = conn.getresponse()
        raw = response.read(2_000_000)
        text = raw.decode("utf-8", errors="replace") if raw else ""
        if response.status < 200 or response.status >= 300:
            raise RuntimeError("Empostor respondeu HTTP %d: %s" % (response.status, text[:300]))
        if not text:
            return {}
        try:
            return json.loads(text)
        except json.JSONDecodeError:
            return {"html": text[:1000]}
    finally:
        conn.close()

def emp_admin_login(password):
    conn = http.client.HTTPConnection(EMP_HOST, EMP_PORT, timeout=8)
    body = urlencode({"password": str(password)}).encode("utf-8")
    try:
        conn.request("POST", "/admin/login", body=body, headers={
            "Content-Type": "application/x-www-form-urlencoded",
            "Accept": "text/html"
        })
        response = conn.getresponse()
        response.read(300_000)
        if response.status not in (302, 303):
            raise ValueError("Senha do Admin Panel do Empostor incorreta ou login não compatível.")
        cookie_value = ""
        for header in response.headers.get_all("Set-Cookie") or []:
            parsed = SimpleCookie()
            parsed.load(header)
            if "empostor_admin" in parsed:
                cookie_value = parsed["empostor_admin"].value
                break
        if not cookie_value:
            raise ValueError("Empostor não retornou a sessão administrativa.")
        return "empostor_admin=" + cookie_value
    finally:
        conn.close()

def system_state():
    try:
        p = subprocess.run(["/usr/bin/systemctl", "is-active", "eouser-br.service"],
                           capture_output=True, text=True, timeout=4, check=False)
        active = p.stdout.strip() == "active"
    except Exception:
        active = False
    return active

def session_cookie(handler):
    header = handler.headers.get("Authorization", "")
    token = header[7:] if header.startswith("Bearer ") else ""
    row = SESSIONS.get(token)
    if not row or row["expires"] < time.time():
        SESSIONS.pop(token, None)
        return None
    return row["cookie"]

def json_body(handler):
    try:
        size = int(handler.headers.get("Content-Length", "0"))
    except ValueError:
        size = 0
    if size < 2 or size > 20000:
        raise ValueError("Corpo JSON vazio ou muito grande.")
    try:
        return json.loads(handler.rfile.read(size).decode("utf-8"))
    except Exception:
        raise ValueError("JSON inválido.")

class Handler(BaseHTTPRequestHandler):
    server_version = "EoUser-BR-SiteAPI/1.0"

    def log_message(self, fmt, *args):
        # Do not log request bodies, Friend Codes, admin passwords or session tokens.
        print("[EoUser-BR API] " + (fmt % args), flush=True)

    def cors(self):
        if self.headers.get("Origin") == SITE_ORIGIN:
            self.send_header("Access-Control-Allow-Origin", SITE_ORIGIN)
            self.send_header("Vary", "Origin")
        self.send_header("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
        self.send_header("Access-Control-Allow-Headers", "Content-Type, Authorization")
        self.send_header("Access-Control-Max-Age", "600")

    def out(self, status, data):
        raw = json.dumps(data, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.cors()
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def admin_cookie(self):
        cookie = session_cookie(self)
        if not cookie:
            self.out(401, {"error": "Sessão administrativa expirada. Entre novamente."})
            return None
        return cookie

    def admin_call(self, method, path, payload=None):
        cookie = self.admin_cookie()
        if not cookie:
            raise PermissionError("Sessão administrativa expirada.")
        return emp_request(method, path, payload=payload, cookie=cookie)

    def do_OPTIONS(self):
        self.send_response(204)
        self.cors()
        self.send_header("Content-Length", "0")
        self.end_headers()

    def do_GET(self):
        path = unquote(urlparse(self.path).path)
        if path == "/status":
            running = system_state()
            total_games = total_players = 0
            try:
                data = emp_request("GET", "/api/monitor/status")
                total_games = int(data.get("game_count", data.get("gameCount", 0)) or 0)
                total_players = int(data.get("player_count", data.get("playerCount", 0)) or 0)
                uptime = data.get("uptime_seconds", data.get("uptimeSeconds"))
            except Exception:
                uptime = None
                try:
                    gs = games_public()
                    total_games = len(gs)
                    total_players = sum(int(g.get("playerCount", 0) or 0) for g in gs)
                except Exception:
                    pass
            self.out(200, {
                "online": running,
                "healthy": running,
                "gameCount": total_games,
                "playerCount": total_players,
                "uptimeSeconds": uptime,
                "version": "Empostor 2.0.2"
            })
            return
        if path == "/rooms":
            try:
                self.out(200, {"rooms": games_public()})
            except Exception as e:
                self.out(200, {"rooms": [], "sourceError": str(e), "message": "A API de partidas do Empostor não respondeu."})
            return
        if path.startswith("/profiles/"):
            fc = path[len("/profiles/"):].strip()
            if not valid_fc(fc):
                self.out(400, {"error": "Friend Code inválido."})
                return
            with database() as c:
                p = c.execute("SELECT * FROM profiles WHERE friend_code=? COLLATE NOCASE", (fc,)).fetchone()
            if not p:
                self.out(200, {"registered": False})
            else:
                self.out(200, {
                    "registered": True,
                    "friendCode": p["friend_code"],
                    "displayName": p["display_name"],
                    "verified": bool(p["verified"]),
                    "creator": bool(p["creator"]),
                    "role": p["role"],
                    "points": p["points"]
                })
            return
        if path.startswith("/admin/"):
            cookie = self.admin_cookie()
            if not cookie:
                return
            try:
                if path == "/admin/status":
                    self.out(200, emp_request("GET", "/api/admin/status", cookie=cookie))
                elif path == "/admin/games":
                    self.out(200, emp_request("GET", "/api/admin/games", cookie=cookie))
                elif path == "/admin/cc-requests":
                    with database() as c:
                        rows = c.execute("SELECT * FROM cc_requests ORDER BY id DESC LIMIT 200").fetchall()
                    self.out(200, {"requests": [{
                        "id":r["id"], "friendCode":r["friend_code"], "displayName":r["display_name"],
                        "channelUrl":r["channel_url"], "description":r["description"],
                        "status":r["status"], "createdAt":r["created_at"]
                    } for r in rows]})
                elif path == "/admin/profiles":
                    with database() as c:
                        rows = c.execute("SELECT * FROM profiles ORDER BY updated_at DESC LIMIT 500").fetchall()
                    self.out(200, {"profiles": [{
                        "friendCode":r["friend_code"], "displayName":r["display_name"],
                        "verified":bool(r["verified"]), "creator":bool(r["creator"]),
                        "role":r["role"], "points":r["points"]
                    } for r in rows]})
                else:
                    self.out(404, {"error": "Endpoint administrativo não encontrado."})
            except Exception as e:
                self.out(502, {"error": str(e)})
            return
        self.out(404, {"error": "Endpoint não encontrado."})

    def do_POST(self):
        path = unquote(urlparse(self.path).path)
        try:
            data = json_body(self)
        except ValueError as e:
            self.out(400, {"error": str(e)})
            return
        if path == "/admin/login":
            fc = str(data.get("friendCode", "")).strip().lower()
            if fc != OWNER_FC.lower():
                time.sleep(0.25)
                self.out(403, {"error": "Somente o Friend Code do proprietário pode acessar este painel."})
                return
            try:
                cookie = emp_admin_login(data.get("password", ""))
            except Exception as e:
                time.sleep(0.35)
                self.out(401, {"error": str(e)})
                return
            token = secrets.token_urlsafe(40)
            SESSIONS[token] = {"cookie": cookie, "expires": time.time() + SESSION_SECONDS}
            self.out(200, {"token": token, "expiresIn": SESSION_SECONDS})
            return
        if path == "/cc-requests":
            fc = str(data.get("friendCode", "")).strip()
            display = str(data.get("displayName", "")).strip()[:40]
            channel = str(data.get("channelUrl", "")).strip()[:240]
            description = str(data.get("description", "")).strip()[:700]
            if not valid_fc(fc) or not display or not channel:
                self.out(400, {"error": "Preencha Friend Code válido, nome e link do canal."})
                return
            if not (channel.startswith("https://") or channel.startswith("http://")):
                self.out(400, {"error": "Informe o link completo do canal, começando por https://."})
                return
            with database() as c:
                c.execute("""INSERT INTO cc_requests(friend_code,display_name,channel_url,description,status,created_at)
                    VALUES(?,?,?,?, 'pending', ?)""", (fc,display,channel,description,utcnow()))
                c.execute("""INSERT OR IGNORE INTO profiles(friend_code,display_name,updated_at)
                    VALUES(?,?,?)""", (fc,display,utcnow()))
            self.out(201, {"ok": True, "message": "Solicitação recebida e enviada para análise."})
            return
        if path.startswith("/admin/"):
            cookie = self.admin_cookie()
            if not cookie:
                return
            try:
                if path == "/admin/logout":
                    token = self.headers.get("Authorization", "")[7:]
                    SESSIONS.pop(token, None)
                    self.out(200, {"ok": True})
                elif path.startswith("/admin/cc-requests/"):
                    match = re.fullmatch(r"/admin/cc-requests/(\d+)/(approve|reject)", path)
                    if not match:
                        self.out(400, {"error": "Ação da solicitação inválida."})
                        return
                    req_id, action = int(match.group(1)), match.group(2)
                    with database() as c:
                        row = c.execute("SELECT friend_code,display_name FROM cc_requests WHERE id=?", (req_id,)).fetchone()
                        if not row:
                            self.out(404, {"error": "Solicitação não encontrada."})
                            return
                        status = "approved" if action == "approve" else "rejected"
                        c.execute("UPDATE cc_requests SET status=? WHERE id=?", (status,req_id))
                        if action == "approve":
                            c.execute("""INSERT INTO profiles(friend_code,display_name,creator,updated_at)
                                VALUES(?,?,1,?) ON CONFLICT(friend_code) DO UPDATE SET creator=1,updated_at=excluded.updated_at""",
                                (row["friend_code"],row["display_name"],utcnow()))
                    self.out(200, {"ok": True, "status": status})
                elif path == "/admin/profiles/status":
                    fc = str(data.get("friendCode", "")).strip()
                    field = data.get("field")
                    enabled = 1 if data.get("enabled") else 0
                    if not valid_fc(fc) or field not in ("verified","creator"):
                        self.out(400, {"error": "Friend Code ou tipo de badge inválido."})
                        return
                    with database() as c:
                        row = c.execute("SELECT display_name,role FROM profiles WHERE friend_code=? COLLATE NOCASE",(fc,)).fetchone()
                        if fc.lower() == OWNER_FC.lower():
                            enabled = 1 if field == "verified" else enabled
                        name = row["display_name"] if row else fc.split("#")[0]
                        role = "owner" if fc.lower() == OWNER_FC.lower() else (row["role"] if row else "player")
                        c.execute("""INSERT INTO profiles(friend_code,display_name,verified,creator,role,updated_at)
                            VALUES(?,?,?,?,?,?) ON CONFLICT(friend_code) DO UPDATE SET
                            verified=CASE WHEN ?='verified' THEN ? ELSE profiles.verified END,
                            creator=CASE WHEN ?='creator' THEN ? ELSE profiles.creator END,
                            updated_at=excluded.updated_at""",
                            (fc,name,enabled if field=="verified" else 0,enabled if field=="creator" else 0,role,utcnow(),field,enabled,field,enabled))
                    self.out(200, {"ok": True})
                elif path == "/admin/broadcast":
                    result = emp_request("POST", "/api/admin/broadcast", data, cookie=cookie)
                    self.out(200, result)
                elif path == "/admin/game/end":
                    result = emp_request("POST", "/api/admin/game/end", data, cookie=cookie)
                    self.out(200, result)
                elif path == "/admin/game/public":
                    result = emp_request("POST", "/api/admin/game/public", data, cookie=cookie)
                    self.out(200, result)
                elif path == "/admin/server/restart":
                    message = str(data.get("message", "")).strip()[:400]
                    sent = 0
                    if message:
                        result = emp_request("POST", "/api/admin/broadcast", {"message": message}, cookie=cookie)
                        sent = int(result.get("sent", 0) or 0)
                    p = subprocess.run(["/usr/bin/sudo","-n","/usr/bin/systemctl","restart","eouser-br.service"],
                                       capture_output=True,text=True,timeout=35,check=False)
                    if p.returncode:
                        self.out(500, {"error": "Reinício recusado pelo sistema: " + (p.stderr.strip() or "verifique as permissões do serviço.")})
                    else:
                        self.out(200, {"ok": True, "sent": sent, "message": "Empostor reiniciado. Aviso enviado para " + str(sent) + " sala(s)."})
                else:
                    self.out(404, {"error": "Endpoint administrativo não encontrado."})
            except Exception as e:
                self.out(502, {"error": str(e)})
            return
        self.out(404, {"error": "Endpoint não encontrado."})

def main():
    init_db()
    print("EoUser-BR API escutando em http://127.0.0.1:%d" % PORT, flush=True)
    ThreadingHTTPServer((HOST, PORT), Handler).serve_forever()

if __name__ == "__main__":
    main()
