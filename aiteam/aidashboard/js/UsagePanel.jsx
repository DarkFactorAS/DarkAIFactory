import { useEffect, useRef, useState } from "react";
import { useAuth } from "./auth.jsx";
import { getUsageProbe, measureUsage } from "./usageApi.js";
import useApiData from "./useApiData.js";
import { resumeLlmProviderAutoPause } from "./llmModelApi.js";
import { providerRgb } from "./providerColors.js";
import WidgetDragHandle from "./WidgetDragHandle.jsx";

// Quota meters for Claude (5-hour and weekly window) and Copilot (monthly premium requests), from /api/usage.
// Same logic as the "Forbruk" tile in ThorDashboard: "measured" comes from the provider itself, "estimate" adds the
// usage since the last measurement (or tokens against a calibrated budget), "none" shows only the raw usage.

const USAGE_POLL_MS = 60000;
const PROBE_POLL_MS = 2000;
const PROBE_MAX_MS = 90000;
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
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

// Bar colour. 5-hour: yellow from 80 %, red above 90 %. Weekly/monthly: red above 80 %, yellow when the bar has crossed the pace marker.
export function meterLevel(m, pace) {
  const percent = m?.percent;
  if (percent == null) return "none";
  if (m.window === "five_hour") return percent > 90 ? "danger" : percent >= 80 ? "warn" : "ok";
  if (percent > 80) return "danger";
  return pace && pace.diff > 0 ? "warn" : "ok";
}

// Window pace (monthly and weekly meters): how much of the window has passed compared with how much of the quota is used.
// Returns null when the meter has no percent or no window bounds.
export function windowPace(m, now) {
  if (m.percent == null || !m.windowStart || !m.resetsAt) return null;
  const start = Date.parse(m.windowStart);
  const end = Date.parse(m.resetsAt);
  if (!(end > start)) return null;
  const elapsed = Math.min(100, Math.max(0, ((now - start) / (end - start)) * 100));
  const diff = m.percent - elapsed;
  // Projection to window end at the current rate; skipped in the first hours, where it is only noise.
  const projected = elapsed >= 3 ? (m.percent / elapsed) * 100 : null;
  return { elapsed, diff, projected };
}

// five_hour shows only the marker (no projection text); "window" fits the "of the {unit} gone" tooltip.
const PACE_UNIT = { monthly: "month", weekly: "week", five_hour: "window" };

function PaceText({ pace, unit }) {
  const over = pace.diff > 0;
  const pts = Math.abs(Math.round(pace.diff));
  const color = pts < 3
    ? "text-slate-500 dark:text-slate-400"
    : over
      ? pace.projected != null && pace.projected >= 100
        ? "text-red-600 dark:text-red-400"
        : "text-amber-600 dark:text-amber-400"
      : "text-emerald-600 dark:text-emerald-400";
  // Only the projection is shown; the colour still tells whether usage is over or under pace.
  if (pace.projected == null) return null;
  return (
    <div
      data-testid="usage-pace"
      title={`${pts < 3 ? "On pace" : over ? `${pts} pts over pace` : `${pts} pts under pace`} · ${Math.round(pace.elapsed)} % of the ${unit} gone`}
      className={`text-xs font-medium ${color}`}
    >
      ~{Math.round(pace.projected)} % by {unit} end
    </div>
  );
}

const BAR_CLASS = { ok: "bg-emerald-500", warn: "bg-amber-500", danger: "bg-red-500", none: "bg-slate-400" };

function MeterRow({ m, now }) {
  const p = m.percent;
  const label = WINDOW_LABEL[m.window] ?? m.window;
  const unit = PACE_UNIT[m.window];
  const pace = unit ? windowPace(m, now) : null;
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
        className="relative h-2 overflow-hidden rounded bg-slate-200 dark:bg-slate-700"
      >
        <div className={`h-full ${BAR_CLASS[meterLevel(m, pace)]}`} style={{ width: `${p ?? 0}%` }} />
        {pace && (
          <div
            data-testid="usage-pace-marker"
            title={`Even pace: ${Math.round(pace.elapsed)} % of the ${unit} gone`}
            className="absolute inset-y-0 w-0.5 bg-slate-900 dark:bg-white"
            style={{ left: `calc(${pace.elapsed}% - 1px)` }}
          />
        )}
      </div>
      {pace && m.window !== "five_hour" && <PaceText pace={pace} unit={unit} />}
      <div className="text-xs text-slate-500 dark:text-slate-400">
        {p == null ? usage : resetText(m, now) ?? usage}
      </div>
    </div>
  );
}

const COMPACT_LABEL = { five_hour: "5h", weekly: "Week", monthly: "Month" };

