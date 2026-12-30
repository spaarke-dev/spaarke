import * as React from "react";
import { FluentProvider } from "@fluentui/react-components";
import { launchAssociationFromParams } from "@spaarke/ui-components/utils/launchAssociation";
import { useWizardPageBootstrap } from "@spaarke/ui-components/utils/useWizardPageBootstrap";
import { WizardPageInitializing } from "@spaarke/ui-components/utils/mountWizardPage";
import { mountPageWithSignIn } from "@spaarke/ui-components/components/SignIn/SignInGate";
import { CreateMatterWizard, mapMatterHandoffSeed } from "@spaarke/ui-components/components/CreateMatterWizard";

function App() {
  const b = useWizardPageBootstrap("CreateMatterWizard");

  // Assistant → surface hand-off pre-seed (spaarkeai-assistant-enhancements-r1 task 013): map the drafted
  // seed onto the wizard's initial form values. `undefined` when opened directly — the wizard opens empty.
  const initialFormValues = React.useMemo(() => mapMatterHandoffSeed(b.handoffSeed), [b.handoffSeed]);

  // UAT W-2/W-5 (the create-flow file leg): pass the hand-off's session file references so the wizard
  // fetches the drafted-from document(s) and attaches them to the new matter. `undefined` when there is none.
  const initialFileRefs = React.useMemo(() => {
    const seed = b.handoffSeed;
    if (!seed || !seed.sessionId || seed.fileIds.length === 0) return undefined;
    return { sessionId: seed.sessionId, fileIds: seed.fileIds, fileNames: seed.fileNames };
  }, [b.handoffSeed]);

  // Task 195 (#2352): opened from a project's form command or its "New" on the Project <-> Matter subgrid
  // (sprk_wizard_commands), the launch envelope names that project — pre-select it and lock the Associate-To step.
  // Only the project table is taken; any other launch record, or none, leaves the step as it was.
  const { initialAssociation, lockAssociation } = React.useMemo(
    () => launchAssociationFromParams(b.params, "sprk_project"),
    [b.params]
  );

  if (!b.isAuthReady) return <WizardPageInitializing theme={b.theme} />;

  return (
    <FluentProvider theme={b.theme} style={{ height: "100%" }}>
      <CreateMatterWizard
        open={true}
        dataService={b.dataService}
        uploadService={b.uploadService}
        navigationService={b.navigationService}
        emailComposeHandlers={b.emailComposeHandlers}
        embedded={true}
        onClose={b.closeDialog}
        onComplete={b.completeHandoff}
        authenticatedFetch={b.authenticatedFetch}
        bffBaseUrl={b.bffBaseUrl}
        resolveSpeContainerId={b.resolveSpeContainerId}
        tenantId={b.tenantId}
        initialFormValues={initialFormValues}
        initialFileRefs={initialFileRefs}
        initialAssociation={initialAssociation}
        lockAssociation={lockAssociation}
      />
    </FluentProvider>
  );
}

mountPageWithSignIn("CreateMatterWizard", App);
