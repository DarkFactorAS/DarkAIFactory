// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { cleanup, createEvent, fireEvent, render, screen, waitFor } from "@testing-library/react";

const api = vi.hoisted(() => ({ getStatusOrder: vi.fn(), listFlowSteps: vi.fn(), saveStatusOrder: vi.fn() }));
vi.mock("./agentApi.js", () => api);
const request = vi.hoisted(() => vi.fn());
vi.mock("./TaskEditor.jsx", () => ({ request }));

import StatusOrderEditor from "./StatusOrderEditor.jsx";

beforeEach(() => {
  api.getStatusOrder.mockResolvedValue({ statuses: ["A", "B", "C"] });
  api.listFlowSteps.mockResolvedValue([{ key: "A" }, { key: "B" }, { key: "C" }]);
  api.saveStatusOrder.mockResolvedValue({});
  request.mockResolvedValue({ items: [{ statusKey: "D" }] });
});
afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

const order = () => screen.getAllByRole("listitem").map((li) => li.dataset.testid.replace("status-order-", ""));
const ready = async () => {
  await waitFor(() => expect(screen.getByText("Save").disabled).toBe(false));
};

test("loads order, appends known statuses and saves keyboard reorder", async () => {
  const onSaved = vi.fn();
  render(<StatusOrderEditor onSaved={onSaved} onCancel={() => {}} knownStatuses={["E"]} />);
  await ready();
  expect(order()).toEqual(expect.arrayContaining(["A", "B", "C", "D", "E"]));
  const handle = screen.getByLabelText(/^Reorder A\./);
  fireEvent.keyDown(handle, { key: "x" });
  fireEvent.keyDown(handle, { key: "ArrowUp", altKey: true }); // out of range
  fireEvent.keyDown(handle, { key: "ArrowDown", altKey: true });
  expect(order().slice(0, 2)).toEqual(["B", "A"]);
  fireEvent.click(screen.getByText("Save"));
  await waitFor(() => expect(onSaved).toHaveBeenCalled());
  expect(api.saveStatusOrder.mock.calls[0][0].slice(0, 2)).toEqual(["B", "A"]);
});

test("drag and drop reorders", async () => {
  render(<StatusOrderEditor onSaved={() => {}} onCancel={() => {}} />);
  await ready();
  const items = screen.getAllByRole("listitem");
  const dt = { setData: vi.fn(), effectAllowed: "", dropEffect: "" };
  fireEvent.dragOver(items[1], { dataTransfer: dt }); // ignored: nothing dragged
  fireEvent.dragStart(items[0], { dataTransfer: dt });
  fireEvent.dragOver(items[2], { dataTransfer: dt });
  fireEvent.dragOver(items[2], { dataTransfer: dt });
  fireEvent.drop(items[2], { dataTransfer: dt });
  expect(order().slice(0, 3)).toEqual(["B", "C", "A"]);
  fireEvent.dragStart(screen.getAllByRole("listitem")[0], { dataTransfer: dt });
  fireEvent.dragEnd(screen.getAllByRole("listitem")[0]);
  fireEvent.drop(screen.getAllByRole("listitem")[1], { dataTransfer: dt }); // no drag active
});

test("reset, cancel and error handling", async () => {
  const onCancel = vi.fn();
  const onSaved = vi.fn();
  render(<StatusOrderEditor onSaved={onSaved} onCancel={onCancel} />);
  await ready();
  fireEvent.click(screen.getByText("Reset to default"));
  await waitFor(() => expect(onSaved).toHaveBeenCalled());
  expect(api.saveStatusOrder).toHaveBeenCalledWith([]);
  fireEvent.click(screen.getByText("Cancel"));
  expect(onCancel).toHaveBeenCalled();
  api.saveStatusOrder.mockRejectedValueOnce(new Error("save fail"));
  fireEvent.click(screen.getByText("Save"));
  expect((await screen.findByRole("alert")).textContent).toBe("save fail");
});

test("load failure shows error; flow lookups failing still enable editor", async () => {
  api.getStatusOrder.mockRejectedValueOnce(new Error("load fail"));
  api.listFlowSteps.mockRejectedValue(new Error("x"));
  request.mockRejectedValue(new Error("y"));
  render(<StatusOrderEditor onSaved={() => {}} onCancel={() => {}} />);
  expect((await screen.findByRole("alert")).textContent).toBe("load fail");
});

test("accepts bare arrays and wrapped steps", async () => {
  api.getStatusOrder.mockResolvedValue({});
  api.listFlowSteps.mockResolvedValue({ steps: [{ key: "Zed" }] });
  request.mockResolvedValue([{ statusKey: "Yak" }]);
  render(<StatusOrderEditor onSaved={() => {}} onCancel={() => {}} />);
  await ready();
  expect(order()).toEqual(expect.arrayContaining(["Zed", "Yak"]));
});
