# helpers around the scanner: il(dll, method pattern), ctx(dll, method, text), run('callers', dll, pattern); D = Deformer, V/K = Sinking Variety
import subprocess,re,sys,os
S=os.path.join(os.environ.get("PERFLOG_OUT") or os.path.expanduser(r"~\perflogbuild"),r"scan\out\scan.exe")
W=os.path.join(os.environ.get("SEAPOWER_GAME") or "D:/SteamLibrary/steamapps/common/Sea Power","../../workshop/content/1286220/")
D=W+"3857519205/SeaPowerDeformer.dll";V=W+"3832310913/SinkingVariety.dll";K=W+"3832310913/SinkingVariety.BreakInTwo.dll"
def run(m,f,p): return subprocess.run([S,m,f,p],capture_output=True,text=True,encoding='utf-8',errors='replace').stdout.splitlines()
def sh(x): return re.sub(r'UnityEngine\.|SeaPowerDeformer\.|System\.|SinkingVariety\.(BreakInTwo\.)?','',x)[:170]
def il(f,p,n=60,k=r'^  (ldarg|ldloc|stloc|ldc|br\.s|br |pop|dup|ret|nop|add|sub|mul|div|conv|ldnull)'):
    for l in [sh(x) for x in run('il',f,p) if not re.search(k,x)][:n]: print(l)
def ctx(f,p,pat,a=6,b=12):
    L=run('il',f,p); print('##',p,len(L))
    for i,l in enumerate(L):
        if re.search(pat,l): print('\n'.join('   '+sh(x) for x in L[max(0,i-a):i+b])); print('   ---')
