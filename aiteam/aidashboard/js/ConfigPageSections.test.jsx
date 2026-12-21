import { readFileSync } from "node:fs";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";

vi.mock("./agentApi.js", () => ({
  getWaitingAlertMinutes: vi.fn(),
  saveWaitingAlertMinutes: vi.fn(),
  getStuckTaskMinutes: vi.fn(),
  saveStuckTaskMinutes: vi.fn(),
  getReviewEnabled: vi.fn(),
  saveReviewEnabled: vi.fn(),
  getSpeechLanguage: vi.fn(),
  saveSpeechLanguage: vi.fn(),
  saveTeamName: vi.fn(),
  getTeamName: vi.fn(),
}));

import * as api from "./agentApi.js";
import CollapsibleSection from "./CollapsibleSection.jsx";
import TeamNameEditor from "./TeamNameEditor.jsx";
import AlertThresholdsEditor from "./AlertThresholdsEditor.jsx";
import ReviewEnabledEditor from "./ReviewEnabledEditor.jsx";
import { TeamNameProvider } from "./useTeamName.jsx";

beforeEach(() => {
  api.getWaitingAlertMinutes.mockResolvedValue({ waitingAlertMinutes: 45 });
  api.getStuckTaskMinutes.mockResolvedValue({ stuckTaskMinutes: 20 });
  api.getReviewEnabled.mockResolvedValue({ reviewEnabled: true });
  api.getTeamName.mockResolvedValue({ teamName: "Team" });
});
afterEach(cleanup);

// App is too heavy to render here, so the config block is checked in two parts:
// the App source declares the sections in the expected order, and the editors render with the expected inputs.
it("App.jsx declares Team name, Alerts, GitHub review and Speech first on the config page", () => {
  const src = readFileSync("js/App.jsx", "utf8");
  const block = src.slice(src.indexOf('activePage === "config" && ('));
  const ids = [...block.matchAll(/testId="(config-section-[a-z-]+)"/g)].map((m) => m[1]);
  expect(ids.slice(0, 5)).toEqual([
    "config-section-team-name",
    "config-section-alerts",
    "config-section-github-review",
    "config-section-speech",
    "config-section-active-statuses",
  ]);
});

it("App.jsx declares the Task templates section right after Projects", () => {
  const src = readFileSync("js/App.jsx", "utf8");
  const block = src.slice(src.indexOf('activePage === "config" && ('));
  const ids = [...block.matchAll(/testId="(config-section-[a-z-]+)"/g)].map((m) => m[1]);
  const i = ids.indexOf("config-section-projects");
  expect(i).toBeGreaterThanOrEqual(0);
  expect(ids[i + 1]).toBe("config-section-task-templates");
});

it("renders the editors inside the team name and alerts sections", () => {
  render(
    <TeamNameProvider>
      <CollapsibleSection title="Team name" testId="config-section-team-name"><TeamNameEditor /></CollapsibleSection>
      <CollapsibleSection title="Alerts" testId="config-section-alerts"><AlertThresholdsEditor /></CollapsibleSection>
      <CollapsibleSection title="GitHub review" testId="config-section-github-review"><ReviewEnabledEditor /></CollapsibleSection>
    </TeamNameProvider>,
  );
  const sections = screen.getAllByTestId(/^config-section-/).map((e) => e.dataset.testid);
  expect(sections).toEqual(["config-section-team-name", "config-section-alerts", "config-section-github-review"]);
  expect(screen.getByTestId("settings-team-name")).toBeTruthy();
  expect(screen.getByTestId("settings-waiting-alert-minutes")).toBeTruthy();
  expect(screen.getByTestId("settings-stuck-task-minutes")).toBeTruthy();
  expect(screen.getByTestId("settings-review-enabled")).toBeTruthy();
});
