import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from "react";

/**
 * Lightweight toast mechanism. ToastProvider is mounted at the app root so a
 * toast outlives dialogs (e.g. TaskDetail) that trigger it and then unmount.
 * Only one toast is shown at a time; show() replaces it and restarts the timer.
 */
export const TOAST_DURATION_MS = 4000;

const ToastContext = createContext(() => {});

export function ToastProvider({ children }) {
  const [message, setMessage] = useState(null);
  const timer = useRef(null);

  const show = useCallback((msg) => {
    if (timer.current) clearTimeout(timer.current);
    setMessage(msg);
    timer.current = setTimeout(() => {
      timer.current = null;
      setMessage(null);
    }, TOAST_DURATION_MS);
  }, []);

  useEffect(() => () => {
    if (timer.current) clearTimeout(timer.current);
  }, []);

  const value = useMemo(() => show, [show]);

  return (
    <ToastContext.Provider value={value}>
      {children}
      {message != null && (
        <div
          role="status"
          aria-live="polite"
          data-testid="toast"
          className="fixed bottom-4 left-1/2 -translate-x-1/2 z-[60] rounded bg-slate-900 px-4 py-2 text-sm text-white shadow-lg dark:bg-sky-700"
        >
          {message}
        </div>
      )}
    </ToastContext.Provider>
  );
}

export function useToast() {
  return useContext(ToastContext);
}
