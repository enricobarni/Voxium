import onnxruntime as ort, numpy as np, time
M='C:/Voxium/models/'
def bench(sess, feeds, n=5):
    sess.run(None, feeds); t=time.perf_counter()
    for _ in range(n): sess.run(None, feeds)
    return (time.perf_counter()-t)/n*1000
so=ort.SessionOptions(); so.intra_op_num_threads=6
rm=ort.InferenceSession(M+'rmvpe.onnx',so,providers=['CPUExecutionProvider'])
sy=ort.InferenceSession(M+'voices/voxium-base/model.onnx',so,providers=['CPUExecutionProvider'])
for T in (32,64,128):
    print(f'rmvpe mel T={T} ({T*10} ms): {bench(rm,{"input":np.random.rand(1,128,T).astype(np.float32)}):.0f} ms')
for T,ret in ((50,25),(60,30),(80,30),(100,50)):
    f={'phone':np.random.randn(1,T,768).astype(np.float32),'phone_lengths':np.array([T]),'pitch':np.full((1,T),60,dtype=np.int64),'pitchf':np.full((1,T),180,dtype=np.float32),'sid':np.array([0]),'rnd':np.random.randn(1,192,T).astype(np.float32),'skip_head':np.array([T-ret-4]),'return_length':np.array([ret])}
    print(f'synth ctx={T*10}ms out={ret*10}ms: {bench(sy,f):.0f} ms')
