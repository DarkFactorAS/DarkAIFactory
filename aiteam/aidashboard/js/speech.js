import { useCallback, useEffect, useRef, useState } from "react";
import { getSpeechLanguage } from "./agentApi.js";

// Speech to text for the microphone in the New task bar (ported from ThorDashboard, web/src/speech.ts):
// the browser's Web Speech API only; the language comes from the Dashboard.SpeechLanguage setting.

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
