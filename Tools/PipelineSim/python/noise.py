import sys, time, numpy as np, onnxruntime as ort
from PIL import Image
M_DIR=sys.argv[1]; IMG=sys.argv[2]
img=np.asarray(Image.open(IMG).convert('RGB'),dtype=np.float32)/255.0; H,W,_=img.shape
def T(x,y): return np.array([[1,0,x],[0,1,y],[0,0,1]],np.float32)
def S(s): return np.array([[s,0,0],[0,s,0],[0,0,1]],np.float32)
def R(t): c,s=np.cos(t),np.sin(t); return np.array([[c,-s,0],[s,c,0],[0,0,1]],np.float32)
def affine(src,M,size):
    ys,xs=np.mgrid[0:size,0:size].astype(np.float32)+0.5
    px=M[0,0]*xs+M[0,1]*ys+M[0,2]-0.5; py=M[1,0]*xs+M[1,1]*ys+M[1,2]-0.5
    x0=np.floor(px).astype(int); y0=np.floor(py).astype(int); fx=(px-x0)[...,None]; fy=(py-y0)[...,None]
    def g(x,y):
        m=(x>=0)&(x<W)&(y>=0)&(y<H); o=np.zeros((size,size,3),np.float32); o[m]=src[y[m],x[m]]; return o
    return (g(x0,y0)*(1-fx)*(1-fy)+g(x0+1,y0)*fx*(1-fy)+g(x0,y0+1)*(1-fx)*fy+g(x0+1,y0+1)*fx*fy)
kp1=np.array([1512.85,793.25]); kp2=np.array([1163.13,1170.94])
lm=ort.InferenceSession(M_DIR+'/pose_landmarks_detector_full.onnx'); lite=ort.InferenceSession(M_DIR+'/pose_landmarks_detector_lite.onnx')
names=[x.name for x in lm.get_outputs()]
rng=np.random.default_rng(0)
def run(sess,dx,dy,ds,noise):
    d=kp2-kp1; radius=1.25*np.linalg.norm(d)*(1+ds); rot=np.arctan2(d[1],d[0])+np.pi/2
    M2=T(kp1[0]+dx,kp1[1]+dy)@R(rot)@S(radius/128)@T(-128,-128)
    src=np.clip(img+rng.normal(0,noise,img.shape).astype(np.float32),0,1) if noise>0 else img
    crop=affine(src,M2,256)
    o=sess.run(None,{'input_1':crop[None].astype(np.float32)})
    Wd=o[names.index('Identity_4')][0].reshape(39,3); L=o[names.index('Identity')][0].reshape(39,5)
    Rr=R(rot)[:2,:2]; w=np.concatenate([(Rr@Wd[:,:2].T).T,Wd[:,2:3]],1)
    img_pts=np.array([(M2@np.array([L[j,0],L[j,1],1]))[:2] for j in range(39)])
    return w,img_pts
for label,sess in [('full',lm),('lite',lite)]:
    ws=[];ims=[]
    for k in range(40):
        w,i=run(sess,rng.normal(0,1.5),rng.normal(0,1.5),rng.normal(0,0.01),2/255)
        ws.append(w);ims.append(i)
    ws=np.array(ws); ims=np.array(ims)
    body=list(range(11,33))
    # tremor dos pontos 3D, relativo ao quadril (é o que a pontuação/avatar usam)
    hip=(ws[:,23]+ws[:,24])/2; rel=ws-hip[:,None,:]
    sd=rel.std(0)  # (39,3)
    t=time.time(); [sess.run(None,{'input_1':np.zeros((1,256,256,3),np.float32)}) for _ in range(20)]; ms=(time.time()-t)/20*1000
    print(f"{label}: tremor 3D médio (corpo) {np.linalg.norm(sd[body],axis=1).mean()*100:.2f} cm, máx {np.linalg.norm(sd[body],axis=1).max()*100:.2f} cm "
          f"(punhos {np.linalg.norm(sd[[15,16]],axis=1).mean()*100:.2f} cm, tornozelos {np.linalg.norm(sd[[27,28]],axis=1).mean()*100:.2f} cm); "
          f"tremor na imagem {np.linalg.norm(ims.std(0)[body],axis=1).mean():.2f} px; CPU {ms:.0f} ms/frame")
    np.save(f'noise_{label}.npy', sd)
