import { useState } from "react";
import { ChartCard, Modal, PageHeading } from "../../../../shared-ui/src/ui";

export function Help() {
  const [shortcuts, setShortcuts] = useState(false);
  return (
    <div className="stack">
      <PageHeading
        title="Help"
        description="Get around the dashboard and find the right place to act."
      />
      <ChartCard title="Getting started">
        <p>
          Use the live floor map to check station availability, Sessions to
          extend or end play, and Billing &amp; POS to reprint sales receipts.
        </p>
        <button className="secondary" onClick={() => setShortcuts(true)}>
          Keyboard shortcuts
        </button>
      </ChartCard>
      <ChartCard title="Support">
        <p>For this demo, ask your cafe manager for account or station help.</p>
      </ChartCard>
      <Modal title="Keyboard shortcuts" open={shortcuts} onOpen={setShortcuts}>
        <div className="stack">
          <p>
            <kbd>Ctrl</kbd> or <kbd>⌘</kbd> + <kbd>K</kbd> opens search.
          </p>
          <p>
            <kbd>Esc</kbd> closes dialogs.
          </p>
          <p>
            <kbd>Tab</kbd> moves to the next control.
          </p>
        </div>
      </Modal>
    </div>
  );
}
