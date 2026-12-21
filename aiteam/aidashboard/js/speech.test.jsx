// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { act, cleanup, renderHook, waitFor } from "@testing-library/react";

const startRecording = vi.hoisted(() => vi.fn());
vi.mock("./wav.js", () => ({ startRecording }));
const getSpeechLanguage = vi.hoisted(() => vi.fn());
vi.mock("./agentApi.js", () => ({ getSpeechLanguage }));
vi.mock("./auth.jsx", () => ({ apiFetch: (...a) => fetch(...a) }));

class FakeRecognition {
  static last;
  constructor() {
    FakeRecognition.last = this;
    this.start = vi.fn();
    this.stop = vi.fn(() => this.onend?.());
    this.abort = vi.fn();
  }
}

let speech;
beforeEach(async () => {
  window.localStorage.clear();
  window.webkitSpeechRecognition = FakeRecognition;
  vi.resetModules();
  speech = await import("./speech.js");
});
afterEach(() => {
  cleanup();
  delete window.webkitSpeechRecognition;
  vi.unstubAllGlobals();
  vi.clearAllMocks();
});

test("pickEngine", () => {
  expect(speech.webSpeechSupported).toBe(true);
  expect(speech.pickEngine("web", true, true)).toBe("web");
  expect(speech.pickEngine("web", true, false)).toBeNull();
  expect(speech.pickEngine("whisper", true, true)).toBe("whisper");
  expect(speech.pickEngine("whisper", false, true)).toBeNull();
  expect(speech.pickEngine("auto", true, true)).toBe("whisper");
  expect(speech.pickEngine("auto", false, true)).toBe("web");
  expect(speech.pickEngine("auto", false, false)).toBeNull();
});

test("speech preference persists and tolerates blocked storage", () => {
  expect(speech.loadSpeechPref()).toBe("auto");
  speech.saveSpeechPref("web");
  expect(speech.loadSpeechPref()).toBe("web");
  window.localStorage.setItem("aidashboard.speechEngine", "junk");
  expect(speech.loadSpeechPref()).toBe("auto");
  const get = vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => { throw new Error("b"); });
  const set = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new Error("b"); });
  expect(speech.loadSpeechPref()).toBe("auto");
  speech.saveSpeechPref("web");
  get.mockRestore();
  set.mockRestore();
});

test("useWebSpeech delivers final text, interim text and errors", () => {
  const onFinal = vi.fn();
  const { result, unmount } = renderHook(() => speech.useWebSpeech(onFinal, "en-US"));
  act(() => result.current.start());
  const rec = FakeRecognition.last;
  expect(rec.lang).toBe("en-US");
  expect(result.current.listening).toBe(true);
  act(() => result.current.start()); // already running
  act(() =>
    rec.onresult({
      resultIndex: 0,
      results: [Object.assign([{ transcript: " hello " }], { isFinal: true }), Object.assign([{ transcript: "wor" }], { isFinal: false })],
    }),
  );
  expect(onFinal).toHaveBeenCalledWith("hello");
  expect(result.current.interim).toBe("wor");
  act(() => rec.onerror({ error: "not-allowed" }));
  expect(result.current.error).toBe("Microphone access was denied.");
  act(() => rec.onerror({ error: "weird" }));
  expect(result.current.error).toBe("Error: weird");
  act(() => rec.onerror({ error: "aborted" }));
  expect(result.current.error).toBe("Error: weird");
  act(() => result.current.stop());
  expect(result.current.listening).toBe(false);
  act(() => result.current.start());
  unmount();
  expect(FakeRecognition.last.abort).toHaveBeenCalled();
});

test("useWebSpeech does nothing when unsupported", async () => {
  delete window.webkitSpeechRecognition;
  vi.resetModules();
  const mod = await import("./speech.js");
  const { result } = renderHook(() => mod.useWebSpeech(() => {}, "en"));
  act(() => result.current.start());
  expect(result.current.listening).toBe(false);
  expect(result.current.supported).toBe(false);
});

