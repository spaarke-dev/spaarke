/**
 * Page wiring (task 606): the Navigator side pane is registered, and the page builds to the web resource the deploy task names.
 * Source scans, as for the other code pages (InvoiceReviewPage.test.tsx): `main.tsx` mounts through `mountWizardPage`, which a jest run cannot.
 */

import * as fs from 'fs';
import * as path from 'path';

const root = path.join(__dirname, '..', '..');
const read = (...parts: string[]): string => fs.readFileSync(path.join(root, ...parts), 'utf8');

describe('Navigator side pane (docs/architecture/SPAARKE-SIDE-PANE-NAVIGATION.md)', () => {
  it('main.tsx registers it through the shared bootstrap hook', () => {
    expect(read('src', 'main.tsx')).toMatch(/useCodePageBootstrap\(\{[^}]*registerNavigator: true/);
  });

  it('the shared hook this page uses calls ensureNavigatorSidePane() when asked', () => {
    const shared = fs.readFileSync(
      path.join(root, '..', '..', 'client', 'shared', 'Spaarke.UI.Components', 'src', 'utils', 'codePageBootstrap.ts'),
      'utf8'
    );
    expect(shared).toMatch(/React\.useEffect\(\(\) => \{\s*if \(registerNavigator\) ensureNavigatorSidePane\(\);\s*\}, \[registerNavigator\]\);/);
  });
});

describe('deploy config', () => {
  it('builds a single web resource named sprk_rulesbrowser and lints under its own client-lint package id', () => {
    const pkg = JSON.parse(read('package.json')) as { name: string; scripts: Record<string, string> };
    expect(pkg.name).toBe('rules-browser');
    expect(pkg.scripts.build).toContain("renameSync('dist/index.html','dist/sprk_rulesbrowser.html')");
    expect(pkg.scripts.lint).toContain('--package rules-browser');
    const lintConfig = fs.readFileSync(path.join(root, '..', '..', '..', 'scripts', 'quality', 'client-lint', 'eslint.client.config.mjs'), 'utf8');
    expect(lintConfig).toContain('id: "rules-browser"');
  });
});
