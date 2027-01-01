/**
 * What the New Matter and New Project wizards send on create: only values that are shown on the form.
 *
 *   - The create holds no attorney, paralegal or outside counsel, whether a file pre-fill names them or they arrive in
 *     the initial form values, and the pre-fill searches for none of them.
 *   - The pre-fill selects a type or practice area only when a search hit's name matches.
 *   - The organisation search offers active organisations only.
 *
 * The create cases drive the real wizards to Finish and read the body sent to the create route. The data service applies
 * the query it is given (`contains`, `statecode`, `$top`).
 */
import * as React from 'react';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';
import type { IDataService } from '../../../types/serviceInterfaces';
import type { IHostStagedFile, IUploadedFile } from '../../FileUpload/fileUploadTypes';
import { CreateMatterWizard } from '../../CreateMatterWizard/CreateMatterWizard';
import { CreateRecordStep } from '../../CreateMatterWizard/CreateRecordStep';
import { searchOrganizationsAsLookup } from '../../CreateMatterWizard/matterService';
import type { ICreateMatterFormState } from '../../CreateMatterWizard/formTypes';
import { CreateProjectStep } from '../../CreateProjectWizard/CreateProjectStep';
import { CreateProjectWizard } from '../../CreateProjectWizard/CreateProjectWizard';
import type { ICreateProjectFormState } from '../../CreateProjectWizard/projectFormTypes';
import { _resetNavPropCacheForTests } from '../../../services/PolymorphicResolverService';

const BFF = 'https://bff.example.test';
const RECORD_ID = 'e0000000-0000-4000-8000-000000000001';
const TYPE_ID = 'a0000000-0000-4000-8000-000000000002';
const AREA_ID = 'b0000000-0000-4000-8000-000000000003';

type Row = Record<string, unknown>;
type Tables = Record<string, Row[]>;

function fakeDataService(tables: Tables): IDataService {
  const literal = (s: string) => s.replace(/''/g, "'").toLowerCase();
  const retrieveMultipleRecords = jest.fn(async (table: string, options = '') => {
    const params = new URLSearchParams(options);
    const filter = params.get('$filter') ?? '';
    let rows = tables[table] ?? [];
    if (filter.includes('statecode eq 0')) rows = rows.filter(r => r.statecode === 0);
    const parts = [...filter.matchAll(/contains\((\w+),'((?:[^']|'')*)'\)/g)];
    if (parts.length > 0) {
      rows = rows.filter(r =>
        parts.some(p =>
          String(r[p[1]] ?? '')
            .toLowerCase()
            .includes(literal(p[2]))
        )
      );
    }
    const top = params.get('$top');
    return { entities: top ? rows.slice(0, Number(top)) : rows };
  });
  return {
    createRecord: jest.fn(),
    retrieveRecord: jest.fn(),
    retrieveMultipleRecords,
    updateRecord: jest.fn(),
    deleteRecord: jest.fn(),
  } as unknown as IDataService;
}

const organization = (id: string, name: string, statecode = 0): Row => ({
  sprk_organizationid: id,
  sprk_organizationname: name,
  statecode,
});

/** One active record for each name the pre-fill answers. */
const PEOPLE_AND_FIRMS: Tables = {
  contact: [
    { contactid: 'c0000000-0000-4000-8000-000000000004', fullname: 'Ada Attorney', statecode: 0 },
    { contactid: 'c0000000-0000-4000-8000-000000000005', fullname: 'Pat Paralegal', statecode: 0 },
  ],
  sprk_organization: [organization('d0000000-0000-4000-8000-000000000006', 'Firm LLP')],
};

const HOST_FILES: IHostStagedFile[] = [{ hostFileId: 'staged-1', name: 'brief.pdf', sizeBytes: 1 }];

const FILE: IUploadedFile = {
  id: 'file-1',
  name: 'brief.pdf',
  sizeBytes: 1,
  fileType: 'pdf',
  file: new File(['x'], 'brief.pdf'),
};

