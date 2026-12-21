import { useEffect, useRef, useState } from "react";
import VoiceOverlay from "./VoiceOverlay.jsx";
import { loadSpeechPref, pickEngine, saveSpeechPref, useSpeechLanguage, useWebSpeech, useWhisper, webSpeechSupported } from "./speech.js";

const LABEL = { web: "Web Speech", whisper: "whisper.cpp" };

// Microphone with a speech-engine dropdown (same as the prompt bar in ThorDashboard). "Auto" uses whisper.cpp when the
// server has it ready, otherwise the browser's Web Speech API. Finished text is passed to onText.
// Shortcut: Cmd/Ctrl+Shift+M starts and stops.
export default function MicButton({ onText, onStart }) {
  const [pref, setPref] = useState(loadSpeechPref);
  const whisper = useWhisper(onText);
  const lang = useSpeechLanguage();
  const web = useWebSpeech(onText, lang);

  const engine = pickEngine(pref, whisper.ready);
  const active = web.listening || whisper.phase === "recording";
  const busy = whisper.phase === "transcribing";
  const error = engine === "web" ? web.error : engine === "whisper" ? whisper.error : null;

  const toggleRef = useRef(() => {});
  toggleRef.current = () => {
    if (busy) return;
    if (active) {
      if (web.listening) web.stop();
      else void whisper.stop();
    } else if (engine === "web") {
      web.start();
      onStart?.();
    } else if (engine === "whisper") {
      void whisper.start();
    }
  };

  // whisper.start() swallows microphone errors (e.g. permission denied), so only report onStart once
  // recording has actually begun.
  const onStartRef = useRef(onStart);
  onStartRef.current = onStart;
  const prevPhaseRef = useRef(whisper.phase);
  useEffect(() => {
    if (whisper.phase === "recording" && prevPhaseRef.current !== "recording") onStartRef.current?.();
    prevPhaseRef.current = whisper.phase;
  }, [whisper.phase]);

  useEffect(() => {
    const onKey = (e) => {
      if ((e.metaKey || e.ctrlKey) && e.shiftKey && e.key.toLowerCase() === "m") {
        e.preventDefault();
        toggleRef.current();
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);

  const title = engine
    ? `${active ? "Stop" : "Speak"} (${LABEL[engine]}) – ⌘⇧M`
    : pref === "whisper"
      ? `whisper.cpp is not ready${whisper.status?.problems?.length ? `: ${whisper.status.problems.join(". ")}` : ""}`
      : "This browser does not support speech recognition";

  return (
    <div className="flex min-w-0 flex-wrap items-center gap-2">
      <button
        type="button"
        data-testid="mic-button"
        onClick={() => toggleRef.current()}
        disabled={!engine || busy}
        title={title}
        aria-label={title}
        aria-pressed={active}
        className={
          "inline-flex items-center gap-1 rounded border px-2 py-1 text-sm disabled:opacity-50 " +
          (active
            ? "animate-pulse border-red-500 bg-red-500 text-white"
            : "border-slate-300 hover:bg-slate-100 dark:border-slate-600 dark:hover:bg-slate-700")
        }
      >
        {busy ? (
          "…"
        ) : active ? (
          "■"
        ) : (
          <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
            <rect x="9" y="2" width="6" height="12" rx="3" />
            <path d="M5 10a7 7 0 0 0 14 0M12 17v4M8 21h8" />
          </svg>
        )}
        {whisper.phase === "recording" && <span className="text-xs tabular-nums">{whisper.seconds}s</span>}
      </button>
      <select
        data-testid="speech-engine-select"
        value={pref}
        aria-label="Speech engine"
        title="Speech engine for the microphone"
        onChange={(e) => {
          setPref(e.target.value);
          saveSpeechPref(e.target.value);
        }}
        className="rounded border border-slate-300 bg-white px-1 py-1 text-xs dark:border-slate-600 dark:bg-slate-900"
      >
        <option value="auto">Speech: auto</option>
        <option value="whisper" disabled={!whisper.ready}>
          Speech: whisper.cpp{whisper.ready ? "" : " (not ready)"}
        </option>
        <option value="web" disabled={!webSpeechSupported}>
          Speech: Web Speech
        </option>
      </select>
      {web.interim && <span className="truncate text-xs italic text-slate-500 dark:text-slate-400">{web.interim}</span>}
      {(active || busy) && (
        <VoiceOverlay
          busy={busy}
          engineLabel={LABEL[engine]}
          seconds={whisper.phase === "recording" ? whisper.seconds : null}
          interim={web.interim}
          onStop={() => toggleRef.current()}
        />
      )}
      {error && <span className="text-xs text-red-600 dark:text-red-400">{error}</span>}
    </div>
  );
}
