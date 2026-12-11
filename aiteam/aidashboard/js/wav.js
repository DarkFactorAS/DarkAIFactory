// Records the microphone to 16 kHz mono WAV (PCM16), the format whisper.cpp expects. Done in the browser so the
// server needs no ffmpeg. Ported from ThorDashboard (web/src/wav.ts).

const TARGET_RATE = 16000;

const WORKLET = `
class Capture extends AudioWorkletProcessor {
  process(inputs) {
    const ch = inputs[0] && inputs[0][0];
    if (ch) this.port.postMessage(ch.slice(0));
    return true;
  }
}
registerProcessor("capture", Capture);
`;

// Returns { stop(): Promise<Blob>, cancel(), level(): 0-1 }.
export async function startRecording() {
  const stream = await navigator.mediaDevices.getUserMedia({
    audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true },
  });
  let ctx;
  try {
    ctx = new AudioContext();
    const url = URL.createObjectURL(new Blob([WORKLET], { type: "text/javascript" }));
    try {
      await ctx.audioWorklet.addModule(url);
    } finally {
      URL.revokeObjectURL(url);
    }

    const source = ctx.createMediaStreamSource(stream);
    const node = new AudioWorkletNode(ctx, "capture");
    const chunks = [];
    let lastLevel = 0;
    node.port.onmessage = (e) => {
      chunks.push(e.data);
      let peak = 0;
      for (const v of e.data) peak = Math.max(peak, Math.abs(v));
      lastLevel = peak;
    };
    source.connect(node);

    const cleanup = () => {
      source.disconnect();
      node.disconnect();
      stream.getTracks().forEach((t) => t.stop());
      void ctx.close();
    };

    return {
      level: () => lastLevel,
      cancel: cleanup,
      async stop() {
        const rate = ctx.sampleRate;
        cleanup();
        const total = chunks.reduce((n, c) => n + c.length, 0);
        const pcm = new Float32Array(total);
        let off = 0;
        for (const c of chunks) {
          pcm.set(c, off);
          off += c.length;
        }
        return encodeWav(await resample(pcm, rate, TARGET_RATE), TARGET_RATE);
      },
    };
  } catch (error) {
    stream.getTracks().forEach((t) => t.stop());
    if (ctx) void ctx.close();
    throw error;
  }
}

async function resample(input, from, to) {
  if (from === to || input.length === 0) return input;
  const length = Math.ceil((input.length * to) / from);
  const offline = new OfflineAudioContext(1, length, to);
  const buf = offline.createBuffer(1, input.length, from);
  buf.copyToChannel(input, 0);
  const src = offline.createBufferSource();
  src.buffer = buf;
  src.connect(offline.destination);
  src.start();
  return (await offline.startRendering()).getChannelData(0);
}

export function encodeWav(samples, rate) {
  const view = new DataView(new ArrayBuffer(44 + samples.length * 2));
  const str = (o, s) => [...s].forEach((ch, i) => view.setUint8(o + i, ch.charCodeAt(0)));
  str(0, "RIFF");
  view.setUint32(4, 36 + samples.length * 2, true);
  str(8, "WAVE");
  str(12, "fmt ");
  view.setUint32(16, 16, true); // fmt chunk size
  view.setUint16(20, 1, true); // PCM
  view.setUint16(22, 1, true); // mono
  view.setUint32(24, rate, true);
  view.setUint32(28, rate * 2, true); // byte rate
  view.setUint16(32, 2, true); // block align
  view.setUint16(34, 16, true); // bits per sample
  str(36, "data");
  view.setUint32(40, samples.length * 2, true);
  for (let i = 0; i < samples.length; i++) {
    const s = Math.max(-1, Math.min(1, samples[i]));
    view.setInt16(44 + i * 2, s < 0 ? s * 0x8000 : s * 0x7fff, true);
  }
  return new Blob([view], { type: "audio/wav" });
}
