/**
 * @jest-environment node
 *
 * Source guard for #3463: the widget compiles the shared library (Spaarke.UI.Components) from SOURCE, and that source sits outside this
 * package, so a bare `@fluentui/*` import in it resolves only through an explicit mapping here. A new shared import (for example
 * `@fluentui/react-tabster` in SprkModal) without a mapping breaks `tsc --noEmit` in a fresh worktree, which has no node_modules under
 * the shared library, and so stops the BFF deploy at its first step.
 *
 * It walks the import graph from this package's `src` into the shared source (relative imports, `@/*` and `@spaarke/ui-components/*`),
 * collects every bare `@fluentui/*` package reached, and requires each one in all three places the build reads: `tsconfig.json` `paths`
 * (tsc), the vite alias (vite: `shared/widgetViteConfig.ts` maps `@fluentui/react-components` for every widget; any other package needs
 * a `nodeModuleAliases` entry, or an alias key, in `vite.config.ts`) and `package.json` `dependencies` (one copy, pinned, instead of a
 * transitive hoist).
 *
 * Must-fire control: a fixture graph that reaches an unmapped `@fluentui/react-foo` fails all three checks. Must-not-fire controls: a
 * mapped package passes; an import named only in a comment, or in a shared file the widget never reaches, is ignored.
 */
import {
  existsSync,
  mkdirSync,
  mkdtempSync,
  readdirSync,
  readFileSync,
  rmSync,
  statSync,
  writeFileSync,
} from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { BUILT_IN_NODE_MODULE_ALIASES } from '../../../shared/widgetViteConfig';

const PKG_ROOT = resolve(__dirname, '../..');
const WIDGET_SRC = join(PKG_ROOT, 'src');
const SHARED_SRC = resolve(PKG_ROOT, '../../shared/Spaarke.UI.Components/src');

interface Roots {
  widgetSrc: string;
  sharedSrc: string;
}

/** Source without comments, so a package named only in prose is not an import. */
function stripComments(text: string): string {
  return text.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:])\/\/.*$/gm, '$1');
}

