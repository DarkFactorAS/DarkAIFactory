import { useEffect, useState } from "react";
import WidgetDragHandle from "./WidgetDragHandle.jsx";
import { getProjects, PROJECTS_CHANGED_EVENT } from "./agentApi.js";

function isWebUrl(value) {
  if (typeof value !== "string" || value.trim() === "") return false;
  try {
    const { protocol } = new URL(value);
    return protocol === "http:" || protocol === "https:";
  } catch {
    return false;
  }
}

// Tiles linking to every project's website, independent of the dashboard project filter.
// Public and read-only; renders nothing while loading, on error or when no project has a URL.
export default function ProjectLinks() {
  const [projects, setProjects] = useState([]);

  useEffect(() => {
    let cancelled = false;
    let latestRequest = 0;
    const load = async () => {
      const requestId = ++latestRequest;
      try {
        const data = await getProjects();
        if (!cancelled && requestId === latestRequest) setProjects(Array.isArray(data) ? data : []);
      } catch {
        if (!cancelled && requestId === latestRequest) setProjects([]);
      }
    };
    load();
    window.addEventListener(PROJECTS_CHANGED_EVENT, load);
    return () => {
      cancelled = true;
      window.removeEventListener(PROJECTS_CHANGED_EVENT, load);
    };
  }, []);

  const links = projects
    .filter((p) => p && typeof p.projectKey === "string" && isWebUrl(p.websiteUrl))
    .sort((a, b) => a.projectKey.localeCompare(b.projectKey));
  if (links.length === 0) return null;

  return (
    <section data-testid="project-links" className="rounded-lg bg-white dark:bg-slate-800 p-4 shadow">
      <div className="mb-3 flex items-center gap-1">
        <WidgetDragHandle />
        <h2 className="text-lg font-semibold">Project websites</h2>
      </div>
      <div className="flex flex-wrap gap-2">
        {links.map((p) => (
          <a
            key={p.projectKey}
            href={p.websiteUrl}
            target="_blank"
            rel="noopener noreferrer"
            title={p.websiteUrl}
            data-testid={`project-link-${p.projectKey}`}
            className="rounded border border-slate-300 dark:border-slate-600 px-3 py-1 text-sm text-slate-700 dark:text-slate-200 hover:bg-slate-100 dark:hover:bg-slate-700"
          >
            {p.projectKey}
          </a>
        ))}
      </div>
    </section>
  );
}