const ok = (body: unknown, status = 200) =>
  ({ ok: true, status, json: async () => body, text: async () => JSON.stringify(body) }) as unknown as Response;

/** Metadata naming every lookup the create could bind, under its navigation property. */
const navPropFetch = (relationships: string[][]) =>
  (async () =>
    ok({
      value: relationships.map(([column, target, navigationProperty]) => ({
        ReferencingAttribute: column,
        ReferencedEntity: target,
        ReferencingEntityNavigationPropertyName: navigationProperty,
      })),
    })) as unknown as typeof fetch;

const PEOPLE_RELATIONSHIPS = [
  ['sprk_assignedattorney1', 'contact', 'sprk_AssignedAttorney1'],
  ['sprk_assignedparalegal1', 'contact', 'sprk_AssignedParalegal1'],
  ['sprk_assignedlawfirm1', 'sprk_organization', 'sprk_AssignedLawFirm1'],
];

interface WizardUnderTest {
  wizard: 'New Matter' | 'New Project';
  table: 'sprk_matter' | 'sprk_project';
  nameField: 'Matter Name' | 'Project Name';
  successTitle: string;
  typeKey: 'matterType' | 'projectType';
  typeTableName: string;
  typeRow: Row;
  /** The tables holding the rows the pre-fill's type and practice area names match. */
  references: Tables;
  prefillNames: Record<string, string>;
  /** The whole body of the create: the name and the two lookups the form shows. */
  expectedBody: Record<string, string>;
  render: (data: IDataService, fetch: ReturnType<typeof hostFetch>, initialValues: Record<string, string>) => void;
  /** Renders the Enter Info step alone and returns the latest values it reported, once the pre-fill has been applied. */
  prefill: (data: IDataService, answer: Record<string, string>) => Promise<Record<string, string>>;
}

/** The host's authenticatedFetch: answers the pre-fill and the create, and records the create bodies. */
function hostFetch(prefillAnswer: Record<string, string>, table: string, created: Array<Record<string, unknown>>) {
  return throwingAuthenticatedFetch(async (url: string, init?: RequestInit) => {
    if (url.endsWith('/pre-fill')) return ok(prefillAnswer);
    if (url.startsWith(`${BFF}/api/v1/child-records/${table}`)) {
      created.push(JSON.parse(init!.body as string));
      return ok({ id: RECORD_ID, warnings: [] }, 201);
    }
    return ok({}, 204);
  });
}

async function applied(onValues: jest.Mock, nameKey: string): Promise<Record<string, string>> {
  await waitFor(() => expect((onValues.mock.lastCall?.[0] as unknown as Record<string, string>)?.[nameKey]).toBe('N'));
  return onValues.mock.lastCall![0] as unknown as Record<string, string>;
}

