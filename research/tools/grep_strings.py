import sys,re,os
pat=re.compile(sys.argv[1].encode(),re.I)
for path in sys.argv[2:]:
    d=open(path,'rb').read(); found=set()
    for m in re.finditer(rb'[\x20-\x7e]{6,}',d):
        s=m.group()
        if pat.search(s): found.add(s[:160])
    for m in re.finditer(rb'(?:[\x20-\x7e]\x00){6,}',d):
        s=m.group().decode('utf-16le').encode()
        if pat.search(s): found.add(b'W:'+s[:160])
    if found:
        print('==',path,len(found))
        for s in sorted(found)[:int(os.environ.get('LIM','40'))]: print('  ',s.decode('latin1'))
