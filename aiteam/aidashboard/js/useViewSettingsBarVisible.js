import { useCallback, useState } from "react";

export const VIEW_SETTINGS_BAR_STORAGE_KEY = "aidashboard.viewSettingsBarVisible";

// Missing value, invalid value or blocked storage all mean "visible".
function readStored() {
  try {
    return window.localStorage.getItem(VIEW_SETTINGS_BAR_STORAGE_KEY) !== "false";
  } catch {
    return true;
  }
}

// Whether the View settings bar is shown at all. Stored per browser in localStorage.
export default function useViewSettingsBarVisible() {
  const [visible, setVisible] = useState(readStored);

  const toggle = useCallback(() => {
    setVisible((current) => {
      const next = !current;
      try {
        window.localStorage.setItem(VIEW_SETTINGS_BAR_STORAGE_KEY, String(next));
      } catch {
        // Storage may be blocked; the choice then only lasts for this page view.
      }
      return next;
    });
  }, []);

  return { visible, toggle };
}
