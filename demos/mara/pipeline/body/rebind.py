"""Move the reference pose to open hands and untwisted forearms. The photo fit left the forearm turned 75 degrees and the thumb curled
over; blending joints across that much rotation is what folds a wrist. Run after neck.py."""
import numpy as np
store=dict(np.load('bodyA.npz'))
if 'bind' in store: store.pop('bind');store['V'],store['J']=store['Vneck'],store['Jneck'];np.savez_compressed('bodyA.npz',**store)
from poses import *
N=M0.copy()
for n in P:
    if n[:2] in('l_','r_') and 'scale' not in n and any(z in n for z in('wrist','lowarm_twist','index','middle','ring','pinky','thumb')): N[AI[n]]=0
for s_ in 'lr':
    N[AI[s_+'_lowarm_twist']]=-.6;N[AI[s_+'_wrist_rz']]=-.08;N[AI[s_+'_thumb2_rz']]=.15
    for z in('index','middle','ring','pinky'): N[AI[f'{s_}_{z}1_rz']]=.18;N[AI[f'{s_}_{z}2_rz']]=.2;N[AI[f'{s_}_{z}3_rz']]=.1
W=np.zeros((len(V),127));np.add.at(W,(np.arange(len(V))[:,None],si),W8);W/=W.sum(1)[:,None];D,t=delta(N);V1=np.einsum('vj,jab,vb->va',W,D,V)+W@t;J1=np.einsum('nab,nb->na',D,Jp)+t
arm=np.isin(dom,list(range(39,74))+list(range(75,110)));V1=np.where((W[:,list(range(40,65))+list(range(65,69))+list(range(76,105))].sum(1)>0)[:,None],V1,V)
store.update(Vneck=V,Jneck=Jp,V=V1,J=J1,bind=N);np.savez_compressed('bodyA.npz',**store);print('moved points',(np.linalg.norm(V1-V,axis=1)>.01).sum())
