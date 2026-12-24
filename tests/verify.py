import sys,time,pathlib

import olefile,tifffile
import struct
from pathlib import Path
def verify(path,out,first=1,last=None):
  path=Path(path)
  t=time.time()
  with olefile.OleFileIO(str(path)) as inp:
    def get(n,c='i'):
      return struct.unpack('<'+c,inp.openstream('ImageInfo/'+n).read(4))[0]
    w,h,z,typ=[get(n) for n in ('ImageWidth','ImageHeight','NoOfImages','DataType')]
    p=get('PixelSize','f')
    print('testing',path.name,w,h,z,typ,p,flush=True)
    if last is None:last=z
    files=list(sorted(out.glob('*.tif')))
    stack=files[0].name=='Stack.tif'
    assert len(files)==(1 if stack else last-first+1)
    if stack:
      tf=tifffile.TiffFile(files[0])
      print('BigTIFF',tf.is_bigtiff,'series',tf.series[0].shape,len(tf.pages),flush=True)
      assert len(tf.pages)==last-first+1
    for i in range(first,last+1):
      n=i-first
      if not stack:
        assert files[n].stem.endswith('%06d'%i)
        tf=tifffile.TiffFile(files[n])
      page=tf.pages[n if stack else 0]
      assert page.shape==(h,w) and page.dtype.name==('uint16' if typ==5 else 'float32')
      assert 'Image=%d;'%i in page.description
      for dim in ['XResolution','YResolution']:
        a,b=page.tags[dim].value
        assert abs(a/b*p/10000-1)<1e-6
      assert page.tags['ResolutionUnit'].value==3
      im=page.asarray()
      ref=inp.openstream("ImageData%d/Image%d"%((i-1)//100+1,i)).read()
      assert ref==im.tobytes(),i
      if not stack: tf.close()
      if i%500==0:print('checked',i,round(time.time()-t,2),flush=True)
    if stack:tf.close()
    print('PASS',path.name,last-first+1,'frames',w*h*(last-first+1),'pixels',round(time.time()-t,2),'s',flush=True)
