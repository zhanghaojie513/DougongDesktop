"""Build the current platform's self-contained RC in artifacts/rc3."""
import os
import platform
import plistlib
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

root = Path(__file__).resolve().parents[2]
out = root / "artifacts/rc3"
icons = root / "assets/brand/icons"
ui = "DougongDesktop.AwA.Desktop"
engine = "DougongDesktop.AgentHost"
version = "0.1.0-rc.3"
rid = {("Darwin", "arm64"): "osx-arm64", ("Windows", "AMD64"): "win-x64",
       ("Linux", "x86_64"): "linux-x64"}[platform.system(), platform.machine()]
name = f"DougongDesktop-{version}-{rid}"


def run(*args):
    subprocess.run(args, check=True, cwd=root)


def publish(dest):
    for project, target in [(ui, dest), (engine, dest / "engine")]:
        run("dotnet", "publish", root / "src" / project, "-c", "Release", "-r", rid,
            "--self-contained", "true", "-p:DebugType=None", "-p:DebugSymbols=false",
            f"-p:PublishAot={str(project == ui).lower()}", f"-p:Version={version}", "-o", target)
    exe = ".exe" if sys.platform == "win32" else ""
    clr = {"darwin": "libcoreclr.dylib", "win32": "coreclr.dll", "linux": "libcoreclr.so"}[sys.platform]
    if not (dest / (ui + exe)).is_file() or (dest / (ui + ".dll")).exists() or (dest / clr).exists():
        raise RuntimeError("Desktop UI is not a standalone native executable")
    for file in [engine + exe, engine + ".dll", clr, clr.replace("coreclr", "clrjit")]:
        if not (dest / "engine" / file).is_file():
            raise RuntimeError(f"Missing self-contained JIT engine file: {file}")
    for suffix in (".dbg", ".pdb", ".dSYM"):
        symbols = dest / (ui + suffix)
        if symbols.is_dir():
            shutil.rmtree(symbols)
        elif symbols.is_file():
            symbols.unlink()
    print(f"PASS {rid}: NativeAOT UI + self-contained JIT AgentHost")
    if not (dest / "engine/dsh-sidecar/index.mjs").is_file():
        raise RuntimeError("Missing DSH sidecar")


def mac(stage):
    image = stage / "image"
    app = image / "Dougong Desktop.app"
    contents = app / "Contents"
    publish(contents / "MacOS")
    info = plistlib.loads((root / "src" / ui / "Packaging/Info.plist").read_bytes())
    info.update(CFBundleName="Dougong Desktop", CFBundleIconFile="Dougong.icns",
                CFBundleVersion="103", CFBundleShortVersionString=version.split("-")[0])
    (contents / "Info.plist").write_bytes(plistlib.dumps(info))
    iconset = stage / "Dougong.iconset"
    iconset.mkdir()
    for size in (16, 32, 128, 256, 512):
        for factor in (1, 2):
            suffix = "@2x" if factor == 2 else ""
            shutil.copyfile(icons / f"dougong-{size * factor}.png", iconset / f"icon_{size}x{size}{suffix}.png")
    (contents / "Resources").mkdir()
    run("iconutil", "-c", "icns", iconset, "-o", contents / "Resources/Dougong.icns")
    run("codesign", "--force", "--deep", "--sign", "-", app)
    run("codesign", "--verify", "--deep", "--strict", app)
    (image / "Applications").symlink_to("/Applications")
    run("hdiutil", "create", "-volname", "Dougong Desktop RC", "-srcfolder", image,
        "-format", "UDZO", "-ov", out / (name + ".dmg"))


def linux(stage):
    package = stage / "package"
    dest = package / "opt/dougong-desktop"
    publish(dest)
    for path, text in {
        "DEBIAN/control": f"""Package: dougong-desktop
Version: {version.replace('-', '~')}
Architecture: amd64
Maintainer: Dougong Desktop <noreply@users.noreply.github.com>
Depends: libc6, libstdc++6, libicu74 | libicu76 | libicu72, libssl3t64 | libssl3, libwebkit2gtk-4.1-0, libxkbcommon-x11-0, libfontconfig1, libgl1
Description: Dougong Desktop RC
""",
        "usr/share/applications/dougong-desktop.desktop": f"""[Desktop Entry]
Type=Application
Name=Dougong Desktop
Exec=/opt/dougong-desktop/{ui}
Icon=dougong-desktop
Terminal=false
Categories=Development;
"""
    }.items():
        file = package / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text(text)
    icon = package / "usr/share/icons/hicolor/256x256/apps/dougong-desktop.png"
    icon.parent.mkdir(parents=True)
    shutil.copyfile(icons / "dougong-256.png", icon)
    run("dpkg-deb", "--root-owner-group", "-Zxz", "-z3", "--build", package, out / (name + ".deb"))


def windows(stage):
    dest = stage / "app"
    publish(dest)
    iscc = Path(os.environ["ProgramFiles(x86)"]) / "Inno Setup 6/ISCC.exe"
    run(shutil.which("iscc") or iscc, "/Qp", f"/DPayloadPath={dest}", f"/DVersion={version}",
        f"/O{out}", f"/F{name}", root / "scripts/rc/windows.iss")


if __name__ == "__main__":
    out.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as tmp:
        {"darwin": mac, "win32": windows, "linux": linux}[sys.platform](Path(tmp).resolve())
