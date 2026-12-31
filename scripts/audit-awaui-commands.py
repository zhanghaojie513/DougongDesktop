"""List IPC command names referenced by the Avalonia host but absent from AwAUI."""
from pathlib import Path
import re
import subprocess


SRC = Path(__file__).resolve().parents[1] / "src"
CONTRACT = (SRC / "DougongDesktop.Ipc" / "Contract.cs").read_text(encoding="utf-8")
METHODS = dict(re.findall(r'JsonDerivedType\(typeof\((\w+Command)\),\s*"([^"]+)"', CONTRACT))


def references(*projects):
    names = set()
    for project in projects:
        for source in (SRC / f"DougongDesktop.{project}").rglob("*"):
            if source.suffix not in {".cs", ".awaui", ".axaml"} or {"bin", "obj"}.intersection(source.parts):
                continue
            names.update(re.findall(r"\b\w+Command\b", source.read_text(encoding="utf-8")))
    return names.intersection(METHODS)


if __name__ == "__main__":
    # Last main revision containing the Avalonia host. Compare its tracked sources.
    legacy = subprocess.run(
        ["git", "grep", "-h", "-o", "-E", r"[[:alnum:]_]+Command", "23a41c6",
         "--", "src/DougongDesktop.App", "src/DougongDesktop.Ui.Core"],
        cwd=SRC.parent, check=True, capture_output=True, text=True,
    )
    old = set(legacy.stdout.splitlines()).intersection(METHODS)
    new = references("AwA", "AwA.Desktop", "AwA.Extensions", "Presentation")
    print(f"Avalonia {len(old)}   AwAUI {len(new)}   Shared {len(old & new)}   Legacy only {len(old - new)}")
    for name in sorted(old - new, key=METHODS.get):
        print(f"{METHODS[name]:36} {name}")
