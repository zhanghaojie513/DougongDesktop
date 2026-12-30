import os,sys,time,json,subprocess as sp,threading,http.server,ctypes
from pathlib import Path
from PIL import ImageGrab,Image
win=os.name=='nt'
out=Path('shots').resolve()
out.mkdir(exist_ok=True)
home=Path.home()/'.dougong-desktop'
home.mkdir(exist_ok=True)
cwd=out.parent/'Dougong'
cwd.mkdir(exist_ok=True)
class Site(http.server.BaseHTTPRequestHandler):
 def do_GET(self):
  self.send_response(200)
  self.send_header('Content-Type','text/html;charset=utf-8')
  self.end_headers()
  self.wfile.write('<title>本地验收</title><body style="background:#def3fc;padding:20px"><h2>斗拱 · WebView</h2><p>正文渲染测试 ABC 123</p><button>测试</button>'.encode())
server=http.server.HTTPServer(('127.0.0.1',0),Site)
threading.Thread(target=server.serve_forever,daemon=True).start()
if win:
 u=ctypes.windll.user32
 u.SetProcessDPIAware()
def snap(pid,dpi=96):
 if not win:
  return ImageGrab.grab(xdisplay=os.environ['DISPLAY'])
 from ctypes import wintypes as w
 wins=[]
 @ctypes.WINFUNCTYPE(w.BOOL,w.HWND,w.LPARAM)
 def cb(hwnd,_):
  p=w.DWORD()
  u.GetWindowThreadProcessId(hwnd,ctypes.byref(p))
  if p.value==pid and u.IsWindowVisible(hwnd):
   rect=w.RECT()
   u.GetWindowRect(hwnd,ctypes.byref(rect))
   wins.append(((rect.right-rect.left)*(rect.bottom-rect.top),hwnd,rect))
  return True
 u.EnumWindows(cb,0)
 _,hwnd,r=max(wins,key=lambda v:v[0])
 print('DPI',u.GetDpiForWindow(hwnd),r.right-r.left,r.bottom-r.top,flush=True)
 if dpi!=96:
  rec=w.RECT(0,0,round(656*dpi/96),round(519*dpi/96))
  u.SendMessageW(hwnd,0x02e0,dpi*65537,ctypes.byref(rec))
  time.sleep(2)
 if dpi==96:
  try:
   p=w.POINT()
   u.ClientToScreen(hwnd,ctypes.byref(p))
   t=w.RECT()
   u.GetClientRect(hwnd,ctypes.byref(t))
   ImageGrab.grab(bbox=(p.x,p.y,p.x+t.right,p.y+t.bottom)).save(out/(str(pid)+'-screen.png'))
  except Exception as e: print(e)
 return ImageGrab.grab(window=hwnd)
def run(old,scene,theme,width,height,scale=1,mode=""):
 name=('old' if old else 'arc')+f'-{scene}-{theme}-{width}-{scale}'
 name+=mode
 (home/'ui.json').write_text(json.dumps(dict(windowWidth=width,windowHeight=height,themeAppearance=theme,dockVisible=scene=='browser')))
 env=dict(os.environ,WEBVIEW2_USER_DATA_FOLDER=str(cwd/'profile'),METRICS=str(out/(name+'.json')),SCENE=scene,NO_APPROVAL='yes',LOCAL_PREVIEW='http://127.0.0.1:%d/'%server.server_port,AWAUI_SCALE=str(scale),AVALONIA_GLOBAL_SCALE_FACTOR=str(scale))
 if mode=='gtk': env.update(GDK_GL='disable',WEBKIT_DISABLE_DMABUF_RENDERER='1')
 app='DougongDesktop.'+('App' if old else 'AwA.Desktop')
 exe=Path('src',app,'bin','Release','net11.0',app+('.exe' if win else '')).resolve()
 with open(out/(name+'.log'),'wb') as f:
  proc=sp.Popen([exe]+(['--software'] if mode=='soft' else []),cwd=cwd,env=env,stderr=f,stdout=f)
  try:
   time.sleep(14 if scene=='browser' and not old else 7)
   if proc.poll()!=None: raise RuntimeError(proc.returncode)
   img=snap(proc.pid).convert('RGB')
   if win and not old and scene=='browser':
    for path in out.glob('*.rgba'):
     sx,sy=map(int,path.name.split('.')[-3:-1])
     Image.frombytes('RGBA',(sx,sy),path.read_bytes()).save(out/'webview.png')
     path.unlink()
   if win and not old and scene=='StartRename':
    for dpi in [120,144,192]:
     snap(proc.pid,dpi).save(out/(name+f'-dpi{dpi}.png'))
   if not win:
    from PIL import ImageChops
    img=img.crop(ImageChops.difference(img,Image.new('RGB',img.size,(0,0,0))).getbbox())
   img.save(out/(name+'.png'))
   print(name,img.size,img.getpixel((img.width-40,img.height//2)),flush=True)
  except Exception as err: print(name,err,flush=True)
  finally:
   proc.kill()
   proc.wait()
for old in [False]:
 run(old,'browser','light',1024,680,1)
 run(old,'OpenPalette','dark',1024,680)
 run(old,'StartRename','light',640,480)
if not win:
 run(False,'browser','dark',1024,680,1.5)
 run(False,'browser','light',1024,680,1.25)
 run(False,'OpenPalette','light',640,480,2)

