import React, { useState } from "react";

export default function LayoutResetSection({ onReset }) {
  const [done, setDone] = useState(false);
  return (
    <div className="flex flex-col gap-3">
      <p className="text-sm">
        Restores the dashboard widgets to their default positions. Section visibility is not changed.
      </p>
      <div className="flex items-center gap-3">
        <button
          type="button"
          data-testid="widget-layout-reset"
          onClick={() => { onReset(); setDone(true); }}
          className="rounded border px-3 py-1 text-sm"
        >
          Reset layout
        </button>
        {done && <span role="status" className="text-sm">Layout reset</span>}
      </div>
    </div>
  );
}
