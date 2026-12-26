export const CONFIG_PAGE = "config";

export const LOGS_PAGE = "logs";

export const AGENTS_PAGE = "agents";

export const LLM_MODELS_PAGE = "llmmodels";

// Pages that require a logged-in user (Config edits settings, Agents manages agents, Logs shows the log table).
const PROTECTED_PAGES = new Set([CONFIG_PAGE, LOGS_PAGE, AGENTS_PAGE, LLM_MODELS_PAGE]);

// Menu entries hidden from logged-out users. Independent of protection: a protected page
// (Agents) stays visible so clicking it shows the login page.
const HIDDEN_WHEN_LOGGED_OUT = new Set([CONFIG_PAGE, LOGS_PAGE]);

export function isProtectedPage(page) {
  return PROTECTED_PAGES.has(page);
}

export function isHiddenWhenLoggedOut(page) {
  return HIDDEN_WHEN_LOGGED_OUT.has(page);
}

// Menu entries visible to the user; Config and Logs only when logged in.
export function visibleMenuItems(items, canEdit) {
  return items.filter((item) => canEdit || !isHiddenWhenLoggedOut(item.id));
}

// A logged-out user reaching a protected page gets the login page instead.
export function pageRequiresLogin(page, canEdit) {
  return Boolean(page) && isProtectedPage(page) && !canEdit;
}

// A page hidden from logged-out users is replaced by the home dashboard (null) on logout.
export function pageForAuthState(page, canEdit) {
  return isHiddenWhenLoggedOut(page) && !canEdit ? null : page;
}
