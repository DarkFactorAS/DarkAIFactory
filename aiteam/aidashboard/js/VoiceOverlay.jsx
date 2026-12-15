import { useEffect, useRef } from "react";
import { createPortal } from "react-dom";

// Centred overlay shown while speech is being recorded. Space (or Esc) stops the session; the pulse is CSS only.
export default function VoiceOverlay({ busy, engineLabel, seconds, interim, onStop }) {
  const cardRef = useRef(null);
  const stopRef = useRef(onStop);
  stopRef.current = onStop;

  // Move focus off the mic button so a Space keyup cannot click it again, keep Tab inside the
  // dialog while it is open and restore focus to the opener when it closes.
  useEffect(() => {
    const dialog = cardRef.current;
    const previouslyFocused = document.activeElement;
    dialog?.focus();
    const focusable = () => Array.from(dialog?.querySelectorAll(
      'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])') ?? []);
    const onKey = (e) => {
      if (e.key !== "Tab" || !dialog) return;
      // Contain the tab sequence inside the dialog.
      const items = focusable();
      if (items.length === 0) { e.preventDefault(); dialog.focus(); return; }
      const first = items[0];
      const last = items[items.length - 1];
      const active = document.activeElement;
      if (!dialog.contains(active) || active === dialog) {
        e.preventDefault();
        (e.shiftKey ? last : first).focus();
      } else if (e.shiftKey && active === first) {
        e.preventDefault();
        last.focus();
      } else if (!e.shiftKey && active === last) {
        e.preventDefault();
        first.focus();
      }
    };
    window.addEventListener("keydown", onKey);
    return () => {
      window.removeEventListener("keydown", onKey);
      if (!(previouslyFocused instanceof HTMLElement) || !previouslyFocused.isConnected) return;
      // Swallow a pending Space keyup so restoring focus to the mic button cannot re-trigger it.
      // A fresh (non-repeat) keydown means no stop keyup is pending, so stop swallowing.
      const release = () => {
        window.removeEventListener("keyup", swallowSpace, true);
        window.removeEventListener("keydown", onFreshKey, true);
      };
      const swallowSpace = (e) => {
        if (e.code === "Space" || e.key === " ") e.preventDefault();
        release();
      };
      const onFreshKey = (e) => { if (!e.repeat) release(); };
      window.addEventListener("keyup", swallowSpace, true);
      window.addEventListener("keydown", onFreshKey, true);
      previouslyFocused.focus();
    };
  }, []);

  useEffect(() => {
    if (busy) return undefined;
    const handler = (e) => {
      if (e.code === "Space" || e.key === " " || e.key === "Escape") {
        e.preventDefault();
        e.stopPropagation();
        if (e.repeat) return;
        stopRef.current();
      }
    };
    window.addEventListener("keydown", handler, true);
    return () => window.removeEventListener("keydown", handler, true);
  }, [busy]);

  return createPortal(
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/60">
      <div
        ref={cardRef}
        role="dialog"
        aria-modal="true"
        aria-label={busy ? "Transcribing" : "Listening"}
        data-testid="voice-overlay"
        tabIndex={-1}
        className="flex min-w-64 max-w-md flex-col items-center gap-3 rounded-lg bg-white p-6 text-center shadow-xl outline-none dark:bg-slate-800 dark:text-slate-100"
      >
        {busy ? (
          <div className="text-lg font-medium">Transcribing…</div>
        ) : (
          <>
            <div data-testid="voice-pulse" className="relative flex h-24 w-24 items-center justify-center">
              <span className="absolute inline-flex h-full w-full animate-ping rounded-full bg-red-500/40" />
              <span className="absolute inline-flex h-4/5 w-4/5 animate-ping rounded-full bg-red-500/40" />
              <span className="relative flex h-16 w-16 items-center justify-center rounded-full bg-red-500 text-white">
                <svg viewBox="0 0 24 24" width="32" height="32" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
                  <rect x="9" y="2" width="6" height="12" rx="3" />
                  <path d="M5 10a7 7 0 0 0 14 0M12 17v4M8 21h8" />
                </svg>
              </span>
            </div>
            <div className="text-lg font-medium">Listening…</div>
            <div className="text-xs text-slate-500 dark:text-slate-400">{engineLabel}</div>
            {typeof seconds === "number" && <div className="text-sm tabular-nums">{seconds}s</div>}
            {interim ? <div className="text-sm italic text-slate-600 dark:text-slate-300">{interim}</div> : null}
            <div className="text-xs text-slate-500 dark:text-slate-400">Press Space to stop</div>
            <button
              type="button"
              data-testid="voice-overlay-stop"
              onClick={() => stopRef.current()}
              className="rounded border border-red-500 bg-red-500 px-4 py-1 text-sm text-white hover:bg-red-600"
            >
              Stop
            </button>
          </>
        )}
      </div>
    </div>,
    document.body,
  );
}
