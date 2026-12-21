import { useEffect, useRef } from "react";
import VoiceOverlay from "./VoiceOverlay.jsx";
import { useSpeechLanguage, useWebSpeech, webSpeechSupported } from "./speech.js";

// Microphone using the browser's Web Speech API. Finished text is passed to onText.
// Shortcut: Cmd/Ctrl+Shift+M starts and stops.
export default function MicButton({ onText, onStart }) {
  const lang = useSpeechLanguage();
  const web = useWebSpeech(onText, lang);
  const active = web.listening;

  const toggleRef = useRef(() => {});
  toggleRef.current = () => {
    if (active) {
      web.stop();
    } else if (webSpeechSupported && lang) {
      web.start();
      onStart?.();
    }
  };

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

  const loading = webSpeechSupported && !lang;
  const title = !webSpeechSupported
    ? "This browser does not support speech recognition"
    : loading
      ? "Loading speech settings…"
      : `${active ? "Stop" : "Speak"} – ⌘⇧M`;

  return (
    <div className="flex min-w-0 flex-wrap items-center gap-2">
      <button
        type="button"
        data-testid="mic-button"
        onClick={() => toggleRef.current()}
        disabled={!webSpeechSupported || (!active && !lang)}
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
        {active ? (
          "■"
        ) : (
          <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
            <rect x="9" y="2" width="6" height="12" rx="3" />
            <path d="M5 10a7 7 0 0 0 14 0M12 17v4M8 21h8" />
          </svg>
        )}
      </button>
      {web.interim && <span className="truncate text-xs italic text-slate-500 dark:text-slate-400">{web.interim}</span>}
      {active && <VoiceOverlay engineLabel="Web Speech" interim={web.interim} onStop={() => toggleRef.current()} />}
      {web.error && <span className="text-xs text-red-600 dark:text-red-400">{web.error}</span>}
    </div>
  );
}
