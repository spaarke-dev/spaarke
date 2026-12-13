---
source: https://learn.microsoft.com/en-us/power-apps/developer/component-framework/sample-controls/modern-theming-api-control
fetched: 2026-12-11
last_updated_upstream: 2026-05-29
sample_path: samples/PowerApps-Samples_FluentThemingAPIControl/
summary: Sample-index doc for the canonical PCF + Fluent v9 + modern theming reference (PowerApps-Samples/FluentThemingAPIControl). Maps each of 4 example components to the corresponding theming approach.
loadWhen: orienting around the FluentThemingAPIControl sample folder (already mirrored under samples/).
---

# Modern theming API component - Power Apps | Microsoft Learn

# Implementing a modern theming API component

This sample component shows use cases to use the modern theming API capabilities to style your component based on the current theme used in your app. The imported components adhere to the default Power Apps modern theme initially, until you [enable modern controls and themes for your app](https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/controls/modern-controls/overview-modern-controls#enable-modern-controls-and-themes-for-your-app) and [apply a modern theme](https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/controls/modern-controls/modern-theming#apply-modern-theme).

 *(image not included in this snapshot: Modern Theming API component blue theme)*

 *(image not included in this snapshot: Modern Theming API component red theme)*

 *(image not included in this snapshot: Modern Theming API component green theme)*

## Available for

Model-driven and canvas apps

## Code

The sample component demonstrates four different examples consuming the Power Apps modern theming API.

- Fluent v9 sample with automatic application of the current modern theme: [Fluent UI v9 controls](https://learn.microsoft.com/en-us/power-apps/developer/component-framework/fluent-modern-theming#fluent-ui-v9-controls)
- Fluent v8 sample styling itself by creating its own v8 ThemeProvider based on the v9 theme tokens passed via the PCF context parameters: [Fluent UI v8 controls](https://learn.microsoft.com/en-us/power-apps/developer/component-framework/fluent-modern-theming#fluent-ui-v8-controls)
- Non-Fluent sample that applies styling to its HTML elements by directly referencing v9 theme tokens passed via the PCF context parameters: [Non-Fluent UI controls](https://learn.microsoft.com/en-us/power-apps/developer/component-framework/fluent-modern-theming#non-fluent-ui-controls)
- Fluent v9 sample creating its own custom v9 FluentProvider modifying the theme passed via the PCF context parameters. [Custom theme providers](https://learn.microsoft.com/en-us/power-apps/developer/component-framework/fluent-modern-theming#custom-theme-providers)

You can download the sample component from [PowerApps-Samples/component-framework/FluentThemingAPIControl](https://github.com/microsoft/PowerApps-Samples/tree/master/component-framework/FluentThemingAPIControl).

### Related articles

[Download sample components](https://github.com/microsoft/PowerApps-Samples/blob/master/component-framework/README.md)
 [How to use the sample components](https://learn.microsoft.com/en-us/power-apps/developer/component-framework/use-sample-components)
 [Power Apps component framework API reference](https://learn.microsoft.com/en-us/power-apps/developer/component-framework/reference/)
 [Style components with modern theming](https://learn.microsoft.com/en-us/power-apps/developer/component-framework/fluent-modern-theming)
 [Theming reference](https://learn.microsoft.com/en-us/power-apps/developer/component-framework/reference/theming)
 [Use modern themes in canvas apps (preview)](https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/controls/modern-controls/modern-theming)
 [Overview of modern controls and themes in canvas apps](https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/controls/modern-controls/overview-modern-controls)

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2023-11-16
