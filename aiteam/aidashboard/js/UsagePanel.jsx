import { useEffect, useState } from "react";
import useApiData from "./useApiData.js";

// Quota meters for Claude (5-hour and weekly window) and Copilot (monthly premium requests), from /api/usage.
// Same logic as the "Forbruk" tile in ThorDashboard: "measured" comes from the provider itself, "estimate" adds the
// usage since the last measurement (or tokens against a calibrated budget), "none" shows only the raw usage.

const USAGE_POLL_MS = 60000;
const WINDOW_LABEL = { five_hour: "5 hours", weekly: "Week", monthly: "Month" };
const PROVIDER_TEXT = { Claude: "text-emerald-600 dark:text-emerald-300", Copilot: "text-indigo-600 dark:text-indigo-300" };

const compact = (n) => Number(n ?? 0).toLocaleString("en", { notation: "compact", maximumFractionDigits: 1 });

function useNow(intervalMs) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), intervalMs);
    return () => clearInterval(timer);
  }, [intervalMs]);
  return now;
}

export function until(ms, now) {
  const min = Math.max(0, Math.round((ms - now) / 60000));
  if (min < 60) return `${min} min`;
  const h = Math.floor(min / 60);
  if (h < 24) return `${h} h ${min % 60} min`;
  return `${Math.floor(h / 24)} d ${h % 24} h`;
}

export function ago(ms, now) {
  const min = Math.max(0, Math.round((now - ms) / 60000));
  if (min < 1) return "just now";
  if (min < 60) return `${min} min ago`;
  const h = Math.floor(min / 60);
  return h < 24 ? `${h} h ago` : `${Math.floor(h / 24)} d ago`;
}

function resetText(m, now) {
  if (!m.resetsAt) return null;
  const at = Date.parse(m.resetsAt);
  const d = new Date(at);
  const sameDay = d.toDateString() === new Date(now).toDateString();
  const when = sameDay
    ? d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })
    : d.toLocaleString([], { weekday: "short", day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" });
  return `${m.resetKnown ? "resets" : "resets approx."} ${when} (in ${until(at, now)})`;
}

export function meterLevel(percent) {
  if (percent == null) return "none";
  return percent >= 90 ? "danger" : percent >= 70 ? "warn" : "ok";
}

const BAR_CLASS = { ok: "bg-emerald-500", warn: "bg-amber-500", danger: "bg-red-500", none: "bg-slate-400" };

function MeterRow({ m, now }) {
  const p = m.percent;
  const label = WINDOW_LABEL[m.window] ?? m.window;
  const value = p == null ? "–" : `${m.basis === "estimate" ? "~" : ""}${Math.round(p)} %`;
  const calls = m.tokens?.calls ?? 0;
  const usage = m.used != null && m.entitlement != null
    ? `${m.used} / ${m.entitlement} premium requests`
    : m.tokens?.weighted > 0
      ? `${compact(m.tokens.weighted)} weighted tokens · ${calls} runs`
      : `${calls} runs`;
  const title = [
    m.basis === "measured" && m.measuredAt && `Measured ${ago(Date.parse(m.measuredAt), now)}`,
    m.basis === "estimate" && "Estimate: last measurement + usage since, calibrated against earlier measurements",
    m.basis === "none" && "No measurement yet – showing usage from agent runs",
    usage,
  ]
    .filter(Boolean)
    .join("\n");

  return (
    <div title={title} data-testid={`usage-meter-${m.window}`} className="space-y-1">
      <div className="flex items-center justify-between text-sm">
        <span>{label}</span>
        <span className="flex items-center gap-1 font-semibold tabular-nums">
          {value}
          {m.basis !== "none" && (
            <span
              className={
                "rounded px-1.5 py-0.5 text-[10px] font-semibold uppercase " +
                (m.basis === "measured"
                  ? "bg-emerald-100 text-emerald-800 dark:bg-emerald-900/50 dark:text-emerald-200"
                  : "bg-slate-200 text-slate-700 dark:bg-slate-700 dark:text-slate-200")
              }
            >
              {m.basis}
            </span>
          )}
        </span>
      </div>
      <div
        role="meter"
        aria-label={`${label}: ${value}`}
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={p ?? undefined}
        className="h-2 overflow-hidden rounded bg-slate-200 dark:bg-slate-700"
      >
        <div className={`h-full ${BAR_CLASS[meterLevel(p)]}`} style={{ width: `${p ?? 0}%` }} />
      </div>
      <div className="text-xs text-slate-500 dark:text-slate-400">
        {p == null ? usage : resetText(m, now) ?? usage}
      </div>
    </div>
  );
}

export default function UsagePanel() {
  const now = useNow(30000);
  const { data, loading, error } = useApiData("/api/usage", { pollMs: USAGE_POLL_MS });
  const providers = Array.isArray(data) ? data : [];

  return (
    <section data-testid="usage-panel" className="rounded-lg bg-white p-4 shadow dark:bg-slate-800">
      <h2 className="mb-3 text-lg font-semibold">Usage</h2>
      {loading && <p className="text-sm text-slate-500 dark:text-slate-400">Loading...</p>}
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      <div className="space-y-4">
        {providers.map((u) => (
          <div key={u.provider} className="space-y-2">
            <div className="flex items-center justify-between">
              <strong className={`text-sm ${PROVIDER_TEXT[u.provider] ?? ""}`}>{u.provider}</strong>
              <span className="text-xs text-slate-500 dark:text-slate-400">
                {u.lastActivity ? `active ${ago(Date.parse(u.lastActivity), now)}` : "no runs this period"}
              </span>
            </div>
            {u.meters.map((m) => (
              <MeterRow key={m.window} m={m} now={now} />
            ))}
            {u.note && <p className="text-xs text-slate-500 dark:text-slate-400">{u.note}</p>}
          </div>
        ))}
      </div>
      {providers.length > 0 && (
        <p className="mt-3 text-xs text-slate-500 dark:text-slate-400">
          Estimates – subscription limits are not public. "Measured" comes from Claude/GitHub; otherwise it is
          computed from the agents' runs.
        </p>
      )}
    </section>
  );
}