function CompactMeter({ provider, m, now }) {
  const p = m.percent;
  const label = COMPACT_LABEL[m.window] ?? m.window;
  const value = p == null ? "–" : `${m.basis === "estimate" ? "~" : ""}${Math.round(p)} %`;
  const level = meterLevel(m, PACE_UNIT[m.window] ? windowPace(m, now) : null);
  const colored = level === "warn" || level === "danger";
  const rgb = providerRgb(provider);
  const fillStyle = { width: `${p ?? 0}%` };
  if (!colored && rgb) fillStyle.background = rgb;
  const fillClass = colored ? BAR_CLASS[level] : rgb ? "" : BAR_CLASS.none;
  const valueClass = level === "warn"
    ? "text-amber-600 dark:text-amber-400"
    : level === "danger"
      ? "text-red-600 dark:text-red-400"
      : "";
  return (
    <div data-testid={`usage-compact-meter-${m.window}`} className="flex items-center gap-2 text-xs">
      <span className="w-12 shrink-0" style={{ color: rgb ?? undefined }}>{label}</span>
      <div
        role="meter"
        aria-label={`${label}: ${value}`}
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={p ?? undefined}
        className="relative h-2 flex-1 overflow-hidden rounded"
        style={{ background: providerRgb(provider, 0.2) ?? undefined }}
      >
        <div className={`h-full ${fillClass}`} style={fillStyle} />
      </div>
      <span className={`w-12 shrink-0 text-right tabular-nums ${valueClass}`} style={colored ? undefined : { color: rgb ?? undefined }}>
        {value}
      </span>
      {m.resetsAt && (
        <span className="shrink-0 text-slate-500 dark:text-slate-400">{`in ${until(Date.parse(m.resetsAt), now)}`}</span>
      )}
    </div>
  );
}

function CompactUsage({ providers, now, onToggle }) {
  return (
    <div
      data-testid="usage-compact"
      title="Show details"
      className="cursor-pointer space-y-2"
      onClick={onToggle}
    >
      <button
        type="button"
        aria-expanded={false}
        aria-controls="usage-panel-body"
        className="text-xs text-slate-500 underline dark:text-slate-400"
        onClick={(e) => {
          e.stopPropagation();
          onToggle();
        }}
      >
        Show details
      </button>
      {providers.map((u) => (
        <div key={u.provider} data-testid={`usage-compact-${u.provider}`} className="space-y-1">
          <div className="flex items-center gap-2">
            <strong className="text-sm" style={{ color: providerRgb(u.provider) ?? undefined }}>{u.provider}</strong>
            {(u.paused || u.autoPaused) && (
              <span data-testid={`usage-compact-paused-${u.provider}`} title="Paused">⏸</span>
            )}
          </div>
          {u.meters.map((m) => (
            <CompactMeter key={m.window} provider={u.provider} m={m} now={now} />
          ))}
        </div>
      ))}
    </div>
  );
}

