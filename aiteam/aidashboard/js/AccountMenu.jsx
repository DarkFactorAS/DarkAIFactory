import { useEffect, useRef, useState } from "react";
import { useAuth } from "./auth.jsx";
import { useShutdown } from "./systemShutdown.jsx";

const BUTTON_CLASS =
  "flex items-center gap-3 rounded px-2 py-2 text-left focus:outline-none focus:ring-2 focus:ring-sky-400 text-slate-700 hover:bg-slate-200 dark:text-slate-200 dark:hover:bg-slate-800";

const MENU_GAP = 8;
// The agent host does not yet consume a resumed pause, so the Resume control stays hidden until it does.
const RESUME_SUPPORTED = false;

// Width of the `w-56` (14rem) popover in pixels.
function menuWidth() {
  const rootFontSize = parseFloat(window.getComputedStyle?.(document.documentElement).fontSize) || 16;
  return 14 * rootFontSize;
}

// Open to the right of the button when it fits (side menu); otherwise drop below it,
// right-aligned to the button and clamped to the viewport (e.g. narrow viewports).
function menuPosition(rect) {
  const width = menuWidth();
  const viewportWidth = window.innerWidth || document.documentElement.clientWidth || 0;
  if (rect.right + MENU_GAP + width <= viewportWidth - MENU_GAP) {
    return { left: rect.right + MENU_GAP, top: rect.top };
  }
  const maxLeft = Math.max(MENU_GAP, viewportWidth - width - MENU_GAP);
  const left = Math.min(Math.max(rect.right - width, MENU_GAP), maxLeft);
  return { left, top: rect.bottom + MENU_GAP };
}

