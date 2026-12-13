import { useState } from "react";

/**
 * Shared busy/error handling for a card action button (e.g. Merge).
 * `action(key)` is an async function; `onSuccess(key)` runs after it resolved.
 * Returns { busyKey, error, run }: busyKey is the key of the running action (or null), error is
 * { key, message } of the last failure (or null) and run(key) is the handler to call from the button.
 */
export default function useCardAction(action, { onSuccess, fallbackMessage = "action failed" } = {}) {
  const [busyKey, setBusyKey] = useState(null);
  const [error, setError] = useState(null);
  const run = async (key) => {
    setBusyKey(key);
    setError(null);
    try {
      await action(key);
      onSuccess?.(key);
    } catch (e) {
      setError({ key, message: e.message || fallbackMessage });
    } finally {
      setBusyKey(null);
    }
  };
  return { busyKey, error, run };
}
