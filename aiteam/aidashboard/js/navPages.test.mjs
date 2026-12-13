import test from "node:test";
import assert from "node:assert/strict";
import { CONFIG_PAGE, pageRequiresLogin, visibleMenuItems } from "./navPages.js";

const items = [{ id: "rules" }, { id: CONFIG_PAGE }];

test("Config nav entry is hidden when logged out and shown when logged in", () => {
  assert.deepEqual(visibleMenuItems(items, false).map((i) => i.id), ["rules"]);
  assert.deepEqual(visibleMenuItems(items, true).map((i) => i.id), ["rules", CONFIG_PAGE]);
});

test("config page requires login only when logged out", () => {
  assert.equal(pageRequiresLogin(CONFIG_PAGE, false), true);
  assert.equal(pageRequiresLogin(CONFIG_PAGE, true), false);
  assert.equal(pageRequiresLogin("rules", false), false);
  assert.equal(pageRequiresLogin(null, false), false);
});
