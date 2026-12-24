import '@testing-library/jest-dom/vitest';
import { cleanup } from '@testing-library/react';
import { afterEach } from 'vitest';
import '../shared/i18n';

// jsdom has no layout engine. Panel layout is verified in the browser.
if (typeof globalThis.ResizeObserver === 'undefined') {
  globalThis.ResizeObserver = class implements ResizeObserver {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
}

// jsdom returns zero-sized rects at (0,0), which causes react-resizable-panels' global
// pointerdown hit-tester to treat every click at (0,0) as a separator drag and steal focus.
if (typeof Element !== 'undefined') {
  const nativeGetBoundingClientRect = Element.prototype.getBoundingClientRect;
  Element.prototype.getBoundingClientRect = function getBoundingClientRect() {
    const rect = nativeGetBoundingClientRect.call(this);
    if (
      rect.width === 0 &&
      rect.height === 0 &&
      rect.left === 0 &&
      rect.top === 0 &&
      this.getAttribute('role') === 'separator'
    ) {
      return new DOMRect(-1000, -1000, 0, 0);
    }
    return rect;
  };
}

afterEach(() => {
  cleanup();
});
