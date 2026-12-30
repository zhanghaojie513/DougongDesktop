import subprocess as sp, sys, time
win=sys.platform=='win32'
if win:
    sp.run(['powershell','-NoProfile','-Command','Add-Type -AssemblyName System.Windows.Forms; [Windows.Forms.InputLanguage]::InstalledInputLanguages|Format-List; Get-WinUserLanguageList'])
p=sp.Popen(['probe/InputProbe'+('.exe' if win else '')],stdout=sp.PIPE,text=True)
for l in p.stdout:
    print(l.strip())
    if 'INPUT READY' in l:
        if win:
            sp.run(['powershell','-NoProfile','-Command','''Add-Type -AssemblyName System.Windows.Forms; $w=New-Object -ComObject WScript.Shell; $w.AppActivate("DGProbe"); Start-Sleep -Milliseconds 500; $w.SendKeys("nihao ");'''])
        else:
            sp.run(['ibus','engine','libpinyin'])
            time.sleep(1)
            sp.run(['ibus','engine'])
            sp.run(['xdotool','type','--delay','200','nihao'])
            time.sleep(1)
            sp.run(['xdotool','key','space'])
sys.exit(p.wait())