test("useWhisper loads status, records and transcribes", async () => {
  const fetchMock = vi.fn(async (url) =>
    url === "/api/transcribe/status" ? { ok: true, json: async () => ({ available: true }) } : { ok: true, json: async () => ({ text: "spoken" }) },
  );
  vi.stubGlobal("fetch", fetchMock);
  const rec = { stop: vi.fn(async () => new Blob(["x"])), cancel: vi.fn() };
  startRecording.mockResolvedValue(rec);
  const onText = vi.fn();
  const { result, unmount } = renderHook(() => speech.useWhisper(onText));
  await waitFor(() => expect(result.current.ready).toBe(true));
  await act(async () => result.current.stop()); // nothing recording
  await act(async () => result.current.start());
  await act(async () => result.current.start()); // already recording
  expect(result.current.phase).toBe("recording");
  await act(async () => result.current.stop());
  expect(onText).toHaveBeenCalledWith("spoken");
  expect(result.current.phase).toBe("idle");
  await act(async () => result.current.start());
  unmount();
  expect(rec.cancel).toHaveBeenCalled();
});

test("useWhisper reports start, status and transcription errors", async () => {
  const fetchMock = vi.fn(async (url) => {
    if (url === "/api/transcribe/status") return { ok: false };
    return { ok: false, status: 500, json: async () => { throw new Error("x"); } };
  });
  vi.stubGlobal("fetch", fetchMock);
  const { result } = renderHook(() => speech.useWhisper(() => {}));
  await waitFor(() => expect(fetchMock).toHaveBeenCalled());
  expect(result.current.ready).toBe(false);
  startRecording.mockRejectedValueOnce(Object.assign(new Error("denied"), { name: "NotAllowedError" }));
  await act(async () => result.current.start());
  expect(result.current.error).toBe("Microphone access was denied.");
  startRecording.mockRejectedValueOnce(new Error("other"));
  await act(async () => result.current.start());
  expect(result.current.error).toBe("other");
  startRecording.mockResolvedValueOnce({ stop: async () => new Blob(["x"]), cancel: vi.fn() });
  await act(async () => result.current.start());
  await act(async () => result.current.stop());
  expect(result.current.error).toBe("Transcription failed (500)");
});

test("useWhisper tolerates a failing status request and server error text", async () => {
  const fetchMock = vi.fn(async (url) => {
    if (url === "/api/transcribe/status") throw new Error("down");
    return { ok: false, status: 400, json: async () => ({ error: "bad audio" }) };
  });
  vi.stubGlobal("fetch", fetchMock);
  const { result } = renderHook(() => speech.useWhisper(() => {}));
  startRecording.mockResolvedValueOnce({ stop: async () => new Blob(["x"]), cancel: vi.fn() });
  await act(async () => result.current.start());
  await act(async () => result.current.stop());
  expect(result.current.error).toBe("bad audio");
  expect(result.current.status).toBeNull();
});

test.each(["en-US", "nb-NO"])("useSpeechLanguage returns the configured %s", async (value) => {
  getSpeechLanguage.mockResolvedValue({ speechLanguage: value });
  const { result } = renderHook(() => speech.useSpeechLanguage());
  await waitFor(() => expect(result.current).toBe(value));
});

test.each([["rejects", () => getSpeechLanguage.mockRejectedValue(new Error("x"))], ["is empty", () => getSpeechLanguage.mockResolvedValue({ speechLanguage: "" })]])(
  "useSpeechLanguage falls back to navigator.language when the request %s",
  async (_n, setup) => {
    setup();
    const { result } = renderHook(() => speech.useSpeechLanguage());
    await act(async () => {});
    expect(result.current).toBe(navigator.language || "en-US");
  },
);

test("useWebSpeech sets rec.lang to the lang argument", () => {
  const { result } = renderHook(() => speech.useWebSpeech(vi.fn(), "nb-NO"));
  act(() => result.current.start());
  expect(FakeRecognition.last.lang).toBe("nb-NO");
});
