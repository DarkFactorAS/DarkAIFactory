import { useState } from "react";
import { useAuth } from "./auth.jsx";
import { visibleMenuItems } from "./navPages.js";

export const SIDE_MENU_STORAGE_KEY = "aidashboard.sideMenuExpanded";

function readStoredExpanded() {
  try {
    return window.localStorage.getItem(SIDE_MENU_STORAGE_KEY) === "true";
  } catch {
    return false;
  }
}

function Svg({ children }) {
  return (
    <svg viewBox="0 0 24 24" className="h-6 w-6 shrink-0" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
      {children}
    </svg>
  );
}

function CogIcon() {
  return (
    <Svg>
      <path strokeLinecap="round" strokeLinejoin="round" d="M10.325 4.317c.426-1.756 2.924-1.756 3.35 0a1.724 1.724 0 002.573 1.066c1.543-.94 3.31.826 2.37 2.37a1.724 1.724 0 001.065 2.572c1.756.426 1.756 2.924 0 3.35a1.724 1.724 0 00-1.066 2.573c.94 1.543-.826 3.31-2.37 2.37a1.724 1.724 0 00-2.572 1.065c-.426 1.756-2.924 1.756-3.35 0a1.724 1.724 0 00-2.573-1.066c-1.543.94-3.31-.826-2.37-2.37a1.724 1.724 0 00-1.065-2.572c-1.756-.426-1.756-2.924 0-3.35a1.724 1.724 0 001.066-2.573c-.94-1.543.826-3.31 2.37-2.37.996.608 2.296.07 2.572-1.065z" />
      <path strokeLinecap="round" strokeLinejoin="round" d="M15 12a3 3 0 11-6 0 3 3 0 016 0z" />
    </Svg>
  );
}

function AgentsIcon() {
  return (
    <Svg>
      <rect x="5" y="8" width="14" height="11" rx="2" strokeLinejoin="round" />
      <path strokeLinecap="round" strokeLinejoin="round" d="M12 8V4m-2 0h4M2 13v2m20-2v2M9 13v1m6-1v1m-5 3h4" />
    </Svg>
  );
}

function ChartIcon() {
  return (
    <Svg>
      <path strokeLinecap="round" strokeLinejoin="round" d="M4 20V10m6 10V4m6 16v-7m4 7H2" />
    </Svg>
  );
}

function RulesIcon() {
  return (
    <Svg>
      <path strokeLinecap="round" strokeLinejoin="round" d="M9 5h10M9 12h10M9 19h10M4.5 5h.01M4.5 12h.01M4.5 19h.01" />
    </Svg>
  );
}

function LlmModelsIcon() {
  return (
    <Svg>
      <path strokeLinecap="round" strokeLinejoin="round" d="M9 3v2m6-2v2M9 19v2m6-2v2M3 9h2m-2 6h2m14-6h2m-2 6h2M7 5h10a2 2 0 012 2v10a2 2 0 01-2 2H7a2 2 0 01-2-2V7a2 2 0 012-2zm3 5h4v4h-4z" />
    </Svg>
  );
}

function FlowIcon() {
  return (
    <Svg>
      <path strokeLinecap="round" strokeLinejoin="round" d="M4 6h5v4H4zM15 14h5v4h-5zM9 8h4a2 2 0 012 2v4" />
    </Svg>
  );
}

export const MENU_ITEMS = [
  { id: "agents", label: "Agents", icon: AgentsIcon },
  { id: "llmmodels", label: "LLM Models", icon: LlmModelsIcon },
  { id: "rules", label: "Rules", icon: RulesIcon },
  { id: "flow", label: "Flow", icon: FlowIcon },
  { id: "analytics", label: "Analytics", icon: ChartIcon },
  { id: "config", label: "Config", icon: CogIcon },
];

// Left navigation. Expanded shows icon + text, collapsed shows icons only. Below the lg
// breakpoint it is always collapsed so it does not squeeze the dashboard grid.
export default function SideMenu({ activePage, onSelect, navRef }) {
  const [expanded, setExpanded] = useState(readStoredExpanded);
  const { canEdit } = useAuth();

  const toggle = () => {
    const next = !expanded;
    setExpanded(next);
    try {
      window.localStorage.setItem(SIDE_MENU_STORAGE_KEY, String(next));
    } catch {
      // Storage may be blocked; the choice then only lasts for this page view.
    }
  };

  const itemClass = (active) =>
    `flex w-full items-center gap-3 rounded px-2 py-2 text-left focus:outline-none focus:ring-2 focus:ring-sky-400 ${
      active
        ? "bg-sky-100 text-sky-800 dark:bg-slate-700 dark:text-sky-300"
        : "text-slate-700 hover:bg-slate-200 dark:text-slate-200 dark:hover:bg-slate-800"
    }`;
  const labelClass = expanded ? "hidden lg:inline" : "hidden";

  return (
    <nav
      ref={navRef}
      aria-label="Main menu"
      data-expanded={expanded}
      className={`w-14 shrink-0 overflow-y-auto border-r border-slate-200 bg-white p-2 transition-all duration-200 dark:border-slate-800 dark:bg-slate-900 ${
        expanded ? "lg:w-56" : ""
      }`}
    >
      <button
        type="button"
        aria-expanded={expanded}
        aria-label={expanded ? "Collapse menu" : "Expand menu"}
        title={expanded ? "Collapse menu" : "Expand menu"}
        onClick={toggle}
        className={`${itemClass(false).replace("flex ", "")} mb-2 hidden lg:flex`}
      >
        <svg viewBox="0 0 24 24" className="h-6 w-6 shrink-0" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
          <path strokeLinecap="round" strokeLinejoin="round" d="M4 6h16M4 12h16M4 18h16" />
        </svg>
      </button>
      <ul className="space-y-1">
        {visibleMenuItems(MENU_ITEMS, canEdit).map(({ id, label, icon: Icon }) => {
          const active = activePage === id;
          return (
            <li key={id}>
              <button
                type="button"
                title={label}
                aria-label={label}
                aria-current={active ? "page" : undefined}
                onClick={() => onSelect(active ? null : id)}
                className={itemClass(active)}
              >
                <Icon />
                <span className={labelClass}>{label}</span>
              </button>
            </li>
          );
        })}
      </ul>
    </nav>
  );
}
