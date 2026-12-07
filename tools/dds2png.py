import sys,zlib,struct,numpy as np
def png(path,a):
    h,w,_=a.shape; raw=b''.join(b'\0'+a[y].tobytes() for y in range(h))
    ck=lambda t,d:struct.pack('>I',len(d))+t+d+struct.pack('>I',zlib.crc32(t+d))
    open(path,'wb').write(b'\x89PNG\r\n\x1a\n'+ck(b'IHDR',struct.pack('>IIBBBBB',w,h,8,6,0,0,0))+ck(b'IDAT',zlib.compress(raw))+ck(b'IEND',b''))
d=open(sys.argv[1],'rb').read()
h,w=struct.unpack('<II',d[12:20]); a=np.frombuffer(d[148:148+w*h*4],np.uint8).reshape(h,w,4)
png(sys.argv[2],a); print(w,h,a[0,0],a[100,100])
