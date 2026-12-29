import json
import os
import shutil
import subprocess
import sys
from datetime import datetime
from pathlib import Path

REGION_NAME = "EoUser-BR"
HOST = "eouser-br.duckdns.org"
GAME_PORT = 20992
PING_SERVER = "https://eouser-br.duckdns.org:20991"

def pause():
    input("\nPressione ENTER para sair...")

def main():
    os.system("title EoUser-BR Installer")
    print("=" * 54)
    print("              EoUser-BR INSTALLER")
    print("=" * 54)
    print("\nDigite E para iniciar a instalacao.")
    if input("> ").strip().upper() != "E":
        print("Instalacao cancelada.")
        pause()
        return

    print("\nEste instalador vai adicionar a regiao EoUser-BR")
    print("ao Among Us. Nenhuma outra regiao sera removida.")
    print(f"Servidor: {HOST}")
    print(f"Porta do jogo: {GAME_PORT}")
    if input("\nDeseja continuar? (S/N): ").strip().upper() != "S":
        print("Operacao cancelada.")
        pause()
        return

    local_low = Path(os.environ.get("USERPROFILE", str(Path.home()))) / "AppData" / "LocalLow" / "Innersloth" / "Among Us"
    local_low.mkdir(parents=True, exist_ok=True)
    target = local_low / "regionInfo.json"

    region = {
        "Name": REGION_NAME,
        "PingServer": PING_SERVER,
        "Servers": [
            {
                "Name": REGION_NAME,
                "Ip": HOST,
                "Port": GAME_PORT,
                "UseDtls": True
            }
        ],
        "TranslateName": {
            "English": REGION_NAME,
            "Portuguese": REGION_NAME
        }
    }

    try:
        if target.exists():
            try:
                data = json.loads(target.read_text(encoding="utf-8-sig"))
            except Exception:
                backup = target.with_name("regionInfo.json.backup-" + datetime.now().strftime("%Y%m%d-%H%M%S"))
                shutil.copy2(target, backup)
                raise RuntimeError("O regionInfo.json existente nao e um JSON valido. Backup criado em: " + str(backup))
            backup = target.with_name("regionInfo.json.backup-" + datetime.now().strftime("%Y%m%d-%H%M%S"))
            shutil.copy2(target, backup)
            if isinstance(data, list):
                regions = data
            elif isinstance(data, dict):
                regions = data.get("Regions")
                if not isinstance(regions, list):
                    regions = data.get("regions")
                if not isinstance(regions, list):
                    raise RuntimeError("Formato de regionInfo.json nao reconhecido. Backup criado em: " + str(backup))
            else:
                raise RuntimeError("Formato de regionInfo.json nao reconhecido. Backup criado em: " + str(backup))
            regions = [r for r in regions if not (isinstance(r, dict) and r.get("Name") == REGION_NAME)]
            regions.append(region)
            if isinstance(data, list):
                output = regions
            elif "Regions" in data:
                data["Regions"] = regions
                output = data
            else:
                data["regions"] = regions
                output = data
            print("\nBackup criado: " + str(backup))
        else:
            output = [region]

        temp = target.with_suffix(".json.tmp")
        temp.write_text(json.dumps(output, ensure_ascii=False, indent=2), encoding="utf-8")
        temp.replace(target)
        print("\n[OK] Regiao EoUser-BR adicionada!")
        print("Arquivo: " + str(target))
        print("\nAbrindo Among Us...")
        try:
            os.startfile("steam://run/945360")
        except Exception:
            game = Path(os.environ.get("PROGRAMFILES(X86)", "C:/Program Files (x86)")) / "Steam" / "steam.exe"
            if game.exists():
                subprocess.Popen([str(game), "steam://run/945360"])
            else:
                print("Nao foi possivel abrir automaticamente. Inicie o Among Us pela Steam.")
    except Exception as exc:
        print("\n[ERRO] " + str(exc))
    pause()

if __name__ == "__main__":
    try:
        main()
    except Exception as e:
        print("\nFalha inesperada: " + str(e))
        pause()