// SideMenu (the only app caller) always passes `expanded`, so the button stretches to full width.
// When rendered standalone without `expanded` (e.g. in tests), the button keeps its intrinsic width.
export default function AccountMenu({ expanded }) {
  const buttonClass = expanded === undefined ? BUTTON_CLASS : `${BUTTON_CLASS} w-full`;
  const { username, canEdit, logout, openLogin } = useAuth();
  const [open, setOpen] = useState(false);
  const [pos, setPos] = useState({ left: 0, top: 0 });
  const wrapperRef = useRef(null);
  const buttonRef = useRef(null);
  const { paused, requestShutdown, resume } = useShutdown();
  const [confirmOpen, setConfirmOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [shutdownError, setShutdownError] = useState("");
  const [resumeError, setResumeError] = useState("");
  const dialogRef = useRef(null);
  const busyRef = useRef(busy);
  busyRef.current = busy;

  const confirmShutdown = async () => {
    setBusy(true);
    setShutdownError("");
    try {
      await requestShutdown();
      setConfirmOpen(false);
    } catch (e) {
      setShutdownError(e?.message || "Unable to pause the agents.");
    } finally {
      setBusy(false);
    }
  };

  const doResume = async () => {
    setBusy(true);
    setResumeError("");
    try {
      await resume();
    } catch (e) {
      setResumeError(e?.message || "Unable to resume the agents.");
    } finally {
      setBusy(false);
    }
  };

  const toggle = () => {
    if (!open) {
      const rect = buttonRef.current?.getBoundingClientRect();
      if (rect) setPos(menuPosition(rect));
    }
    setOpen((v) => !v);
  };

  useEffect(() => {
    if (!open) return undefined;
    const onKeyDown = (e) => {
      if (e.key === "Escape") {
        setOpen(false);
        buttonRef.current?.focus();
      }
    };
    const onPointerDown = (e) => {
      if (wrapperRef.current && !wrapperRef.current.contains(e.target)) setOpen(false);
    };
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("mousedown", onPointerDown);
    const onClose = () => setOpen(false);
    window.addEventListener("resize", onClose);
    window.addEventListener("scroll", onClose, true);
    return () => {
      window.removeEventListener("resize", onClose);
      window.removeEventListener("scroll", onClose, true);
      document.removeEventListener("keydown", onKeyDown);
      document.removeEventListener("mousedown", onPointerDown);
    };
  }, [open]);

  // Modal focus handling for the shutdown confirmation: move focus into the dialog, contain Tab,
  // close on Escape (unless a request is in flight) and restore focus to the account button,
  // since the shutdown button that opened it is unmounted with the menu.
  useEffect(() => {
    if (!confirmOpen) return undefined;
    const dialog = dialogRef.current;
    dialog?.focus();
    const focusable = () => Array.from(dialog?.querySelectorAll(
      'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])') ?? []);
    const onKey = (e) => {
      if (e.key === "Escape") {
        if (!busyRef.current) setConfirmOpen(false);
        return;
      }
      if (e.key !== "Tab" || !dialog) return;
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
      buttonRef.current?.focus();
    };
  }, [confirmOpen]);

  if (!canEdit) {
    return (
      <button type="button" aria-label="Log in" data-testid="account-button" onClick={() => openLogin()} title="Log in" className={buttonClass}>
        <svg viewBox="0 0 24 24" className="h-6 w-6" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
          <path strokeLinecap="round" strokeLinejoin="round" d="M11 16l-4-4m0 0l4-4m-4 4h14m-5 4v1a3 3 0 01-3 3H6a3 3 0 01-3-3V7a3 3 0 013-3h7a3 3 0 013 3v1" transform="matrix(-1 0 0 1 24 0)" />
        </svg>
        {expanded && <span className="hidden lg:inline">Log in</span>}
      </button>
    );
  }

  return (
    <div ref={wrapperRef}>
      <button
        ref={buttonRef}
        type="button"
        aria-label="Account"
        title="Account"
        aria-expanded={open}
        data-testid="account-button"
        onClick={toggle}
        className={buttonClass}
      >
        <svg viewBox="0 0 24 24" className="h-6 w-6" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
          <path strokeLinecap="round" strokeLinejoin="round" d="M16 7a4 4 0 11-8 0 4 4 0 018 0zM12 14a7 7 0 00-7 7h14a7 7 0 00-7-7z" />
        </svg>
        {expanded && <span className="hidden lg:inline">{username || "Account"}</span>}
      </button>
      {open && (
        <div
          data-testid="account-menu"
          style={{ left: pos.left, top: pos.top }}
          className="fixed z-50 w-56 rounded border border-slate-200 bg-white p-3 text-sm text-slate-900 shadow-lg dark:border-slate-600 dark:bg-slate-800 dark:text-white"
        >
          <span data-testid="signed-in-user" className="block">
            {username ? (
              <>
                Signed in as <span className="font-semibold">{username}</span>
              </>
            ) : (
              "Signed in"
            )}
          </span>
          <button
            type="button"
            data-testid="shutdown-button"
            aria-label="Pause agents"
            disabled={paused}
            title={paused ? "Agents are paused" : undefined}
            onClick={() => {
              setOpen(false);
              setShutdownError("");
              setResumeError("");
              setConfirmOpen(true);
            }}
            className="mt-3 flex w-full items-center gap-2 rounded bg-slate-200 px-3 py-1 text-slate-900 hover:bg-slate-300 disabled:cursor-not-allowed disabled:opacity-50 dark:bg-slate-700 dark:text-white dark:hover:bg-slate-600 focus:outline-none focus:ring-2 focus:ring-sky-400"
          >
            <svg viewBox="0 0 24 24" className="h-4 w-4" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
              <path strokeLinecap="round" strokeLinejoin="round" d="M12 3v9M6.3 6.3a8 8 0 1011.4 0" />
            </svg>
            Pause agents
          </button>
          {RESUME_SUPPORTED && paused && (
            <button
              type="button"
              data-testid="resume-button"
              aria-label="Resume agents"
              disabled={busy}
              onClick={doResume}
              className="mt-3 flex w-full items-center gap-2 rounded bg-slate-200 px-3 py-1 text-slate-900 hover:bg-slate-300 disabled:cursor-not-allowed disabled:opacity-50 dark:bg-slate-700 dark:text-white dark:hover:bg-slate-600 focus:outline-none focus:ring-2 focus:ring-sky-400"
            >
              Resume
            </button>
          )}
          {resumeError && (
            <p role="alert" className="mt-3 text-red-600 dark:text-red-400">
              {resumeError}
            </p>
          )}
          <button
            type="button"
            onClick={() => {
              setOpen(false);
              logout();
            }}
            className="mt-3 w-full rounded bg-slate-200 px-3 py-1 text-slate-900 hover:bg-slate-300 dark:bg-slate-700 dark:text-white dark:hover:bg-slate-600 focus:outline-none focus:ring-2 focus:ring-sky-400"
          >
            Log out
          </button>
        </div>
      )}
      {confirmOpen && (
        <div className="fixed inset-0 z-[70] flex items-center justify-center bg-black/50 p-4">
          <div
            ref={dialogRef}
            tabIndex={-1}
            role="dialog"
            aria-modal="true"
            aria-label="Pause agents"
            data-testid="shutdown-confirm"
            className="w-full max-w-md rounded border border-slate-200 bg-white p-4 text-sm focus:outline-none text-slate-900 shadow-lg dark:border-slate-600 dark:bg-slate-800 dark:text-white"
          >
            <p>
              Do you want to pause the agents? They stop picking up new work and finish their current work.
            </p>
            {shutdownError && (
              <p role="alert" className="mt-3 text-red-600 dark:text-red-400">
                {shutdownError}
              </p>
            )}
            <div className="mt-4 flex justify-end gap-2">
              <button
                type="button"
                disabled={busy}
                onClick={() => setConfirmOpen(false)}
                className="rounded bg-slate-200 px-3 py-1 text-slate-900 hover:bg-slate-300 disabled:opacity-50 dark:bg-slate-700 dark:text-white dark:hover:bg-slate-600 focus:outline-none focus:ring-2 focus:ring-sky-400"
              >
                Cancel
              </button>
              <button
                type="button"
                disabled={busy}
                onClick={confirmShutdown}
                className="rounded bg-red-600 px-3 py-1 text-white hover:bg-red-700 disabled:opacity-50 focus:outline-none focus:ring-2 focus:ring-sky-400"
              >
                Yes, pause
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
