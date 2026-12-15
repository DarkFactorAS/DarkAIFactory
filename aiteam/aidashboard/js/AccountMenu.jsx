import { useEffect, useRef, useState } from "react";
import { useAuth } from "./auth.jsx";

const BUTTON_CLASS =
  "rounded p-2 text-slate-700 hover:bg-slate-200 dark:text-white dark:hover:bg-slate-700 focus:outline-none focus:ring-2 focus:ring-sky-400";

export default function AccountMenu() {
  const { username, canEdit, logout, openLogin } = useAuth();
  const [open, setOpen] = useState(false);
  const wrapperRef = useRef(null);
  const buttonRef = useRef(null);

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
    return () => {
      document.removeEventListener("keydown", onKeyDown);
      document.removeEventListener("mousedown", onPointerDown);
    };
  }, [open]);

  if (!canEdit) {
    return (
      <button type="button" aria-label="Log in" data-testid="account-button" onClick={() => openLogin()} className={BUTTON_CLASS}>
        <svg viewBox="0 0 24 24" className="h-6 w-6" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
          <path strokeLinecap="round" strokeLinejoin="round" d="M11 16l-4-4m0 0l4-4m-4 4h14m-5 4v1a3 3 0 01-3 3H6a3 3 0 01-3-3V7a3 3 0 013-3h7a3 3 0 013 3v1" transform="matrix(-1 0 0 1 24 0)" />
        </svg>
      </button>
    );
  }

  return (
    <div ref={wrapperRef} className="relative">
      <button
        ref={buttonRef}
        type="button"
        aria-label="Account"
        aria-haspopup="true"
        aria-expanded={open}
        data-testid="account-button"
        onClick={() => setOpen((v) => !v)}
        className={BUTTON_CLASS}
      >
        <svg viewBox="0 0 24 24" className="h-6 w-6" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
          <path strokeLinecap="round" strokeLinejoin="round" d="M16 7a4 4 0 11-8 0 4 4 0 018 0zM12 14a7 7 0 00-7 7h14a7 7 0 00-7-7z" />
        </svg>
      </button>
      {open && (
        <div
          data-testid="account-menu"
          className="absolute right-0 top-full z-50 mt-2 w-56 rounded border border-slate-200 bg-white p-3 text-sm text-slate-900 shadow-lg dark:border-slate-600 dark:bg-slate-800 dark:text-white"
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
    </div>
  );
}
