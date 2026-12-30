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
p=sp.Popen([exe],stdout=sp.PIPE,text=True)
for line in p.stdout:
    print(line.strip())
    if 'INPUT READY' in line or 'PICK READY' in line:
        pick='PICK READY' in line
        time.sleep(2 if pick else 0.5)
        if win and not pick:
            sp.run(["powershell","-NoProfile","-File","tests/InputProbe/paste.ps1"])
        elif win:
            keys=str(fixture)+'{ENTER}' if pick else '^v'
            sp.run(['powershell','-NoProfile','-Command',f'''$w=New-Object -ComObject WScript.Shell; $w.AppActivate("{'DGSelect' if pick else 'DGProbe'}"); Start-Sleep -Milliseconds 250; $w.SendKeys("{keys}")'''])
        elif mac:
            script=('keystroke "g" using {command down, shift down}\ndelay 0.7\nkeystroke "' +str(fixture)+'"\ndelay 0.7\nkey code 36\ndelay 1\nkey code 36' if pick else 'keystroke "v" using command down')
            sp.run(['osascript','-e','tell application "System Events"\n'+script+'\nend tell'],timeout=10)
        elif pick:
            sp.run(['xdotool','getactivewindow','getwindowname'])
            sp.run(['xclip','-selection','clipboard'],input=str(fixture).encode())
            sp.run(['xdotool','key','ctrl+l','sleep','0.5','key','ctrl+a','sleep','0.2','key','ctrl+v'])
            sp.run(['xdotool','sleep','1','key','Return','sleep','1','key','Return'])
        else:
            sp.run(['xdotool','key','ctrl+v'])
        if pick:
            try:p.wait(12)
            except sp.TimeoutExpired:p.kill()
sys.exit(p.wait())
