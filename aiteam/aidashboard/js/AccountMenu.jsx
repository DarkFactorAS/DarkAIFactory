import { useEffect, useRef, useState } from "react";
import { useAuth } from "./auth.jsx";

const BUTTON_CLASS =
  "flex items-center gap-3 rounded px-2 py-2 text-left focus:outline-none focus:ring-2 focus:ring-sky-400 text-slate-700 hover:bg-slate-200 dark:text-slate-200 dark:hover:bg-slate-800";

const MENU_GAP = 8;

// Width of the `w-56` (14rem) popover in pixels.
function menuWidth() {
  const rootFontSize = parseFloat(window.getComputedStyle?.(document.documentElement).fontSize) || 16;
  return 14 * rootFontSize;
}

// Open to the right of the button when it fits (side menu); otherwise drop below it,
// right-aligned to the button and clamped to the viewport (header's right-aligned controls).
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

// The side menu always passes `expanded`; the header renders <AccountMenu /> without it.
// Only stretch the button in the side-menu layout so it keeps its intrinsic width in the header row.
export default function AccountMenu({ expanded }) {
  const buttonClass = expanded === undefined ? BUTTON_CLASS : `${BUTTON_CLASS} w-full`;
  const { username, canEdit, logout, openLogin } = useAuth();
  const [open, setOpen] = useState(false);
  const [pos, setPos] = useState({ left: 0, top: 0 });
  const wrapperRef = useRef(null);
  const buttonRef = useRef(null);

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
