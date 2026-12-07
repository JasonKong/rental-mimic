import '@testing-library/jest-dom/vitest';
import { cleanup, configure } from '@testing-library/react';
import { afterAll, afterEach, beforeAll, vi } from 'vitest';
import { boardHub } from './boardHub';
import { server } from './server';

// No test connects to the board hub: boardHub stands in for it.
vi.mock('../features/board/boardConnection', () => import('./boardHub'));

// A page renders after the session check and its own requests, and antd styles each
// component on first use. With every test file running at once (and on CI's smaller
// machines) that can take longer than Testing Library's default wait of one second.
configure({ asyncUtilTimeout: 5_000 });

// jsdom lacks what antd's responsive and resize-aware components use.
Object.defineProperty(window, 'matchMedia', {
  writable: true,
  value: (query: string) => ({
    matches: false,
    media: query,
    onchange: null,
    addListener: () => {},
    removeListener: () => {},
    addEventListener: () => {},
    removeEventListener: () => {},
    dispatchEvent: () => false,
  }),
});
window.ResizeObserver ??= class {
  observe() {}
  unobserve() {}
  disconnect() {}
};
// jsdom does not implement pseudo-element styles and logs an error when asked for them.
const getComputedStyle = window.getComputedStyle.bind(window);
window.getComputedStyle = (element: Element) => getComputedStyle(element);

// React and antd report misuse (act warnings, deprecated props) through console.error:
// treat it as a failure, not as noise.
const consoleError = vi.spyOn(console, 'error');

beforeAll(() => {
  server.listen({ onUnhandledFrame: 'error' });
});

afterEach(() => {
  cleanup();
  server.resetHandlers();
  boardHub.reset();
  const calls = consoleError.mock.calls;
  consoleError.mockClear();
  if (calls.length > 0) {
    throw new Error(
      `console.error was called:\n${calls.map((c) => c.map(String).join(' ')).join('\n')}`,
    );
  }
});

afterAll(() => {
  server.close();
});