export default function UsagePanel() {
  const now = useNow(30000);
  const { data, loading, error, reload } = useApiData("/api/usage", { pollMs: USAGE_POLL_MS });
  const providers = Array.isArray(data) ? data : [];
  const [view, setView] = useState("compact");
  const expanded = view === "full";
  const toggleView = () => setView((v) => (v === "compact" ? "full" : "compact"));
  const [resuming, setResuming] = useState(null);
  const [resumeError, setResumeError] = useState(null);

  const resume = async (provider) => {
    setResuming(provider);
    setResumeError(null);
    try {
      await resumeLlmProviderAutoPause(provider);
      reload?.();
    } catch (e) {
      setResumeError({ provider, message: e.message });
    } finally {
      setResuming(null);
    }
  };

  const { canEdit } = useAuth();
  const [measuring, setMeasuring] = useState(false);
  const [measureStatus, setMeasureStatus] = useState(null);
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const measure = async () => {
    setMeasuring(true);
    setMeasureStatus(null);
    try {
      const result = await measureUsage();
      if (!mounted.current) return;
      reload?.();
      let probe = result?.claudeProbe;
      const deadline = Date.now() + PROBE_MAX_MS;
      while (probe && (probe.status === "pending" || probe.status === "running")) {
        if (Date.now() >= deadline) {
          setMeasureStatus({ kind: "timeout", text: "Claude: no answer yet, try later" });
          return;
        }
        await sleep(PROBE_POLL_MS);
        if (!mounted.current) return;
        probe = await getUsageProbe(probe.id);
        if (!mounted.current) return;
      }
      if (probe?.status === "done") reload?.();
      else if (probe?.status === "busy") setMeasureStatus({ kind: "busy", text: "Claude: busy, try later" });
      else if (probe?.status === "failed")
        setMeasureStatus({ kind: "failed", text: "Claude: measurement failed", title: probe.error ?? undefined });
    } catch (e) {
      if (mounted.current) setMeasureStatus({ kind: "error", text: e.message });
    } finally {
      if (mounted.current) setMeasuring(false);
    }
  };

  // Disabled providers are left out by the backend; with none left there is nothing to show.
  if (!loading && !error && providers.length === 0) return null;

  return (
    <section data-testid="usage-panel" className="rounded-lg bg-white p-4 shadow dark:bg-slate-800">
      <h2 className="mb-3 flex items-center gap-2 text-lg font-semibold">
        <WidgetDragHandle />
        <button
          type="button"
          onClick={toggleView}
          aria-expanded={expanded}
          aria-controls="usage-panel-body"
          className="flex flex-1 items-center gap-2 text-left"
        >
          <span>AI Usage</span>
          {!expanded && providers.some((u) => u.paused || u.autoPaused) && (
            <span data-testid="usage-paused-hint" title="A provider is paused" className="text-xs font-normal text-amber-600 dark:text-amber-400">
              ⏸ paused
            </span>
          )}
        </button>
        {canEdit && (
          <span className="flex items-center gap-2">
            {measureStatus &&
              (measureStatus.kind === "error" ? (
                <span role="alert" data-testid="usage-measure-status" className="text-xs font-normal text-red-600 dark:text-red-400">
                  {measureStatus.text}
                </span>
              ) : (
                <span
                  role="status"
                  data-testid="usage-measure-status"
                  title={measureStatus.title}
                  className="text-xs font-normal text-amber-600 dark:text-amber-400"
                >
                  {measureStatus.text}
                </span>
              ))}
            <button
              type="button"
              data-testid="usage-measure"
              disabled={measuring}
              onClick={measure}
              className="rounded border border-slate-300 px-1.5 text-xs font-normal disabled:opacity-50 dark:border-slate-600"
            >
              {measuring ? "Measuring…" : "↻ Measure now"}
            </button>
          </span>
        )}
        <button
          type="button"
          data-testid="usage-toggle"
          onClick={toggleView}
          aria-expanded={expanded}
          aria-controls="usage-panel-body"
          aria-label={expanded ? "Collapse usage details" : "Expand usage details"}
          className="rounded p-1 text-xs text-slate-600 hover:bg-slate-200 dark:text-slate-300 dark:hover:bg-slate-700"
        >
          <span aria-hidden="true">{expanded ? "▾" : "▸"}</span>
        </button>
      </h2>
      {loading && <p className="text-sm text-slate-500 dark:text-slate-400">Loading...</p>}
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      {!expanded && <CompactUsage providers={providers} now={now} onToggle={toggleView} />}
      <div id="usage-panel-body" hidden={!expanded}>
      {expanded && (<>
      <div className="space-y-4">
        {providers.map((u) => (
          <div key={u.provider} className="space-y-2">
            <div className="flex items-center justify-between">
              <span className="flex flex-wrap items-center gap-2">
                <strong className={`text-sm ${PROVIDER_TEXT[u.provider] ?? ""}`}>{u.provider}</strong>
                {u.paused ? (
                  <span data-testid={`usage-paused-${u.provider}`} className="text-xs text-amber-600 dark:text-amber-400">
                    ⏸ paused manually
                  </span>
                ) : u.autoPaused ? (
                  <>
                    <span data-testid={`usage-autopaused-${u.provider}`} className="text-xs text-amber-600 dark:text-amber-400">
                      {`⏸ auto-paused: ${u.autoPauseReason ?? ""}`}
                      {u.autoPauseResetsAt && Date.parse(u.autoPauseResetsAt) > now
                        ? ` · bar resets ~in ${until(Date.parse(u.autoPauseResetsAt), now)}`
                        : ""}
                    </span>
                    <button
                      type="button"
                      aria-label={`Resume ${u.provider} until the bar resets`}
                      title="Run anyway until this bar resets"
                      data-testid={`usage-resume-${u.provider}`}
                      disabled={resuming === u.provider}
                      onClick={() => resume(u.provider)}
                      className="rounded border border-slate-300 px-1.5 text-xs disabled:opacity-50 dark:border-slate-600"
                    >
                      ▶
                    </button>
                  </>
                ) : null}
                {resumeError?.provider === u.provider && (
                  <span role="alert" className="text-xs text-red-600 dark:text-red-400">
                    {resumeError.message}
                  </span>
                )}
              </span>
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
      </>)}
      </div>
    </section>
  );
}
