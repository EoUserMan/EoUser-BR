import os
import shutil
from datetime import datetime
from pathlib import Path

def pause():
    input("\nPressione ENTER para sair...")

def main():
    os.system("title EoUser-BR Backup e Recuperacao")
    folder = Path(os.environ.get("USERPROFILE", str(Path.home()))) / "AppData" / "LocalLow" / "Innersloth" / "Among Us"
    target = folder / "regionInfo.json"
    print("=" * 56)
    print("          EOUSER-BR BACKUP / RECUPERACAO")
    print("=" * 56)
    print("\n1 - Criar backup agora")
    print("2 - Restaurar o backup mais recente")
    choice = input("\nEscolha (1/2): ").strip()

    if not folder.exists():
        print("\nPasta do Among Us nao encontrada:")
        print(folder)
        return

    if choice == "1":
        if not target.exists():
            print("\nregionInfo.json nao encontrado. Nada para copiar.")
            return
        dest = folder / ("regionInfo.json.backup-manual-" + datetime.now().strftime("%Y%m%d-%H%M%S"))
        shutil.copy2(target, dest)
        print("\n[OK] Backup criado:")
        print(dest)
    elif choice == "2":
        backups = sorted(
            list(folder.glob("regionInfo.json.backup-*")),
            key=lambda p: p.stat().st_mtime,
            reverse=True
        )
        if not backups:
            print("\nNenhum backup encontrado.")
            print("O instalador cria um backup automatico antes de alterar uma configuracao existente.")
            return
        selected = backups[0]
        print("\nBackup encontrado:")
        print(selected.name)
        if input("Confirmar restauracao? (S/N): ").strip().upper() != "S":
            print("Restauracao cancelada.")
            return
        if target.exists():
            safety = folder / ("regionInfo.json.before-restore-" + datetime.now().strftime("%Y%m%d-%H%M%S"))
            shutil.copy2(target, safety)
            print("\nConfiguracao atual preservada em:")
            print(safety)
        shutil.copy2(selected, target)
        print("\n[OK] Backup restaurado com sucesso.")
    else:
        print("\nOpcao invalida.")

if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        print("\n[ERRO] " + str(exc))
    pause()
