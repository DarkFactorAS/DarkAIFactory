// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { act, cleanup, renderHook, waitFor } from "@testing-library/react";

const getSpeechLanguage = vi.hoisted(() => vi.fn());
vi.mock("./agentApi.js", () => ({ getSpeechLanguage }));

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

test("webSpeechSupported reflects the browser", () => {
  expect(speech.webSpeechSupported).toBe(true);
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
