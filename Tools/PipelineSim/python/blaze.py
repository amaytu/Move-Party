import sys, numpy as np, onnxruntime as ort
from PIL import Image
M_DIR=sys.argv[1]; IMG=sys.argv[2]
img=np.asarray(Image.open(IMG).convert('RGB'),dtype=np.float32)/255.0
H,W,_=img.shape
def anchors():
    a=[]
    for fm,n in [(28,2),(14,2),(7,6)]:
        for y in range(fm):
            for x in range(fm):
                for _ in range(n): a.append(((x+.5)/fm,(y+.5)/fm))
    return np.array(a,np.float32)
A=anchors(); print('anchors',A.shape)
ref=np.loadtxt(M_DIR+'/../Data/anchors.csv',delimiter=',')[:,:2]; print('anchor diff',abs(ref-A).max())
def affine(M,size):
    # M maps tensor pixel (x,y) -> image pixel (x,y); image y down here (numpy)
    out=np.zeros((size,size,3),np.float32)
    ys,xs=np.mgrid[0:size,0:size]
    px=M[0,0]*xs+M[0,1]*ys+M[0,2]; py=M[1,0]*xs+M[1,1]*ys+M[1,2]
    ix=np.round(px).astype(int); iy=np.round(py).astype(int)
    m=(ix>=0)&(ix<W)&(iy>=0)&(iy<H)
    out[m]=img[iy[m],ix[m]]
    return out
def T(x,y): return np.array([[1,0,x],[0,1,y],[0,0,1]],np.float32)
def S(s): return np.array([[s,0,0],[0,s,0],[0,0,1]],np.float32)
def R(t): c,s=np.cos(t),np.sin(t); return np.array([[c,-s,0],[s,c,0],[0,0,1]],np.float32)
size=max(W,H); M=T((W-size)/2,(H-size)/2)@S(size/224)
det=ort.InferenceSession(M_DIR+'/pose_detection.onnx')
boxes,scores=det.run(None,{'input_1':affine(M,224)[None]})
i=scores[0,:,0].argmax(); sc=1/(1+np.exp(-np.clip(scores[0,i,0],-100,100)))
print('det score',sc,'idx',i)
b=boxes[0,i]; anc=A[i]*224
def toimg(p): v=M@np.array([p[0],p[1],1]); return v[:2]
kp1=toimg(anc+b[4:6]); kp2=toimg(anc+b[6:8])
print('kp1 (hip center)',kp1,'kp2',kp2,'img',W,H)
d=kp2-kp1; radius=1.25*np.linalg.norm(d)
# rotation: body up vector should point up in crop. image y down: angle of d
theta=np.arctan2(d[1],d[0])   # in image y-down frame
rot=theta+np.pi/2            # rotate crop so d maps to -y (up)
M2=T(*kp1)@R(rot)@S(radius/128)@T(-128,-128)
lm=ort.InferenceSession(M_DIR+'/pose_landmarks_detector_full.onnx')
crop=affine(M2,256)
Image.fromarray((crop*255).astype(np.uint8)).save('crop.png')
o=lm.run(None,{'input_1':crop[None]})
names=[x.name for x in lm.get_outputs()]
L=o[names.index('Identity')][0].reshape(39,5); flag=o[names.index('Identity_1')][0,0]; Wd=o[names.index('Identity_4')][0].reshape(39,3)
print('flag',flag)
sig=lambda x:1/(1+np.exp(-x))
for j,n in [(0,'nose'),(11,'L shoulder'),(12,'R shoulder'),(15,'L wrist'),(16,'R wrist'),(23,'L hip'),(24,'R hip'),(27,'L ankle'),(28,'R ankle'),(33,'aux hip'),(34,'aux scale')]:
    p=(M2@np.array([L[j,0],L[j,1],1]))[:2]
    print(f'{n:11s} img=({p[0]:6.1f},{p[1]:6.1f}) z={L[j,2]:7.2f} vis={sig(L[j,3]):.2f} pres={sig(L[j,4]):.2f} world={np.round(Wd[j],3)}')
Rr=R(rot)[:2,:2]
for j,n in [(0,'nose'),(28,'R ankle'),(27,'L ankle'),(23,'L hip'),(24,'R hip')]:
    print('img-frame world',n,np.round(Rr@Wd[j,:2],3))
import json
json.dump({'W':W,'H':H,'scores':scores[0,:,0].tolist(),'boxes':boxes[0].reshape(-1).tolist(),
  'center':kp1.tolist(),'scale':kp2.tolist(),
  'landmarks':o[names.index('Identity')][0].tolist(),'world':Wd.reshape(-1).tolist(),
  'expected_img':[(M2@np.array([L[j,0],L[j,1],1]))[:2].tolist() for j in range(39)],
  'expected_world_img':[(Rr@Wd[j,:2]).tolist()+[float(Wd[j,2])] for j in range(39)]},open('blaze.json','w'))
