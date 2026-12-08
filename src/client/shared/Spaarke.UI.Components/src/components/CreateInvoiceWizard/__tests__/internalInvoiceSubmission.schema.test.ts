/**
 * ISS-060: the Record step reads each core-record table by the column names in `CORE_KINDS`. A wrong name (project read
 * `sprk_name` / `sprk_referencenumber`, neither of which exists on `sprk_project`) makes that table's query fail on every load, so
 * the list is always marked incomplete. This pins every column CORE_KINDS names to the solution's own schema source, so a wrong
 * name fails the build.
 */
import * as fs from 'fs';
import * as path from 'path';
import { CORE_KINDS } from '../internalInvoiceSubmission';

/** The SpaarkeMaster entities folder: found by walking up from this file to the repo root. */
function findEntitiesDir(): string {
  let dir = __dirname;
  for (let i = 0; i < 12; i++) {
    const candidate = path.join(dir, 'src', 'dataverse', 'solutions', 'SpaarkeMaster', 'Entities');
    if (fs.existsSync(candidate)) return candidate;
    dir = path.dirname(dir);
  }
  throw new Error('SpaarkeMaster Entities folder not found above ' + __dirname);
}

/**
 * The entity's folder, matched without regard to case: the solution names folders by schema name (`sprk_Matter`) while
 * CORE_KINDS holds logical names (`sprk_matter`), and the Linux CI disk is case-sensitive.
 */
function entityDir(entity: string): string {
  const entitiesDir = findEntitiesDir();
  const folder = fs.readdirSync(entitiesDir).find(name => name.toLowerCase() === entity.toLowerCase());
  if (!folder) throw new Error(`No folder for ${entity} in ${entitiesDir}`);
  return path.join(entitiesDir, folder);
}

/** Logical names (lower-cased PhysicalName) of every attribute in an entity's Entity.xml. */
function attributesOf(entity: string): Set<string> {
  const xml = fs.readFileSync(path.join(entityDir(entity), 'Entity.xml'), 'utf8');
  const names = new Set<string>();
  for (const m of xml.matchAll(/<attribute\s+PhysicalName="([^"]+)"/g)) names.add(m[1].toLowerCase());
  return names;
}

describe('CORE_KINDS columns exist on the Dataverse tables they read (ISS-060)', () => {
  for (const [kind, spec] of Object.entries(CORE_KINDS)) {
    it(`${kind}: ${spec.entity} has its id, name and number columns`, () => {
      const attributes = attributesOf(spec.entity);
      expect(attributes.has(spec.id)).toBe(true);
      expect(attributes.has(spec.name)).toBe(true);
      expect(attributes.has(spec.number)).toBe(true);
    });
  }

  it('the project table is read by its own name and number columns', () => {
    expect(CORE_KINDS.project.name).toBe('sprk_projectname');
    expect(CORE_KINDS.project.number).toBe('sprk_projectnumber');
  });
});
