import * as React from "react";
import { FluentProvider } from "@fluentui/react-components";
import { getXrm } from "@spaarke/ui-components/utils/xrmContext";
import { useWizardPageBootstrap } from "@spaarke/ui-components/utils/useWizardPageBootstrap";
import { WizardPageInitializing } from "@spaarke/ui-components/utils/mountWizardPage";
import { mountPageWithSignIn } from "@spaarke/ui-components/components/SignIn/SignInGate";
import { CreateInvoiceWizard } from "@spaarke/ui-components/components/CreateInvoiceWizard";

function App() {
  const b = useWizardPageBootstrap("CreateInvoiceWizard");

  if (!b.isAuthReady) return <WizardPageInitializing theme={b.theme} />;

  return (
    <FluentProvider theme={b.theme} style={{ height: "100%" }}>
      <CreateInvoiceWizard
        open={true}
        dataService={b.dataService}
        embedded={true}
        onClose={b.closeDialog}
        authenticatedFetch={b.authenticatedFetch}
        bffBaseUrl={b.bffBaseUrl}
        initialAssociation={b.initialAssociation}
        lockAssociation={b.lockAssociation}
        // def073: the Dataverse side-pane lookup for the record and for "Add a law firm…" — only in a frame that can open it; otherwise the
        // Record step and the firm panel keep their lists (the same guard as the Console host, InAppWizardHost).
        navigationService={getXrm("lookupObjects")?.Utility?.lookupObjects ? b.navigationService : undefined}
        // "Submit corrected invoice" on Invoice Review opens this page with `correctionInvoiceId` (task 095f-2e2b): the invoice to replace.
        // Absent: the new-invoice wizard, exactly as before.
        correctionInvoiceId={b.params.correctionInvoiceId}
      />
    </FluentProvider>
  );
}

mountPageWithSignIn("CreateInvoiceWizard", App);
