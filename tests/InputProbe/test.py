import subprocess as sp, sys, os, time, pathlib, shutil
win=sys.platform=='win32'
mac=sys.platform=='darwin'
fixture=pathlib.Path('sample file.txt').resolve()
fixture.write_text('fixture')
exe='probe/InputProbe'+('.exe' if win else '')
if mac:
    d=pathlib.Path('DGProbe.app/Contents')
    d.mkdir(parents=True)
    shutil.move('probe',d/'MacOS')
    (d/'Info.plist').write_text(pathlib.Path('src/DougongDesktop.AwA.Desktop/Packaging/Info.plist').read_text().replace('DougongDesktop.AwA.Desktop','InputProbe'))
    exe=d/'MacOS/InputProbe'
p=sp.Popen([exe],stdout=sp.PIPE,text=True,encoding="utf-8")
log=''
for line in p.stdout:
    log+=line
    print(line.strip())
    if 'INPUT READY' in line or 'PICK READY' in line:
        pick='PICK READY' in line
        time.sleep(5 if pick else 0.5)
        if win and not pick:
            sp.run(["powershell","-NoProfile","-File","tests/InputProbe/paste.ps1"])
        elif win:
            sp.run(["powershell","-NoProfile","-File","tests/InputProbe/pick.ps1"],timeout=12)
        elif mac:
            script=('keystroke "g" using {command down, shift down}\ndelay 0.7\nkeystroke "' +str(fixture)+'"\ndelay 0.7\nkey code 36\ndelay 1\nkey code 36' if pick else 'keystroke "v" using command down')
            sp.run(['osascript','-e','tell application "System Events"\n'+script+'\nend tell'],timeout=10)
        elif pick:
            sp.run(['xdotool','search','--sync','--onlyvisible','--name','DGSelect','windowactivate','--sync','sleep','0.6'],timeout=12)
            sp.run(['xclip','-selection','clipboard'],input=str(fixture).encode())
            sp.run(['xdotool','key','ctrl+l','sleep','0.5','key','ctrl+a','sleep','0.2','key','ctrl+v'])
            sp.run(['xdotool','sleep','1','key','Return','sleep','1','key','Return'])
        else:
            sp.run(['xdotool','key','ctrl+v'])
        if not pick:
            time.sleep(.6)
            if win:
                sp.run(["powershell","-NoProfile","-STA","-File","tests/InputProbe/drag.ps1"],timeout=8)
            else:
                src=sp.Popen(['/usr/bin/python3','tests/InputProbe/drag.py'])
                time.sleep(1)
                sp.run(['bash','-c',"""
                dest=$(xdotool search --name DGProbe |tail -1)
                from=$(xdotool search --name DGSource |tail -1)
                xdotool getwindowgeometry "$dest"
                xdotool mousemove --window "$from" 50 55 mousedown 1 sleep 0.3 mousemove_relative 20 20 sleep 0.4
                for x in 100 120 150 170 190 210 230 250 270 290; do xdotool mousemove --window "$dest" $x 190 sleep 0.12; done
                xdotool sleep 0.5 mouseup 1 sleep 0.6
                """])
                src.terminate()
        if pick:
            try:p.wait(22)
            except sp.TimeoutExpired:p.kill()
print("probe exit",p.wait(),ascii([l for l in log.splitlines() if l.startswith("INPUT value")]))
assert p.returncode==0 and "PASS native drop" in log and "PASS native picker" in log and "INPUT value=中文测试 📂 A B" in log
