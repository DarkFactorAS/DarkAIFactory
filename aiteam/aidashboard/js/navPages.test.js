import { test } from "vitest";
import assert from "node:assert/strict";
import { AGENTS_PAGE, CONFIG_PAGE, LLM_MODELS_PAGE, LOGS_PAGE, isProtectedPage, pageForAuthState, pageRequiresLogin, visibleMenuItems } from "./navPages.js";

const items = [{ id: "rules" }, { id: AGENTS_PAGE }, { id: CONFIG_PAGE }];

test("Config nav entry is hidden when logged out and shown when logged in", () => {
  assert.deepEqual(visibleMenuItems(items, false).map((i) => i.id), ["rules", AGENTS_PAGE]);
  assert.deepEqual(visibleMenuItems(items, true).map((i) => i.id), ["rules", AGENTS_PAGE, CONFIG_PAGE]);
});

test("config page requires login only when logged out", () => {
  assert.equal(pageRequiresLogin(CONFIG_PAGE, false), true);
  assert.equal(pageRequiresLogin(CONFIG_PAGE, true), false);
  assert.equal(pageRequiresLogin("rules", false), false);
  assert.equal(pageRequiresLogin(null, false), false);
});

test("agents is protected but stays visible when logged out", () => {
  assert.equal(isProtectedPage(AGENTS_PAGE), true);
  assert.equal(pageRequiresLogin(AGENTS_PAGE, false), true);
  assert.equal(pageRequiresLogin(AGENTS_PAGE, true), false);
  assert.ok(visibleMenuItems(items, false).some((i) => i.id === AGENTS_PAGE));
});

test("llm models page is protected but stays visible when logged out", () => {
  assert.equal(isProtectedPage(LLM_MODELS_PAGE), true);
  assert.equal(pageRequiresLogin(LLM_MODELS_PAGE, false), true);
  assert.equal(pageRequiresLogin(LLM_MODELS_PAGE, true), false);
});

test("pageForAuthState sends logged-out users away from hidden pages", () => {
  assert.equal(pageForAuthState(CONFIG_PAGE, false), null);
  assert.equal(pageForAuthState(CONFIG_PAGE, true), CONFIG_PAGE);
  assert.equal(pageForAuthState(AGENTS_PAGE, false), AGENTS_PAGE);
  assert.equal(pageForAuthState(null, false), null);
});

test("logs page behaves like config", () => {
  const logsItems = [{ id: "rules" }, { id: LOGS_PAGE }, { id: CONFIG_PAGE }];
  assert.equal(isProtectedPage(LOGS_PAGE), true);
  assert.equal(pageRequiresLogin(LOGS_PAGE, false), true);
  assert.equal(pageRequiresLogin(LOGS_PAGE, true), false);
  assert.deepEqual(visibleMenuItems(logsItems, false).map((i) => i.id), ["rules"]);
  assert.deepEqual(visibleMenuItems(logsItems, true).map((i) => i.id), ["rules", LOGS_PAGE, CONFIG_PAGE]);
  assert.equal(pageForAuthState(LOGS_PAGE, false), null);
  assert.equal(pageForAuthState(LOGS_PAGE, true), LOGS_PAGE);
});
