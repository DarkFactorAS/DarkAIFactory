import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

const setTeamName = vi.fn();
vi.mock("./agentApi.js", () => ({ saveTeamName: vi.fn() }));
vi.mock("./useTeamName.jsx", () => ({
  MAX_TEAM_NAME_LENGTH: 100,
  useTeamName: () => ({ teamName: "Old", setTeamName }),
}));

import { saveTeamName } from "./agentApi.js";
import TeamNameEditor from "./TeamNameEditor.jsx";

beforeEach(() => {
  setTeamName.mockClear();
  saveTeamName.mockReset();
});
afterEach(cleanup);

it("saves the trimmed value and updates the team name", async () => {
  saveTeamName.mockResolvedValue({ teamName: "New" });
  render(<TeamNameEditor />);
  const input = screen.getByTestId("settings-team-name");
  expect(input.value).toBe("Old");
  fireEvent.change(input, { target: { value: "  New  " } });
  fireEvent.click(screen.getByRole("button", { name: "Save" }));
  await waitFor(() => expect(setTeamName).toHaveBeenCalledWith("New"));
  expect(saveTeamName).toHaveBeenCalledWith("New");
  expect(input.value).toBe("New");
});

it("shows an error and disables Save for an over-long name", () => {
  render(<TeamNameEditor />);
  fireEvent.change(screen.getByTestId("settings-team-name"), { target: { value: "x".repeat(101) } });
  expect(screen.getByRole("alert").textContent).toBe("The team name must be at most 100 characters.");
  expect(screen.getByRole("button", { name: "Save" }).disabled).toBe(true);
});

it("shows a save error message", async () => {
  saveTeamName.mockRejectedValue(new Error("boom"));
  render(<TeamNameEditor />);
  fireEvent.click(screen.getByRole("button", { name: "Save" }));
  expect((await screen.findByRole("alert")).textContent).toBe("boom");
});
