import * as React from "react";
import { FluentProvider } from "@fluentui/react-components";
import { useWizardPageBootstrap } from "@spaarke/ui-components/utils/useWizardPageBootstrap";
import { WizardPageInitializing } from "@spaarke/ui-components/utils/mountWizardPage";
import { mountPageWithSignIn } from "@spaarke/ui-components/components/SignIn/SignInGate";
import { CreateIpRightWizard } from "@spaarke/ui-components/components/CreateIpRightWizard";
import { readIpLaunchSeed } from "@spaarke/ui-components/components/CreateIpRightWizard/ipRightRules";

// spaarke-ip-module-r1 task 042. A launch may preset the type, family, parent and matter (`ipType`, `familyId`,
// `familyName`, `parentId`, `matterId`, `matterName`); anything that is not well formed is dropped by `readIpLaunchSeed`.
// Dialog-only page: no Navigator side pane is registered here (precedent: CreateReportCardWizard).
function App() {
  const b = useWizardPageBootstrap("CreateIpRightWizard");
  const seed = React.useMemo(() => readIpLaunchSeed(b.params), [b.params]);

  if (!b.isAuthReady) return <WizardPageInitializing theme={b.theme} />;

  return (
    <FluentProvider theme={b.theme} style={{ height: "100%" }}>
      <CreateIpRightWizard
        open={true}
        onClose={b.closeDialog}
        dataService={b.dataService}
        navigationService={b.navigationService}
        embedded={true}
        authenticatedFetch={b.authenticatedFetch}
        bffBaseUrl={b.bffBaseUrl}
        seed={seed}
      />
    </FluentProvider>
  );
}

mountPageWithSignIn("CreateIpRightWizard", App);
