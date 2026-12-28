/**
 * Entry of the Change / Clear filing dialog page (task 157b), emitted as `outlook/refile-dialog.html` and
 * `word/refile-dialog.html` (webpack.config.js). Mounts the React root at once (themed from `?theme=`), and connects to
 * the pane once Office.js is ready. No auth here: the pane runs every request.
 */
import React from 'react';
import { createRoot } from 'react-dom/client';
import { RefileDialogApp, dialogThemeFor } from './RefileDialogApp';
import { connectRefileDialog } from './refileDialogBridge';

function prefersDark(): boolean {
  try {
    return window.matchMedia('(prefers-color-scheme: dark)').matches;
  } catch {
    return false;
  }
}

let connection: ReturnType<typeof connectRefileDialog> | null = null;

/** One connection per page (StrictMode runs the root's effect twice in a dev build). */
function connect(): ReturnType<typeof connectRefileDialog> {
  if (!connection) {
    connection =
      typeof Office === 'undefined' || typeof Office.onReady !== 'function'
        ? Promise.reject(new Error('This window could not load Office.'))
        : Office.onReady().then(() => connectRefileDialog());
  }
  return connection;
}

const container = document.getElementById('root');
if (container) {
  const theme = dialogThemeFor(new URLSearchParams(window.location.search).get('theme'), prefersDark());
  createRoot(container).render(
    <React.StrictMode>
      <RefileDialogApp theme={theme} connect={connect} />
    </React.StrictMode>
  );
}
