// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { cleanup, createEvent, fireEvent, render, screen, waitFor, within } from "@testing-library/react";

const api = vi.hoisted(() => ({
  createCapabilityRule: vi.fn(), deleteCapabilityRule: vi.fn(), getBuiltInRules: vi.fn(), getCapabilityRules: vi.fn(),
  reorderCapabilityRules: vi.fn(), setCapabilityRuleEnabled: vi.fn(), setRulesetEnabled: vi.fn(), updateCapabilityRule: vi.fn(),
}));
vi.mock("./agentApi.js", () => api);
const auth = vi.hoisted(() => ({ canEdit: true }));
vi.mock("./auth.jsx", () => ({ useAuth: () => auth }));

import RulesEditor, { BUILT_IN_KINDS, describeBuiltInCount, describeRuleCount, dropTarget, moveRule, validateRule } from "./RulesEditor.jsx";

const mkRules = () => [
  { id: 1, ruleKey: "a", sortOrder: 10, ruleText: "Alpha", enabled: true },
  { id: 2, ruleKey: "b", sortOrder: 20, ruleText: "Beta", enabled: false },
  { id: 3, ruleKey: "c", sortOrder: 30, ruleText: "Gamma", enabled: true },
];
const mkRulesets = () => [
  { name: "Builder", capability: "Builder", description: "d", enabled: true, rules: mkRules() },
  { name: "Empty set", capability: "Review", description: "e", enabled: false, rules: [] },
];
const builtIn = [
  { name: "Builder", capability: "Builder", description: "bd", rules: [{ key: "g", kind: "Guardrail", text: "t", explanation: "x" }, { key: "o", kind: "Other", text: "t2", explanation: "x2" }] },
];

beforeEach(() => {
  auth.canEdit = true;
  api.getCapabilityRules.mockImplementation(async () => mkRulesets());
  api.getBuiltInRules.mockResolvedValue(builtIn);
  for (const k of ["createCapabilityRule", "deleteCapabilityRule", "reorderCapabilityRules", "setCapabilityRuleEnabled", "setRulesetEnabled", "updateCapabilityRule"]) api[k].mockResolvedValue({});
});
afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

const open = async () => {
  render(<RulesEditor />);
  const card = await screen.findByTestId("ruleset-Builder");
  fireEvent.click(within(card).getByRole("button", { name: /Builder/ }));
  return card;
};

test("pure helpers", () => {
  expect(validateRule({ ruleKey: "BAD KEY", sortOrder: "1", ruleText: "x" })).toContain("rule key");
  expect(validateRule({ ruleKey: "ok", sortOrder: "1", ruleText: " " })).toContain("rule text");
  expect(validateRule({ ruleKey: "ok", sortOrder: "-1", ruleText: "x" })).toContain("sort order");
  expect(validateRule({ ruleKey: "ok", sortOrder: "1.5", ruleText: "x" })).toContain("sort order");
  expect(validateRule({ ruleKey: "Ok", sortOrder: "1", ruleText: "x" })).toBeNull();
  expect(moveRule(mkRules(), 0, 2).map((r) => [r.id, r.sortOrder])).toEqual([[2, 10], [3, 20], [1, 30]]);
  expect(dropTarget(1, 1)).toBeNull();
  expect(dropTarget(1, 2)).toBeNull();
  expect(dropTarget(0, 3)).toBe(2);
  expect(dropTarget(2, 0)).toBe(0);
  expect(describeRuleCount(mkRules())).toBe("3 rules, 1 disabled");
  expect(describeRuleCount([mkRules()[0]])).toBe("1 rule");
  expect(describeBuiltInCount(builtIn[0].rules)).toBe("2 rules, 1 guardrail");
  expect(describeBuiltInCount([])).toBe("0 rules, 0 guardrails");
  expect(Object.keys(BUILT_IN_KINDS)).toHaveLength(4);
});

