import { App } from '@shared/taskpane';
import { WordAdapter } from '@shared/adapters/WordAdapter';
import { startTaskpane } from '@shared/taskpane/startTaskpane';
import { requestWiderTaskPane } from '@shared/taskpane/services/taskPaneWidthService';

// Word taskpane entry point: the shared mount (Office.js ready → auth → API client → adapter → React root, version
// injection — #3102), with the Word adapter and Word's one extra, a wider pane.
startTaskpane({
  hostType: 'word',
  adapter: WordAdapter,
  officeHost: () => Office.HostType.Word,
  // Task 095: ask the host for a task pane 75 px wider than its default (best effort, never throws).
  afterOfficeReady: requestWiderTaskPane,
  renderApp: (hostAdapter, mount) => (
    <App hostAdapter={hostAdapter} title="Spaarke for Word" version={mount.version} buildDate={mount.buildDate} />
  ),
});