const WIZARDS: WizardUnderTest[] = [
  {
    wizard: 'New Matter',
    table: 'sprk_matter',
    nameField: 'Matter Name',
    successTitle: 'Matter created!',
    typeKey: 'matterType',
    typeTableName: 'sprk_mattertype_ref',
    typeRow: { sprk_mattertype_refid: TYPE_ID, sprk_mattertypename: 'Patent Litigation' },
    references: {
      sprk_mattertype_ref: [{ sprk_mattertype_refid: TYPE_ID, sprk_mattertypename: 'Litigation' }],
      sprk_practicearea_ref: [{ sprk_practicearea_refid: AREA_ID, sprk_practiceareaname: 'Employment' }],
    },
    prefillNames: { matterName: 'N', matterTypeName: 'Litigation', practiceAreaName: 'Employment' },
    expectedBody: {
      sprk_mattername: 'N',
      'sprk_MatterType@odata.bind': `/sprk_mattertype_refs(${TYPE_ID})`,
      'sprk_PracticeArea@odata.bind': `/sprk_practicearea_refs(${AREA_ID})`,
    },
    render: (data, fetch, initialValues) => {
      renderWithProviders(
        <CreateMatterWizard
          open
          onClose={jest.fn()}
          dataService={data}
          authenticatedFetch={fetch}
          bffBaseUrl={BFF}
          hideNextSteps
          hostStagedFiles={HOST_FILES}
          initialFormValues={initialValues as unknown as Partial<ICreateMatterFormState>}
          navPropFetch={navPropFetch([
            ['sprk_mattertype', 'sprk_mattertype_ref', 'sprk_MatterType'],
            ['sprk_practicearea', 'sprk_practicearea_ref', 'sprk_PracticeArea'],
            ...PEOPLE_RELATIONSHIPS,
          ])}
        />
      );
    },
    prefill: async (data, answer) => {
      const onSubmit = jest.fn();
      renderWithProviders(
        <CreateRecordStep
          dataService={data}
          uploadedFileNames={[FILE.name]}
          uploadedFiles={[FILE]}
          onValidChange={jest.fn()}
          onSubmit={onSubmit}
          authenticatedFetch={hostFetch({ matterName: 'N', ...answer }, 'sprk_matter', [])}
          bffBaseUrl={BFF}
        />
      );
      return applied(onSubmit, 'matterName');
    },
  },
  {
    wizard: 'New Project',
    table: 'sprk_project',
    nameField: 'Project Name',
    successTitle: 'Project created!',
    typeKey: 'projectType',
    typeTableName: 'sprk_projecttype_ref',
    typeRow: { sprk_projecttype_refid: TYPE_ID, sprk_name: 'Patent Litigation' },
    references: {
      sprk_projecttype_ref: [{ sprk_projecttype_refid: TYPE_ID, sprk_name: 'Advisory' }],
      sprk_practicearea_ref: [{ sprk_practicearea_refid: AREA_ID, sprk_practiceareaname: 'Employment' }],
    },
    prefillNames: { projectName: 'N', projectTypeName: 'Advisory', practiceAreaName: 'Employment' },
    expectedBody: {
      sprk_projectname: 'N',
      'sprk_ProjectType_Ref@odata.bind': `/sprk_projecttype_refs(${TYPE_ID})`,
      'sprk_PracticeArea@odata.bind': `/sprk_practicearea_refs(${AREA_ID})`,
    },
    render: (data, fetch, initialValues) => {
      renderWithProviders(
        <CreateProjectWizard
          open
          onClose={jest.fn()}
          dataService={data}
          authenticatedFetch={fetch as unknown as typeof globalThis.fetch}
          bffBaseUrl={BFF}
          hideNextSteps
          hostStagedFiles={HOST_FILES}
          initialFormValues={initialValues as unknown as Partial<ICreateProjectFormState>}
          navPropFetch={navPropFetch([
            ['sprk_projecttype_ref', 'sprk_projecttype_ref', 'sprk_ProjectType_Ref'],
            ['sprk_practicearea', 'sprk_practicearea_ref', 'sprk_PracticeArea'],
            ...PEOPLE_RELATIONSHIPS,
          ])}
        />
      );
    },
    prefill: async (data, answer) => {
      const onFormValues = jest.fn();
      renderWithProviders(
        <CreateProjectStep
          dataService={data}
          uploadedFiles={[FILE]}
          onValidChange={jest.fn()}
          onFormValues={onFormValues}
          authenticatedFetch={hostFetch({ projectName: 'N', ...answer }, 'sprk_project', []) as unknown as typeof fetch}
          bffBaseUrl={BFF}
        />
      );
      return applied(onFormValues, 'projectName');
    },
  },
];

beforeEach(() => {
  _resetNavPropCacheForTests();
  jest.spyOn(console, 'info').mockImplementation(() => undefined);
  jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  jest.spyOn(console, 'error').mockImplementation(() => undefined);
});
afterEach(() => jest.restoreAllMocks());

