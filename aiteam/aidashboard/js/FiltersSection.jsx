import { useState } from "react";
import ProjectSelector from "./ProjectSelector.jsx";
import { CARD_DETAIL_LEVELS } from "./cardDetailLevel.js";
import { readStoredFiltersCollapsed, storeFiltersCollapsed } from "./filtersCollapsed.js";

export default function FiltersSection({ sortMode, setSortMode, detailLevel, setDetailLevel }) {
  const [collapsed, setCollapsed] = useState(readStoredFiltersCollapsed);
  const toggleCollapsed = () => {
    const next = !collapsed;
    setCollapsed(next);
    storeFiltersCollapsed(next);
  };
  const selectClass = "rounded border border-slate-300 bg-white px-2 py-1 text-sm dark:border-slate-600 dark:bg-slate-900";
  return (
    <section data-testid="filters-section" className="rounded-lg bg-white p-4 shadow dark:bg-slate-800">
      <h2 className={`text-lg font-semibold ${collapsed ? "" : "mb-3"}`}>
        <button
          type="button"
          onClick={toggleCollapsed}
          aria-expanded={!collapsed}
          aria-controls="filters-body"
          aria-label={collapsed ? "Expand filters" : "Collapse filters"}
          data-testid="filters-toggle"
          className="flex items-center gap-1 rounded p-1 text-lg font-semibold text-slate-600 hover:bg-slate-200 dark:text-slate-300 dark:hover:bg-slate-700"
        >
          <svg
            viewBox="0 0 20 20"
            width="16"
            height="16"
            fill="none"
            stroke="currentColor"
            strokeWidth="2"
            aria-hidden="true"
            className={`transition-transform ${collapsed ? "" : "rotate-180"}`}
          >
            <path d="M5 8l5 5 5-5" strokeLinecap="round" strokeLinejoin="round" />
          </svg>
          <span className="text-slate-900 dark:text-slate-100">Filters</span>
        </button>
      </h2>
      <div id="filters-body" data-testid="filters-body" hidden={collapsed}>
        <ProjectSelector />
        <div className="mt-3 flex flex-wrap gap-4 text-sm">
          <label className="flex items-center gap-2">
            Sort
            <select id="ai-task-sort" data-testid="ai-task-sort" value={sortMode} onChange={(e) => setSortMode(e.target.value)} className={selectClass}>
              <option value="id">ID</option>
              <option value="status">Status</option>
            </select>
          </label>
          <label className="flex items-center gap-2">
            Detail
            <select id="ai-card-detail-level" data-testid="ai-card-detail-level" value={detailLevel} onChange={(e) => setDetailLevel(e.target.value)} className={selectClass}>
              {CARD_DETAIL_LEVELS.map((level) => (
                <option key={level} value={level}>
                  {level.charAt(0).toUpperCase() + level.slice(1)}
                </option>
              ))}
            </select>
          </label>
        </div>
      </div>
    </section>
  );
}
