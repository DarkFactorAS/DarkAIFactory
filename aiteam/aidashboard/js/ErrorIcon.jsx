import { useId } from "react";
import { useAuth } from "./auth.jsx";

// Red warning icon with a tooltip on hover and keyboard focus. `lines` are rendered as plain text (never HTML).
export default function ErrorIcon({ lines = [], label = "Error", className = "" }) {
  const tooltipId = useId();
  const { canEdit } = useAuth();
  // Error details may contain sensitive data: only logged-in users see them (DFAI-359).
  const text = canEdit ? lines.filter(Boolean) : ["Error (log in to see details)"];
  const ariaLabel = canEdit ? [label, ...text].join(". ") : text[0];
  return (
    <span className={"group relative inline-flex align-middle " + className}>
      <span
        role="img"
        tabIndex={0}
        data-testid="error-icon"
        aria-label={ariaLabel}
        aria-describedby={tooltipId}
        className="inline-flex rounded text-red-600 dark:text-red-400 focus:outline-none focus-visible:ring-2 focus-visible:ring-red-400"
      >
        <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
          <path d="M10.29 3.86 1.82 18a2 2 0 0 0 1.71 3h16.94a2 2 0 0 0 1.71-3L13.71 3.86a2 2 0 0 0-3.42 0z" />
          <line x1="12" y1="9" x2="12" y2="13" />
          <line x1="12" y1="17" x2="12.01" y2="17" />
        </svg>
      </span>
      <span
        id={tooltipId}
        role="tooltip"
        data-testid="error-icon-tooltip"
        className="pointer-events-none absolute right-0 top-full z-20 mt-1 hidden w-max max-w-64 whitespace-normal break-words rounded border border-red-300 bg-white px-2 py-1 text-left text-xs font-normal normal-case tracking-normal text-slate-800 shadow group-focus-within:block group-hover:block dark:border-red-700 dark:bg-slate-900 dark:text-slate-100"
      >
        {text.map((line, i) => (
          <span key={i} className="block">
            {line}
          </span>
        ))}
      </span>
    </span>
  );
}