// import x from 'm' | import { x } from 'm' | import type ... | export ... from 'm' | import 'm' | import('m')
const IMPORT =
  /\b(?:import|export)\b[^'";]*?\bfrom\s*['"]([^'"]+)['"]|\bimport\s*['"]([^'"]+)['"]|\bimport\s*\(\s*['"]([^'"]+)['"]\s*\)/g;

function specifiers(code: string): string[] {
  return [...code.matchAll(IMPORT)].map(m => m[1] ?? m[2] ?? m[3]);
}

function resolveFile(base: string): string | null {
  for (const candidate of [base, `${base}.ts`, `${base}.tsx`, join(base, 'index.ts'), join(base, 'index.tsx')]) {
    if (existsSync(candidate) && statSync(candidate).isFile()) return candidate;
  }
  return null;
}

function walkSources(dir: string): string[] {
  return readdirSync(dir).flatMap((name: string) => {
    const full = join(dir, name);
    if (statSync(full).isDirectory()) return name === '__tests__' ? [] : walkSources(full);
    return /\.(ts|tsx)$/.test(name) && !name.endsWith('.d.ts') ? [full] : [];
  });
}

/** The `@fluentui/<pkg>` packages (deep subpaths folded to the package) imported by any file the widget reaches. */
export function reachedFluentPackages({ widgetSrc, sharedSrc }: Roots): Set<string> {
  const seen = new Set<string>();
  const packages = new Set<string>();
  const queue = walkSources(widgetSrc);
  while (queue.length > 0) {
    const file = queue.pop() as string;
    if (seen.has(file)) continue;
    seen.add(file);
    if (!/\.(ts|tsx)$/.test(file)) continue;
    for (const spec of specifiers(stripComments(readFileSync(file, 'utf8')))) {
      if (spec.startsWith('@fluentui/')) {
        packages.add(spec.split('/').slice(0, 2).join('/'));
        continue;
      }
      let target: string | null = null;
      if (spec.startsWith('.')) target = resolveFile(resolve(dirname(file), spec));
      else if (spec.startsWith('@spaarke/ui-components/'))
        target = resolveFile(join(sharedSrc, spec.slice('@spaarke/ui-components/'.length)));
      else if (spec.startsWith('@/')) target = resolveFile(join(widgetSrc, spec.slice(2)));
      if (target) queue.push(target);
    }
  }
  return packages;
}

interface Configs {
  tsconfig: string;
  vite: string;
  packageJson: string;
}

/** For each reached package, the build inputs that lack it. Empty when every package is mapped everywhere. */
export function unmapped(packages: Iterable<string>, configs: Configs): string[] {
  const paths = Object.keys(JSON.parse(stripComments(configs.tsconfig)).compilerOptions?.paths ?? {});
  const aliasText = stripComments(configs.vite);
  const deps = Object.keys(JSON.parse(configs.packageJson).dependencies ?? {});
  const missing: string[] = [];
  for (const pkg of packages) {
    if (!paths.includes(pkg) && !paths.includes(`${pkg}/*`)) missing.push(`${pkg}: no tsconfig.json paths entry`);
    if (!BUILT_IN_NODE_MODULE_ALIASES.includes(pkg) && !new RegExp(`['"]${pkg}['"]\\s*[:,\\]]`).test(aliasText))
      missing.push(`${pkg}: no vite.config.ts resolve.alias entry`);
    if (!deps.includes(pkg)) missing.push(`${pkg}: not in package.json dependencies`);
  }
  return missing;
}

describe('shared-library @fluentui imports are mapped (#3463)', () => {
  it('maps every @fluentui package the widget reaches in tsconfig paths, vite alias and dependencies', () => {
    const packages = reachedFluentPackages({ widgetSrc: WIDGET_SRC, sharedSrc: SHARED_SRC });
    // The walk reached the shared source: SprkModal brings react-tabster, the widget itself brings react-components.
    expect(packages).toContain('@fluentui/react-components');
    expect(packages).toContain('@fluentui/react-tabster');

    const missing = unmapped(packages, {
      tsconfig: readFileSync(join(PKG_ROOT, 'tsconfig.json'), 'utf8'),
      vite: readFileSync(join(PKG_ROOT, 'vite.config.ts'), 'utf8'),
      packageJson: readFileSync(join(PKG_ROOT, 'package.json'), 'utf8'),
    });
    expect(missing).toEqual([]);
  });

  describe('controls (fixture graph)', () => {
    let root: string;
    let roots: Roots;
    const write = (rel: string, text: string): void => {
      const file = join(root, rel);
      mkdirSync(dirname(file), { recursive: true });
      writeFileSync(file, text);
    };
    const configs = (extra: string[]): Configs => ({
      tsconfig: JSON.stringify({
        compilerOptions: {
          paths: Object.fromEntries(['@fluentui/react-components', ...extra].map(p => [p, [`node_modules/${p}`]])),
        },
      }),
      vite: `export default { resolve: { alias: { ${['@fluentui/react-components', ...extra].map(p => `'${p}': 'x'`).join(', ')} } } };`,
      packageJson: JSON.stringify({
        dependencies: Object.fromEntries(['@fluentui/react-components', ...extra].map(p => [p, '1.0.0'])),
      }),
    });

    beforeEach(() => {
      root = mkdtempSync(join(tmpdir(), 'spaarke-fluent-map-'));
      roots = { widgetSrc: join(root, 'widget/src'), sharedSrc: join(root, 'shared/src') };
      write(
        'widget/src/App.tsx',
        "import { Modal } from '@spaarke/ui-components/components/Modal';\nimport { A } from '@fluentui/react-components';\n"
      );
    });
    afterEach(() => rmSync(root, { recursive: true, force: true }));

    it('MUST FIRE: a shared file the widget reaches imports an unmapped @fluentui package', () => {
      write('shared/src/components/Modal/index.ts', "export { Modal } from './Modal';\n");
      write(
        'shared/src/components/Modal/Modal.tsx',
        "import { useThing } from '@fluentui/react-foo';\nexport const Modal = () => useThing();\n"
      );
      const packages = reachedFluentPackages(roots);
      expect([...packages].sort()).toEqual(['@fluentui/react-components', '@fluentui/react-foo']);
      expect(unmapped(packages, configs([]))).toEqual([
        '@fluentui/react-foo: no tsconfig.json paths entry',
        '@fluentui/react-foo: no vite.config.ts resolve.alias entry',
        '@fluentui/react-foo: not in package.json dependencies',
      ]);
    });

    it('MUST FIRE: a deep import and a multi-line import of an unmapped package are both seen', () => {
      write('shared/src/components/Modal.tsx', "import {\n  useThing,\n} from '@fluentui/react-foo/utils';\n");
      expect(reachedFluentPackages(roots)).toContain('@fluentui/react-foo');
    });

    it('must not fire: the same package, once mapped everywhere, passes', () => {
      write('shared/src/components/Modal.tsx', "import { useThing } from '@fluentui/react-foo';\n");
      expect(unmapped(reachedFluentPackages(roots), configs(['@fluentui/react-foo']))).toEqual([]);
    });

    it('must not fire: an import named only in a comment is ignored', () => {
      write(
        'shared/src/components/Modal.tsx',
        "// import { x } from '@fluentui/react-foo';\n/* import { y } from '@fluentui/react-bar'; */\nexport const Modal = () => null;\n"
      );
      expect([...reachedFluentPackages(roots)]).toEqual(['@fluentui/react-components']);
    });

    it('must not fire: an unreached shared file is ignored', () => {
      write('shared/src/components/Modal.tsx', 'export const Modal = () => null;\n');
      write('shared/src/components/Orphan.tsx', "import { z } from '@fluentui/react-foo';\n");
      expect([...reachedFluentPackages(roots)]).toEqual(['@fluentui/react-components']);
    });

    it('must not fire: a package listed in nodeModuleAliases counts as mapped, one only in a sibling option does not', () => {
      const cfg = configs([]);
      cfg.vite = "export default widgetViteConfig(url, { nodeModuleAliases: ['@fluentui/react-foo'] });";
      expect(unmapped(['@fluentui/react-foo'], cfg)).not.toContain(
        '@fluentui/react-foo: no vite.config.ts resolve.alias entry'
      );
      cfg.vite = "export default widgetViteConfig(url, { other: ['@fluentui/react-foo/x'] });";
      expect(unmapped(['@fluentui/react-foo'], cfg)).toContain(
        '@fluentui/react-foo: no vite.config.ts resolve.alias entry'
      );
    });

    it('MUST FIRE: a package named only in a vite comment is not counted as mapped', () => {
      const cfg = configs([]);
      cfg.vite = `// '@fluentui/react-foo': 'x'\n${cfg.vite}`;
      expect(unmapped(['@fluentui/react-foo'], cfg)).toContain(
        '@fluentui/react-foo: no vite.config.ts resolve.alias entry'
      );
    });
  });
});