describe.each(WIZARDS)('$wizard', wizard => {
  /** Add file(s) → Enter Info → Finish; the bodies sent to the create route. */
  async function finish(
    data: IDataService,
    prefillAnswer: Record<string, string>,
    initialValues: Record<string, string> = {}
  ): Promise<Array<Record<string, unknown>>> {
    const created: Array<Record<string, unknown>> = [];
    wizard.render(data, hostFetch(prefillAnswer, wizard.table, created), initialValues);
    await userEvent.click(screen.getByRole('button', { name: 'Next' }));
    await waitFor(() => expect(screen.getByRole('textbox', { name: wizard.nameField })).toHaveValue('N'));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Finish' })).toBeEnabled());
    await userEvent.click(screen.getByRole('button', { name: 'Finish' }));
    expect(await screen.findByText(wizard.successTitle)).toBeInTheDocument();
    return created;
  }

  const searchedTables = (data: IDataService) =>
    (data.retrieveMultipleRecords as jest.Mock).mock.calls.map(c => c[0] as string);

  it('a file pre-fill naming an attorney, a paralegal and a firm: none is searched for or sent on create', async () => {
    const data = fakeDataService({ ...wizard.references, ...PEOPLE_AND_FIRMS });

    const created = await finish(data, {
      ...wizard.prefillNames,
      assignedAttorneyName: 'Ada Attorney',
      assignedParalegalName: 'Pat Paralegal',
      assignedOutsideCounselName: 'Firm LLP',
    });

    expect(created).toEqual([wizard.expectedBody]);
    expect(searchedTables(data)).not.toContain('contact');
    expect(searchedTables(data)).not.toContain('sprk_organization');
  });

  it('an attorney, a paralegal and a firm in the initial form values are not sent on create', async () => {
    const data = fakeDataService(wizard.references);

    const created = await finish(data, wizard.prefillNames, {
      assignedAttorneyId: 'c0000000-0000-4000-8000-000000000004',
      assignedAttorneyName: 'Ada Attorney',
      assignedParalegalId: 'c0000000-0000-4000-8000-000000000005',
      assignedParalegalName: 'Pat Paralegal',
      assignedOutsideCounselId: 'd0000000-0000-4000-8000-000000000006',
      assignedOutsideCounselName: 'Firm LLP',
    });

    expect(created).toEqual([wizard.expectedBody]);
  });

  it('the pre-fill does not select a type that is the only search hit but has another name', async () => {
    const data = fakeDataService({});
    // A search that answers a row the text does not match (an accent-insensitive comparison does).
    (data.retrieveMultipleRecords as jest.Mock).mockImplementation(async (table: string) => ({
      entities: table === wizard.typeTableName ? [wizard.typeRow] : [],
    }));

    const form = await wizard.prefill(data, { [`${wizard.typeKey}Name`]: 'Trademark' });

    expect(form[`${wizard.typeKey}Id`]).toBe('');
    expect(form[`${wizard.typeKey}Name`]).toBe('Trademark');
  });

  it('the pre-fill selects a type whose name matches', async () => {
    const data = fakeDataService({ [wizard.typeTableName]: [wizard.typeRow] });

    const form = await wizard.prefill(data, { [`${wizard.typeKey}Name`]: 'Patent' });

    expect(form[`${wizard.typeKey}Id`]).toBe(TYPE_ID);
    expect(form[`${wizard.typeKey}Name`]).toBe('Patent Litigation');
  });
});

describe('searchOrganizationsAsLookup', () => {
  it('offers active organisations only', async () => {
    const data = fakeDataService({
      sprk_organization: [organization('gone', 'Acme Closed', 1), organization('live', 'Acme Live')],
    });

    await expect(searchOrganizationsAsLookup(data, 'Acme')).resolves.toEqual([{ id: 'live', name: 'Acme Live' }]);
  });
});