test("shows rulesets, read-only hint, empty and error states", async () => {
  auth.canEdit = false;
  render(<RulesEditor />);
  await screen.findByTestId("ruleset-Builder");
  expect(screen.getByText(/Read-only/)).toBeTruthy();
  expect(screen.getByLabelText("Ruleset Builder enabled").disabled).toBe(true);
  cleanup();
  api.getCapabilityRules.mockResolvedValue([]);
  render(<RulesEditor />);
  await screen.findByText(/No rulesets found/);
  cleanup();
  api.getCapabilityRules.mockResolvedValue("junk");
  api.getBuiltInRules.mockResolvedValue("junk");
  render(<RulesEditor />);
  await screen.findByText(/No rulesets found/);
  cleanup();
  api.getCapabilityRules.mockRejectedValue(new Error("rules boom"));
  api.getBuiltInRules.mockRejectedValue(new Error("built boom"));
  render(<RulesEditor />);
  await waitFor(() => expect(screen.getAllByRole("alert").map((a) => a.textContent)).toEqual(["rules boom", "built boom"]));
});

test("built-in rulesets expand", async () => {
  render(<RulesEditor />);
  const card = await screen.findByTestId("built-in-Builder");
  fireEvent.click(within(card).getByRole("button", { name: /Builder/ }));
  expect(screen.getByTestId("built-in-rule-Builder-g")).toBeTruthy();
  expect(screen.getByText("Other")).toBeTruthy();
});

test("toggles ruleset and rule enabled state, with error", async () => {
  const card = await open();
  fireEvent.click(within(card).getByLabelText("Ruleset Builder enabled"));
  await waitFor(() => expect(api.setRulesetEnabled).toHaveBeenCalledWith("Builder", false));
  fireEvent.click(within(card).getByLabelText("Rule b enabled"));
  await waitFor(() => expect(api.setCapabilityRuleEnabled).toHaveBeenCalledWith(2, true));
  api.setCapabilityRuleEnabled.mockRejectedValueOnce(new Error("toggle fail"));
  fireEvent.click(within(card).getByLabelText("Rule a enabled"));
  expect((await within(card).findByRole("alert")).textContent).toBe("toggle fail");
});

test("deletes with confirmation and cancels", async () => {
  const card = await open();
  fireEvent.click(within(card).getByLabelText("Delete a"));
  fireEvent.click(within(card).getByText("Cancel"));
  fireEvent.click(within(card).getByLabelText("Delete a"));
  fireEvent.click(within(card).getByText("Confirm"));
  await waitFor(() => expect(api.deleteCapabilityRule).toHaveBeenCalledWith(1));
});

test("edits a rule, validates and reports server errors", async () => {
  const card = await open();
  fireEvent.click(within(card).getByLabelText("Edit a"));
  const text = card.querySelector("#rule-1-text");
  fireEvent.change(text, { target: { value: "  " } });
  fireEvent.click(within(card).getByText("Save rule"));
  expect((await within(card).findByRole("alert")).textContent).toContain("rule text");
  fireEvent.change(text, { target: { value: "New text" } });
  fireEvent.change(card.querySelector("#rule-1-key"), { target: { value: "A2" } });
  fireEvent.change(card.querySelector("#rule-1-order"), { target: { value: "15" } });
  fireEvent.click(within(card.querySelector("#rule-1-form") ?? card.querySelector("[data-testid=rule-1-form]")).getByLabelText("Enabled"));
  api.updateCapabilityRule.mockRejectedValueOnce(new Error("srv"));
  fireEvent.click(within(card).getByText("Save rule"));
  expect((await within(card).findByRole("alert")).textContent).toBe("srv");
  fireEvent.click(within(card).getByText("Save rule"));
  await waitFor(() => expect(api.updateCapabilityRule).toHaveBeenLastCalledWith(1, { ruleKey: "a2", sortOrder: 15, ruleText: "New text", enabled: false }));
  await waitFor(() => expect(within(card).queryByText("Save rule")).toBeNull());
  fireEvent.click(within(card).getByLabelText("Edit a"));
  fireEvent.click(within(card).getByText("Cancel"));
});

