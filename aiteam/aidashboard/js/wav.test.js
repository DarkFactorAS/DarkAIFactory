// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { encodeWav, startRecording } from "./wav.js";

const readBlob = (blob) =>
  new Promise((resolve) => {
    const r = new FileReader();
    r.onload = () => resolve(new DataView(r.result));
    r.readAsArrayBuffer(blob);
  });

let track;
let node;
let ctxState;
beforeEach(() => {
  track = { stop: vi.fn() };
  node = { port: {}, disconnect: vi.fn() };
  ctxState = { sampleRate: 16000, close: vi.fn(), addModule: vi.fn(async () => {}), source: { connect: vi.fn(), disconnect: vi.fn() } };
  Object.defineProperty(navigator, "mediaDevices", { configurable: true, value: { getUserMedia: vi.fn(async () => ({ getTracks: () => [track] })) } });
  vi.stubGlobal(
    "AudioContext",
    class {
      constructor() {
        this.sampleRate = ctxState.sampleRate;
        this.audioWorklet = { addModule: ctxState.addModule };
        this.close = ctxState.close;
      }
      createMediaStreamSource() {
        return ctxState.source;
      }
    },
  );
  vi.stubGlobal("AudioWorkletNode", class { constructor() { return node; } });
  URL.createObjectURL = vi.fn(() => "blob:x");
  URL.revokeObjectURL = vi.fn();
});
afterEach(() => vi.unstubAllGlobals());

test("encodeWav writes a PCM16 mono header and clamps samples", async () => {
  const view = await readBlob(encodeWav(new Float32Array([0, 1, -1, 2, -2, 0.5]), 16000));
  expect(String.fromCharCode(view.getUint8(0), view.getUint8(1), view.getUint8(2), view.getUint8(3))).toBe("RIFF");
  expect(view.getUint32(24, true)).toBe(16000);
  expect(view.getUint32(40, true)).toBe(12);
  expect(view.getInt16(46, true)).toBe(0x7fff);
  expect(view.getInt16(48, true)).toBe(-0x8000);
  expect(view.getInt16(50, true)).toBe(0x7fff);
  expect(view.getInt16(52, true)).toBe(-0x8000);
});

test("records chunks, reports level and stops with a wav blob", async () => {
  const rec = await startRecording();
  expect(rec.level()).toBe(0);
  node.port.onmessage({ data: new Float32Array([0.1, -0.4]) });
  node.port.onmessage({ data: new Float32Array([0.2]) });
  expect(rec.level()).toBeCloseTo(0.2);
  const blob = await rec.stop();
  expect((await readBlob(blob)).getUint32(40, true)).toBe(6);
  expect(track.stop).toHaveBeenCalled();
  expect(URL.revokeObjectURL).toHaveBeenCalled();
});

test("cancel releases the microphone", async () => {
  const rec = await startRecording();
  rec.cancel();
  expect(track.stop).toHaveBeenCalled();
  expect(ctxState.close).toHaveBeenCalled();
});

test("resamples when the context rate differs", async () => {
  ctxState.sampleRate = 48000;
  const copyToChannel = vi.fn();
  vi.stubGlobal(
    "OfflineAudioContext",
    class {
      destination = {};
      createBuffer() { return { copyToChannel }; }
      createBufferSource() { return { connect: vi.fn(), start: vi.fn() }; }
      async startRendering() { return { getChannelData: () => new Float32Array([0.1, 0.2]) }; }
    },
  );
  const rec = await startRecording();
  node.port.onmessage({ data: new Float32Array([0.1, 0.2, 0.3]) });
  const blob = await rec.stop();
  expect(copyToChannel).toHaveBeenCalled();
  expect((await readBlob(blob)).getUint32(40, true)).toBe(4);
  // empty input skips resampling
  const empty = await startRecording();
  expect((await readBlob(await empty.stop())).getUint32(40, true)).toBe(0);
});

test("setup failure stops the stream and rethrows", async () => {
  ctxState.addModule.mockRejectedValue(new Error("no worklet"));
  await expect(startRecording()).rejects.toThrow("no worklet");
  expect(track.stop).toHaveBeenCalled();
  expect(ctxState.close).toHaveBeenCalled();
});
