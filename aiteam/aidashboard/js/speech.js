import { useCallback, useEffect, useRef, useState } from "react";
import { getSpeechLanguage } from "./agentApi.js";
import { apiFetch } from "./auth.jsx";
import { startRecording } from "./wav.js";

// Speech to text for the microphone in the New task bar (ported from ThorDashboard, web/src/speech.ts):
// the browser's Web Speech API, or local whisper.cpp through /api/transcribe.

// ---------- Web Speech API ----------

const Recognition =
  typeof window === "undefined" ? undefined : window.SpeechRecognition ?? window.webkitSpeechRecognition;

export const webSpeechSupported = !!Recognition;

const WEB_ERRORS = {
  "not-allowed": "Microphone access was denied.",
  "no-speech": "No speech was heard.",
  network: "Network error – the speech service could not be reached.",
  "audio-capture": "No microphone found.",
  "language-not-supported": "The language is not supported by this browser.",
};

// Language for Web Speech: the team setting, or the browser language when it cannot be loaded.
// Returns null while the setting is loading; Web Speech does not start until it is known.
export function useSpeechLanguage() {
  const [lang, setLang] = useState(null);
  useEffect(() => {
    let cancelled = false;
    getSpeechLanguage()
      .then((body) => {
        if (cancelled) return;
        setLang(typeof body?.speechLanguage === "string" && body.speechLanguage ? body.speechLanguage : navigator.language || "en-US");
      })
      .catch(() => {
        if (!cancelled) setLang(navigator.language || "en-US");
      });
    return () => {
      cancelled = true;
    };
  }, []);
  return lang;
}

// Speech to text in the browser. onFinal is called for every finished sentence.
export function useWebSpeech(onFinal, lang) {
  const [listening, setListening] = useState(false);
  const [interim, setInterim] = useState("");
  const [error, setError] = useState(null);
  const recRef = useRef(null);
  const cb = useRef(onFinal);
  cb.current = onFinal;

  useEffect(() => () => recRef.current?.abort(), []);

  const start = useCallback(() => {
    if (!Recognition || recRef.current || !lang) return;
    setError(null);
    const rec = new Recognition();
    rec.lang = lang;
    rec.continuous = true;
    rec.interimResults = true;
    rec.onresult = (e) => {
      let fin = "";
      let tmp = "";
      for (let i = e.resultIndex; i < e.results.length; i++) {
        const r = e.results[i];
        if (r.isFinal) fin += r[0].transcript;
        else tmp += r[0].transcript;
      }
      if (fin.trim()) cb.current(fin.trim());
      setInterim(tmp);
    };
    rec.onerror = (e) => {
      if (e.error !== "aborted") setError(WEB_ERRORS[e.error] ?? `Error: ${e.error}`);
    };
    rec.onend = () => {
      setListening(false);
      setInterim("");
      recRef.current = null;
    };
    recRef.current = rec;
    rec.start();
    setListening(true);
  }, [lang]);

  const stop = useCallback(() => recRef.current?.stop(), []);

  return { supported: webSpeechSupported, loading: !lang, listening, interim, error, start, stop };
}

// ---------- whisper.cpp ----------

// Recording in the browser → whisper.cpp on the server. onText is called with the transcript.
// phase: "idle" | "recording" | "transcribing".
export function useWhisper(onText) {
  const [status, setStatus] = useState(null);
  const [phase, setPhase] = useState("idle");
  const [error, setError] = useState(null);
  const [seconds, setSeconds] = useState(0);
  const recRef = useRef(null);
  const cb = useRef(onText);
  cb.current = onText;

  useEffect(() => {
    apiFetch("/api/transcribe/status")
      .then((r) => (r.ok ? r.json() : null))
      .then(setStatus)
      .catch(() => setStatus(null));
    return () => recRef.current?.cancel();
  }, []);

  useEffect(() => {
    if (phase !== "recording") return undefined;
    const t0 = Date.now();
    const id = setInterval(() => setSeconds(Math.floor((Date.now() - t0) / 1000)), 250);
    return () => clearInterval(id);
  }, [phase]);

  const start = useCallback(async () => {
    if (recRef.current) return;
    setError(null);
    try {
      recRef.current = await startRecording();
      setSeconds(0);
      setPhase("recording");
    } catch (e) {
      setError(e.name === "NotAllowedError" ? "Microphone access was denied." : e.message);
    }
  }, []);

  const stop = useCallback(async () => {
    const rec = recRef.current;
    if (!rec) return;
    recRef.current = null;
    setPhase("transcribing");
    try {
      const wav = await rec.stop();
      const res = await apiFetch("/api/transcribe", { method: "POST", headers: { "Content-Type": "audio/wav" }, body: wav });
      const body = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(body.error ?? `Transcription failed (${res.status})`);
      if (body.text) cb.current(body.text);
    } catch (e) {
      setError(e.message);
    } finally {
      setPhase("idle");
    }
  }, []);

  return { status, ready: !!status?.available, phase, error, seconds, start, stop };
}

// ---------- Engine choice for the microphone ----------

const PREF_KEY = "aidashboard.speechEngine";

export function loadSpeechPref() {
  try {
    const v = localStorage.getItem(PREF_KEY);
    return v === "web" || v === "whisper" ? v : "auto";
  } catch {
    return "auto";
  }
}

export function saveSpeechPref(v) {
  try {
    localStorage.setItem(PREF_KEY, v);
  } catch {
    // storage may be blocked; the choice then only lasts for this page
  }
}

// Which engine the microphone uses: "auto" prefers whisper.cpp when it is ready (audio stays in your own
// infrastructure), otherwise Web Speech. Returns null when the chosen engine is unavailable.
export function pickEngine(pref, whisperReady, webSupported = webSpeechSupported) {
  if (pref === "web") return webSupported ? "web" : null;
  if (pref === "whisper") return whisperReady ? "whisper" : null;
  return whisperReady ? "whisper" : webSupported ? "web" : null;
}
