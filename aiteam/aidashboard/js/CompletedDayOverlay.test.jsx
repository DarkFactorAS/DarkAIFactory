// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";

vi.mock("./auth.jsx", () => ({ apiFetch: (...a) => fetch(...a) }));
import CompletedDayOverlay, { sortCompleted } from "./CompletedDayOverlay.jsx";

let fetchMock;
beforeEach(() => {
  fetchMock = vi.fn();
  vi.stubGlobal("fetch", fetchMock);
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const noon = new Date(2024, 4, 10, 12, 30).toISOString();
const ok = (body) => ({ ok: true, status: 200, json: async () => body });

test("sortCompleted sorts newest first, undated last, and dedupes", () => {
  const b = { key: "B-1", completedAt: noon };
  const a = { key: "A-1", completedAt: new Date(2024, 4, 10, 15).toISOString() };
  const merged = sortCompleted([b, a, { key: "D-1" }, null, "x", { key: "A-0" }, b]);
  expect(merged.map((m) => m.key)).toEqual(["A-1", "B-1", "A-0", "D-1"]);
  expect(sortCompleted("bad")).toEqual([]);
  const same = sortCompleted([{ key: "b", completedAt: noon }, { key: "a", completedAt: noon }]);
  expect(same.map((m) => m.key)).toEqual(["a", "b"]);
});

test("renders masters with subtasks, keyboard handling and close", async () => {
  fetchMock.mockResolvedValue(
    ok([
      {
        key: "DF-1", id: 5, title: "Master", description: "Does things", costUsd: 1, aiDurationMs: 2000, completedAt: noon,
        subtasks: [{ key: "DF-2", title: "Sub", costUsd: 0.5, aiDurationMs: 1000 }],
      },
      { key: "DF-3", title: "Solo", subtasks: [] },
    ]),
  );
  const onClose = vi.fn();
  render(<CompletedDayOverlay from="2024-05-10T00:00:00Z" to="2024-05-11T00:00:00Z" label="10 May" onClose={onClose} projects={["DF", "X"]} />);
  expect(screen.getByText("Loading...")).toBeTruthy();
  await screen.findByText("Master");
  expect(fetchMock).toHaveBeenCalledTimes(1);
  const url = fetchMock.mock.calls[0][0];
  expect(url).toContain(`from=${encodeURIComponent("2024-05-10T00:00:00Z")}`);
  expect(url).toContain(`to=${encodeURIComponent("2024-05-11T00:00:00Z")}`);
  expect(url).toContain("projects=DF%2CX");
  expect(screen.getByRole("heading").textContent).toBe("Completed 10 May");
  expect(screen.getByRole("dialog").getAttribute("aria-label")).toBe("Tasks completed 10 May");
  expect(screen.getAllByTestId("completed-day-master").map((e) => e.textContent.slice(0, 4))).toEqual(["DF-1", "DF-3"]);
  expect(screen.getByTestId("completed-day-time")).toBeTruthy();
  const toggle = screen.getByTestId("completed-day-subtasks-toggle");
  expect(toggle.textContent).toContain("Show 1 subtask");
  fireEvent.click(toggle);
  expect(screen.getByTestId("completed-day-subtask")).toBeTruthy();
  expect(toggle.textContent).toContain("Hide");

  // focus trap
  const dialog = screen.getByRole("dialog");
  const buttons = dialog.querySelectorAll("button");
  const first = buttons[0];
  const last = buttons[buttons.length - 1];
  last.focus();
  fireEvent.keyDown(window, { key: "Tab" });
  expect(document.activeElement).toBe(first);
  fireEvent.keyDown(window, { key: "Tab", shiftKey: true });
  expect(document.activeElement).toBe(last);
  fireEvent.keyDown(window, { key: "Tab", shiftKey: true }); // last -> not first: native
  document.body.focus();
  fireEvent.keyDown(window, { key: "Tab" });
  expect(document.activeElement).toBe(first);
  document.body.focus();
  fireEvent.keyDown(window, { key: "Tab", shiftKey: true });
  expect(document.activeElement).toBe(last);
  fireEvent.keyDown(window, { key: "a" });
  fireEvent.keyDown(window, { key: "Escape" });
  expect(onClose).toHaveBeenCalledTimes(1);
  fireEvent.mouseDown(screen.getByTestId("completed-day-overlay"));
  fireEvent.mouseDown(dialog);
  expect(onClose).toHaveBeenCalledTimes(2);
  fireEvent.click(screen.getByLabelText("Close"));
  expect(onClose).toHaveBeenCalledTimes(3);
});

test("empty and error states", async () => {
  fetchMock.mockResolvedValueOnce(ok([]));
  const { unmount } = render(<CompletedDayOverlay from="2024-05-10T00:00:00Z" to="2024-05-11T00:00:00Z" label="10 May" onClose={() => {}} />);
  await screen.findByText("No master tasks completed");
  unmount();
  fetchMock.mockResolvedValueOnce({ ok: false, status: 500, json: async () => ({}) });
  render(<CompletedDayOverlay from="2024-05-10T00:00:00Z" to="2024-05-11T00:00:00Z" label="10 May" onClose={() => {}} />);
  expect((await screen.findByRole("alert")).textContent).toContain("Failed to load: Request failed (500)");
});

const sample = () => ok([
  { key: "DF-1", id: 5, title: "Master", completedAt: noon, subtasks: [{ key: "DF-2", title: "Sub" }] },
]);
const props = { from: "2024-05-10T00:00:00Z", to: "2024-05-11T00:00:00Z", label: "10 May" };

test("task key buttons call onOpenTask and have labels", async () => {
  fetchMock.mockResolvedValue(sample());
  const onClose = vi.fn();
  const onOpenTask = vi.fn();
  render(<CompletedDayOverlay {...props} onClose={onClose} onOpenTask={onOpenTask} />);
  await screen.findByText("Master");
  let links = screen.getAllByTestId("completed-day-task-link");
  expect(links.map((l) => l.getAttribute("aria-label"))).toEqual(["Open task DF-1"]);
  expect(links[0].textContent).toBe("DF-1");
  expect(links[0].textContent).not.toContain("id 5");
  expect(screen.getByText("(id 5)").closest("button")).toBeNull();
  fireEvent.click(links[0]);
  expect(onOpenTask).toHaveBeenLastCalledWith("DF-1");
  fireEvent.click(screen.getByTestId("completed-day-subtasks-toggle"));
  links = screen.getAllByTestId("completed-day-task-link");
  expect(links.map((l) => l.getAttribute("aria-label"))).toEqual(["Open task DF-1", "Open task DF-2"]);
  fireEvent.click(links[1]);
  expect(onOpenTask).toHaveBeenLastCalledWith("DF-2");
  expect(onClose).not.toHaveBeenCalled();
  expect(screen.getByTestId("completed-day-subtask")).toBeTruthy();
});

test("suspended disables Escape and focus trap, and restores focus", async () => {
  fetchMock.mockResolvedValue(sample());
  const onClose = vi.fn();
  const { rerender } = render(<CompletedDayOverlay {...props} onClose={onClose} suspended />);
  await screen.findByText("Master");
  expect(fireEvent.keyDown(window, { key: "Escape" })).toBe(true);
  expect(onClose).not.toHaveBeenCalled();
  const dialog = screen.getByRole("dialog");
  const buttons = dialog.querySelectorAll("button");
  buttons[buttons.length - 1].focus();
  const before = document.activeElement;
  expect(fireEvent.keyDown(window, { key: "Tab" })).toBe(true);
  expect(document.activeElement).toBe(before);
  rerender(<CompletedDayOverlay {...props} onClose={onClose} suspended={false} />);
  fireEvent.keyDown(window, { key: "Escape" });
  expect(onClose).toHaveBeenCalledTimes(1);
});

test("focus returns to the key button after suspension ends", async () => {
  fetchMock.mockResolvedValue(sample());
  const onClose = vi.fn();
  const { rerender } = render(<CompletedDayOverlay {...props} onClose={onClose} />);
  await screen.findByText("Master");
  const link = screen.getByTestId("completed-day-task-link");
  link.focus();
  rerender(<CompletedDayOverlay {...props} onClose={onClose} suspended />);
  document.body.focus();
  link.blur();
  rerender(<CompletedDayOverlay {...props} onClose={onClose} suspended={false} />);
  expect(document.activeElement).toBe(link);
});