test("adds a rule with default order and cancels", async () => {
  const card = await open();
  fireEvent.click(within(card).getByText("Add rule"));
  expect(card.querySelector("#new-rule-Builder-order").value).toBe("40");
  fireEvent.click(within(card).getByText("Cancel"));
  fireEvent.click(within(card).getByText("Add rule"));
  fireEvent.change(card.querySelector("#new-rule-Builder-key"), { target: { value: "dd" } });
  fireEvent.change(card.querySelector("#new-rule-Builder-text"), { target: { value: "Delta" } });
  fireEvent.click(within(card).getByText("Add rule", { selector: "button[type=submit]" }));
  await waitFor(() => expect(api.createCapabilityRule).toHaveBeenCalledWith("Builder", { ruleKey: "dd", sortOrder: 40, ruleText: "Delta", enabled: true }));
});

test("empty ruleset shows no rules and add button", async () => {
  render(<RulesEditor />);
  const card = await screen.findByTestId("ruleset-Empty set");
  fireEvent.click(within(card).getByRole("button", { name: /Empty set/ }));
  expect(within(card).getByText("No rules.")).toBeTruthy();
  expect(within(card).getByText("Disabled (no rules sent)")).toBeTruthy();
  fireEvent.click(within(card).getByText("Add rule"));
  expect(card.querySelector("#new-rule-Empty-set-order").value).toBe("10");
});

test("moves rules with the arrow buttons; 409 reloads; other errors shown", async () => {
  const card = await open();
  expect(within(card).getByLabelText("Move a up").disabled).toBe(true);
  expect(within(card).getByLabelText("Move c down").disabled).toBe(true);
  fireEvent.click(within(card).getByLabelText("Move a down"));
  await waitFor(() => expect(api.reorderCapabilityRules).toHaveBeenCalledWith("Builder", [2, 1, 3]));
  const loads = api.getCapabilityRules.mock.calls.length;
  api.reorderCapabilityRules.mockRejectedValueOnce(Object.assign(new Error("conflict"), { status: 409 }));
  fireEvent.click(await within(card).findByLabelText("Move b down"));
  expect((await within(card).findByRole("alert")).textContent).toBe("conflict");
  await waitFor(() => expect(api.getCapabilityRules.mock.calls.length).toBeGreaterThan(loads));
  api.reorderCapabilityRules.mockRejectedValueOnce(new Error("plain"));
  fireEvent.click(await within(card).findByLabelText("Move c up"));
  await waitFor(() => expect(within(card).getByRole("alert").textContent).toBe("plain"));
});

test("drag and drop reorders", async () => {
  const card = await open();
  const items = () => [1, 2, 3].map((id) => within(card).getByTestId(`rule-${id}`));
  const dt = { setData: vi.fn(), effectAllowed: "", dropEffect: "" };
  const rect = { top: 0, height: 100 };
  const over = (el, clientY) => {
    const ev = createEvent.dragOver(el, { dataTransfer: dt });
    Object.defineProperty(ev, "clientY", { value: clientY });
    fireEvent(el, ev);
  };
  items().forEach((li) => (li.getBoundingClientRect = () => rect));
  over(items()[2], 10); // nothing dragged: ignored
  fireEvent.drop(items()[2], { dataTransfer: dt });
  fireEvent.dragStart(items()[0], { dataTransfer: dt });
  over(items()[2], 80); // slot after last
  expect(items()[2].style.boxShadow).toContain("3px");
  over(items()[1], 10);
  expect(items()[1].style.boxShadow).toContain("-3px");
  over(items()[2], 80);
  fireEvent.dragLeave(items()[2].parentElement, { relatedTarget: document.body });
  over(items()[2], 80);
  fireEvent.drop(items()[2], { dataTransfer: dt });
  await waitFor(() => expect(api.reorderCapabilityRules).toHaveBeenCalledWith("Builder", [2, 3, 1]));
  await waitFor(() => expect(items()[0]).toBeTruthy());
  // no-op drop and drag end
  fireEvent.dragStart(items()[0], { dataTransfer: dt });
  over(items()[0], 10);
  fireEvent.drop(items()[0], { dataTransfer: dt });
  fireEvent.dragStart(items()[1], { dataTransfer: dt });
  fireEvent.dragEnd(items()[1]);
  expect(api.reorderCapabilityRules).toHaveBeenCalledTimes(1);
});
