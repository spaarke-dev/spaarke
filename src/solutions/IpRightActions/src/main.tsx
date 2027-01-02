import * as React from "react";
import { FluentProvider } from "@fluentui/react-components";
import { useWizardPageBootstrap } from "@spaarke/ui-components/utils/useWizardPageBootstrap";
import { WizardPageInitializing } from "@spaarke/ui-components/utils/mountWizardPage";
import { mountPageWithSignIn } from "@spaarke/ui-components/components/SignIn/SignInGate";
import { IpRightActionsDialog } from "@spaarke/ui-components/components/IpRightActions/IpRightActionsDialog";
import { readIpRightActionsLaunch } from "@spaarke/ui-components/components/IpRightActions/ipRightActionsService";
import { IpRenewalActions } from "@spaarke/ui-components/components/IpRightActions/IpRenewalActions";
import { readIpRenewalActionsLaunch } from "@spaarke/ui-components/components/IpRightActions/ipRenewalActionsService";

// spaarke-ip-module-r1, right-actions slice: the "Right actions" command on the sprk_ipright main form opens this page with
// `rightId` (and `bffBaseUrl`). A launch whose rightId is not a GUID names no right; the dialog says so and reads nothing.
// Closing (Cancel, or after a change succeeds) closes the platform dialog; the launcher refreshes the form.
// The three commands of the sprk_iprenewal main form (close a period, report it as closed by mistake, record its true outcome) open it
// with `renewalId` and `action` instead (Spaarke.IpRight in sprk_ipright_form.js).
// Dialog-only page: no Navigator side pane is registered here (precedent: CreateIpRightWizard, CreateReportCardWizard).
function App() {
  const b = useWizardPageBootstrap("IpRightActions");
  const rightId = React.useMemo(() => readIpRightActionsLaunch(b.params), [b.params]);
  const renewal = React.useMemo(() => readIpRenewalActionsLaunch(b.params), [b.params]);

  if (!b.isAuthReady) return <WizardPageInitializing theme={b.theme} />;

  return (
    <FluentProvider theme={b.theme} style={{ height: "100%" }}>
      {renewal ? (
        <IpRenewalActions
          renewalId={renewal.renewalId}
          action={renewal.action}
          onClose={b.closeDialog}
          authenticatedFetch={b.authenticatedFetch}
          bffBaseUrl={b.bffBaseUrl}
        />
      ) : (
        <IpRightActionsDialog
          open={true}
          onClose={b.closeDialog}
          rightId={rightId}
          dataService={b.dataService}
          embedded={true}
          authenticatedFetch={b.authenticatedFetch}
          bffBaseUrl={b.bffBaseUrl}
        />
      )}
    </FluentProvider>
  );
}

mountPageWithSignIn("IpRightActions", App);
