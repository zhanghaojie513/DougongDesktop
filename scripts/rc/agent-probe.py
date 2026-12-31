"""Compile a fresh managed extension against the installed JIT engine, then check activation via IPC."""
import json
import shutil
from pathlib import Path
import socket
import subprocess
import sys
from xml.sax.saxutils import escape

mode, engine, target = sys.argv[1:]
folder = Path(target).resolve()
if mode == "build":
    folder.mkdir(parents=True, exist_ok=False)
    source = folder / ".source"
    source.mkdir()
    project = source / "probe.csproj"
    framework = Path(engine).resolve() / "DougongDesktop.Framework.dll"
    project.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
  <ItemGroup><Reference Include="DougongDesktop.Framework">
    <HintPath>{escape(str(framework))}</HintPath><Private>false</Private>
  </Reference></ItemGroup>
</Project>""")
    (source / "Probe.cs").write_text("""
using System;
using System.IO;
using System.Runtime.CompilerServices;
using DougongDesktop.Framework;
public sealed class HybridProbe : IDesktopAgentExtension
{
    public string Id => "rc.jit.probe";
    public string DisplayName => "RC JIT probe";
    public HybridProbe()
    {
        if (!RuntimeFeature.IsDynamicCodeSupported) throw new NotSupportedException();
        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("DOUGONG_UI_PLUGINS"), "probe.pid"),
            Environment.ProcessId.ToString());
    }
}
""")
    subprocess.run(["dotnet", "build", project, "-c", "Release", "-o", source / "out", "-p:NuGetAudit=false"], check=True)
    shutil.copyfile(source / "out/probe.dll", folder / "probe.dll")
elif mode == "verify":
    endpoint = json.loads(Path(engine).read_text())
    with socket.create_connection(("127.0.0.1", endpoint["port"]), timeout=20) as conn:
        conn.sendall(b'{"method":"skill/list","requestId":"rc-plugin"}\n')
        with conn.makefile("rb") as reader:
            for line in reader:
                event = json.loads(line)
                if event.get("requestId") == "rc-plugin":
                    if event["method"] != "skill/listed":
                        raise RuntimeError(event["method"])
                    break
            else:
                raise RuntimeError("AgentHost disconnected")
    if int((folder / "probe.pid").read_text()) != endpoint["pid"]:
        raise RuntimeError("Probe ran in the wrong process")
    print("PASS installed JIT engine loaded a new third-party DLL")
else:
    raise ValueError(mode)
