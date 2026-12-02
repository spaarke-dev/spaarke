/**
 * The manifest inputs every Communication* PCF reads the same way (#2866; previously the same four lines in five
 * `*App.tsx` files). Takes the PCF's `context.parameters` by shape, so no `ComponentFramework` type enters this package.
 */

/** A PCF property's `raw` value. Matches `ComponentFramework.PropertyTypes.*Property` without importing it. */
interface IRawProperty<T> {
  raw: T | null;
}

/** The slice of a Communication* PCF's `context.parameters` this reader uses. Every input is optional. */
export interface IPcfManifestParameters {
  clientAppId?: IRawProperty<string>;
  bffAppId?: IRawProperty<string>;
  apiBaseUrl?: IRawProperty<string>;
  showVersionFooter?: IRawProperty<boolean>;
}

export interface IPcfManifestAuthInputs {
  /** Trimmed manifest Client App ID; `''` when unset, so the bootstrap falls back to the environment variable. */
  manifestClientAppId: string;
  manifestBffAppId: string;
  manifestApiBaseUrl: string;
}

export interface IPcfManifestSettings extends IPcfManifestAuthInputs {
  /** The version footer shows unless the input is explicitly `false`. */
  showVersionFooter: boolean;
}

const trimmed = (prop: IRawProperty<string> | undefined): string => (prop?.raw ?? '').trim();

/**
 * Read the auth inputs and the version-footer switch. The three auth fields have the names
 * `usePcfAuthBootstrap` takes, so a host can spread them:
 * `const { showVersionFooter, ...manifestAuth } = readPcfManifestSettings(context.parameters);`
 */
export function readPcfManifestSettings(parameters: IPcfManifestParameters): IPcfManifestSettings {
  return {
    manifestClientAppId: trimmed(parameters.clientAppId),
    manifestBffAppId: trimmed(parameters.bffAppId),
    manifestApiBaseUrl: trimmed(parameters.apiBaseUrl),
    showVersionFooter: parameters.showVersionFooter?.raw !== false,
  };
}
