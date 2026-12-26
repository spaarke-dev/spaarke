import * as React from "react";
import { FluentProvider } from "@fluentui/react-components";
import { useWizardPageBootstrap } from "@spaarke/ui-components/utils/useWizardPageBootstrap";
import { mountWizardPage, WizardPageInitializing } from "@spaarke/ui-components/utils/mountWizardPage";
import { IpRightActionsDialog } from "@spaarke/ui-components/components/IpRightActions/IpRightActionsDialog";
import { readIpRightActionsLaunch } from "@spaarke/ui-components/components/IpRightActions/ipRightActionsService";

// spaarke-ip-module-r1, right-actions slice: the "Right actions" command on the sprk_ipright main form opens this page with
// `rightId` (and `bffBaseUrl`). A launch whose rightId is not a GUID names no right; the dialog says so and reads nothing.
// Closing (Cancel, or after a change succeeds) closes the platform dialog; the launcher refreshes the form.
// Dialog-only page: no Navigator side pane is registered here (precedent: CreateIpRightWizard, CreateReportCardWizard).
function App() {
  const b = useWizardPageBootstrap("IpRightActions");
  const rightId = React.useMemo(() => readIpRightActionsLaunch(b.params), [b.params]);

  if (!b.isAuthReady) return <WizardPageInitializing theme={b.theme} />;

  return (
    <FluentProvider theme={b.theme} style={{ height: "100%" }}>
      <IpRightActionsDialog
        open={true}
        onClose={b.closeDialog}
        rightId={rightId}
        dataService={b.dataService}
        embedded={true}
        authenticatedFetch={b.authenticatedFetch}
        bffBaseUrl={b.bffBaseUrl}
      />
    </FluentProvider>
  );
}

mountWizardPage("IpRightActions", App);
