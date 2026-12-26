import { useId } from "react";
import { VIEW_SECTIONS } from "./viewSettings.js";

const ICON_PROPS = {
  xmlns: "http://www.w3.org/2000/svg",
  viewBox: "0 0 24 24",
  width: 18,
  height: 18,
  fill: "none",
  stroke: "currentColor",
  strokeWidth: 2,
  strokeLinecap: "round",
  strokeLinejoin: "round",
  "aria-hidden": "true",
};

const ICONS = {
  filters: <path d="M3 4h18l-7 8v7l-4 2v-9z" />,
  agents: (
    <>
      <circle cx="9" cy="8" r="3" />
      <path d="M3 20c0-3.3 2.7-6 6-6s6 2.7 6 6" />
      <circle cx="17" cy="9" r="2.5" />
      <path d="M17 14c2.5 0 4 2 4 5" />
    </>
  ),
  backlog: (
    <>
      <path d="M4 6h16M4 12h16M4 18h16" />
    </>
  ),
  templates: (
    <>
      <path d="M14 3H6a1 1 0 0 0-1 1v16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1V8z" />
      <path d="M14 3v5h5M9 13h6M9 17h6" />
    </>
  ),
  jira: (
    <>
      <path d="M3 12V4a1 1 0 0 1 1-1h8l9 9-9 9z" />
      <circle cx="8" cy="8" r="1.5" />
    </>
  ),
  orbs: (
    <>
      <circle cx="12" cy="12" r="9" />
      <circle cx="12" cy="12" r="3" />
    </>
  ),
  usage: <path d="M5 21V11M12 21V4M19 21v-7" />,
  completed: (
    <>
      <circle cx="12" cy="12" r="9" />
      <path d="M8 12l3 3 5-6" />
    </>
  ),
  projectLinks: (
    <>
      <circle cx="12" cy="12" r="9" />
      <path d="M3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18" />
    </>
  ),
};

const BUTTON_CLASS = "rounded p-1.5 hover:bg-slate-200 dark:hover:bg-slate-700 focus:outline-none focus:ring-2 focus:ring-sky-400";

const TOOLTIP_CLASS =
  "pointer-events-none absolute left-1/2 -translate-x-1/2 top-full mt-1 z-30 hidden w-max whitespace-nowrap rounded border border-slate-300 bg-white px-2 py-1 text-xs text-slate-800 shadow group-hover:block group-focus-within:block dark:border-slate-600 dark:bg-slate-900 dark:text-slate-100";

export default function ViewSettingsBar({ visibility, onToggle, onShowAll }) {
  const baseId = useId();
  const allVisible = VIEW_SECTIONS.every(({ id }) => visibility[id]);
  return (
    <div
      data-testid="view-settings-bar"
      role="toolbar"
      aria-label="View settings"
      className="shrink-0 bg-white text-slate-900 border-b border-slate-200 dark:bg-slate-900 dark:text-white dark:border-slate-900 px-6 py-2 flex flex-wrap items-center justify-center gap-1"
    >
      {VIEW_SECTIONS.map(({ id, label }) => {
        const visible = !!visibility[id];
        const text = `${visible ? "Hide" : "Show"} ${label}`;
        return (
          <span key={id} className="group relative inline-flex">
            <button
              type="button"
              data-testid={`view-toggle-${id}`}
              aria-pressed={visible}
              aria-label={text}
              aria-describedby={`${baseId}-${id}`}
              onClick={() => onToggle(id)}
              className={`${BUTTON_CLASS} ${visible ? "text-slate-700 dark:text-slate-200" : "opacity-40 text-slate-400 dark:text-slate-500"}`}
            >
              <svg {...ICON_PROPS}>{ICONS[id]}</svg>
            </button>
            <span role="tooltip" id={`${baseId}-${id}`} data-testid={`view-tooltip-${id}`} className={TOOLTIP_CLASS}>
              {text}
            </span>
          </span>
        );
      })}
      <button
        type="button"
        data-testid="view-show-all"
        disabled={allVisible}
        onClick={onShowAll}
        className="ml-2 rounded border border-slate-300 dark:border-slate-600 px-2 py-0.5 text-xs disabled:opacity-50"
      >
        Show all
      </button>
    </div>
  );
}
