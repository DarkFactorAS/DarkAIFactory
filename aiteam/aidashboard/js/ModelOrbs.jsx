import ErrorIcon from "./ErrorIcon.jsx";
import Orb from "./Orb.jsx";
import { PROVIDER_RGB } from "./providerColors.js";
import { POLL_INTERVAL_MS, PROVIDERS, agentLastError, agentsWithError, errorLines, isStale, isWorking } from "./agentApi.js";

// One orb per LLM provider (same look as the Claude/Codex status orbs in ThorDashboard).
const MODELS = [
  { provider: "Claude", rgb: PROVIDER_RGB.Claude },
  { provider: "Copilot", rgb: PROVIDER_RGB.Copilot },
].filter((m) => PROVIDERS.includes(m.provider));

const STATE_TEXT = {
  idle: "idle",
  working: "working",
  waiting: "waiting",
  error: "error",
  off: "offline",
};

function sameProvider(agent, provider) {
  return String(agent?.llmProvider ?? "").trim().toLowerCase() === provider.toLowerCase();
}

// Derives the orb state of one provider from the agents that use it.
// working: an agent is running; error: an online agent reports an error/failed state;
// waiting: an online agent reports another non-idle state; idle: an agent is online; otherwise off.
export function modelState(agents, provider, nowMs, pollMs = POLL_INTERVAL_MS) {
  const mine = (agents ?? []).filter((a) => sameProvider(a, provider));
  const running = mine.filter((a) => isWorking(a, nowMs, pollMs)).length;
  if (running > 0) return { state: "working", running };
  const online = mine.filter((a) => a.enabled && a.status && !isStale(a.status.heartbeatAt, nowMs, pollMs));
  const states = online.map((a) => String(a.status.state ?? ""));
  if (states.some((s) => /error|fail/i.test(s))) return { state: "error", running: 0 };
  if (states.some((s) => s && s !== "Idle" && s !== "Running")) return { state: "waiting", running: 0 };
  return { state: online.length > 0 ? "idle" : "off", running: 0 };
}

export default function ModelOrbs({ agents, nowMs, theme, disabledProviders = [], orbSize = 120 }) {
  const disabled = disabledProviders.map((p) => String(p).trim().toLowerCase());
  const models = MODELS.filter((m) => !disabled.includes(m.provider.toLowerCase()));
  if (models.length === 0) return null;
  return (
    <section
      data-testid="model-orbs"
      aria-label="Model status"
      className="rounded-lg border border-slate-200 bg-slate-50 bg-[radial-gradient(circle_at_27%_42%,rgba(70,190,140,0.12),transparent_45%),radial-gradient(circle_at_73%_42%,rgba(90,120,255,0.12),transparent_45%)] px-2 pt-4 pb-4 text-slate-800 shadow dark:border-slate-800 dark:bg-[#0a0e10] dark:bg-[radial-gradient(circle_at_27%_42%,rgba(70,190,140,0.16),transparent_45%),radial-gradient(circle_at_73%_42%,rgba(90,120,255,0.16),transparent_45%)] dark:text-slate-200"
    >
      <div className="flex justify-around">
        {models.map((m) => {
          const { state, running } = modelState(agents, m.provider, nowMs);
          const text = `${STATE_TEXT[state]}${running > 1 ? ` (${running})` : ""}`;
          // Agents of this provider with a recorded error (also shown while the orb itself is working or idle).
          const failing = agentsWithError(agents, nowMs, (a) => sameProvider(a, m.provider));
          const showError = state === "error" || failing.length > 0;
          const errorTip = failing.flatMap((a) => errorLines(agentLastError(a, nowMs), a.name));
          return (
            <div key={m.provider} data-testid="model-orb" data-state={state} className="flex flex-col items-center">
              <div className="mb-1.5 flex items-center gap-1">
                <div className="pl-[0.42em] text-sm uppercase tracking-[0.42em] text-slate-700 dark:text-slate-100">{m.provider}</div>
                {showError && (
                  <ErrorIcon
                    label={`${m.provider} error`}
                    lines={errorTip.length > 0 ? errorTip : [`${m.provider} reports an error`]}
                  />
                )}
              </div>
              <Orb state={state} rgb={m.rgb} intensity={running} theme={theme} label={`${m.provider}: ${text}`} size={orbSize} />
            </div>
          );
        })}
      </div>
    </section>
  );
}
