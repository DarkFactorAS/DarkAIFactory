export const CONFIG_PAGE = "config";

// Pages that require a logged-in user (the Config page edits settings).
const PROTECTED_PAGES = new Set([CONFIG_PAGE]);

export function isProtectedPage(page) {
  return PROTECTED_PAGES.has(page);
}

// Menu entries visible to the user; protected entries (Config) only when logged in.
export function visibleMenuItems(items, canEdit) {
  return items.filter((item) => canEdit || !isProtectedPage(item.id));
}

// A logged-out user reaching a protected page gets the login page instead.
export function pageRequiresLogin(page, canEdit) {
  return Boolean(page) && isProtectedPage(page) && !canEdit;
}
