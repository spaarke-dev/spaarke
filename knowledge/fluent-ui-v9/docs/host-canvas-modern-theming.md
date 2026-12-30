---
source:
  - https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/controls/modern-controls/overview-modern-controls
  - https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/controls/modern-controls/modern-theming
fetched: 2026-12-11
---

# Overview of modern controls and theming in canvas apps - Power Apps | Microsoft Learn

# Overview of modern controls and themes in canvas apps

Canvas apps now support modern controls and theming based on the [Microsoft Fluent 2 design system](https://fluent2.microsoft.design). Modern controls offer improved accessibility, performance, and usability compared to classic controls. The accompanying theming system lets you customize your app's appearance from a central location.

This article explains how to enable modern controls and themes in your canvas apps and provides information about ongoing development.

> **Important**
The modern [Table control](https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/controls/modern-controls/modern-control-table) is deprecated and is no longer under active development. Use the [Data Grid modern control](https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/controls/modern-controls/modern-control-data-grid) for new apps and migrate existing Table controls before **June 1, 2027**. Existing apps continue to work during the migration period. The classic Data Table control is not affected.

## Enable modern controls and themes for your app

With your [canvas app open for editing](https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/edit-app):

1. On the command bar, select **Settings** > **Updates**.
2. Select the **New** tab and then turn on **Modern controls and themes**.

- The app refreshes with the new app authoring menu. Modern controls are part of existing categories. Two additional categories exist for legacy controls - Classic and Classic icons.

*(image not included in this snapshot: List of modern controls)*

- To see modern themes, on the app authoring menu, select **Themes**. For information, see [Use modern themes in canvas apps](https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/controls/modern-controls/modern-theming).

*(image not included in this snapshot: Themes pane)*

## What's next for these controls and themes?

The Power Apps team is consistently improving and adding new capabilities for modern controls and themes. They publish updates to the [Power Apps blog](https://powerapps.microsoft.com/en-us/blog/) every month on the progress made for modern controls.

## Provide feedback to Microsoft

To provide feedback, offer suggestions, or report problems, go to the [community forum](https://go.microsoft.com/fwlink/?linkid=2229838).

You can also provide feedback for individual controls in the Power Apps Studio from the control properties by selecting the thumbs up or down and comments option. The same feedback mechanism is available for modern themes in the **Themes** pane.

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-11-25

---

# Use modern themes in canvas apps - Power Apps | Microsoft Learn

# Use modern themes in canvas apps

Modern themes are preestablished style sets that transform the look of your canvas app in Power Apps. These themes, based on Microsoft's Fluent design language, modify various style aspects such as color, typography, borders, and shadows, ensuring a visually pleasing interface that streamlines app development.

Modern themes enable makers to effortlessly design apps with unified and consistent visual appeal, reducing customization time while maintaining professional aesthetics.

## Prerequisites

Enable the modern themes feature in the settings of an app:

1. Open your app or create a new app.
2. From your app, open **Settings** from the app authoring menu or [modern command bar](https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/power-apps-studio#1--power-apps-studio-modern-command-bar).
3. Go to **Updates** > **New** > **Modern controls and themes**.
4. Set the **Modern controls and themes** toggle to **On**.
5. Close the **Settings** popup.

For more information, see [Enable modern controls and themes for your app](https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/controls/modern-controls/overview-modern-controls#enable-modern-controls-and-themes-for-your-app).

> **Note**
When you enable modern controls and themes, you can't select classic themes from the command bar. To use *retired* classic themes, go to **Retired** > **Keep classic themes** in **Updates** and toggle it to **On**.

## Create a theme

Use the available themes to style your app. Or, design your own theme for a more personalized visual aesthetic. You can also paste a theme from YAML format.

1. On the app authoring menu, select *(image not included in this snapshot: Themes icon)* **Themes**.

2. On the **Themes** pane, select **Add a theme**.

3. Select **Create custom theme** to design a new theme, or select **Paste theme** to import a theme from YAML format. For more information about pasting themes, see [Copy and paste themes](https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/controls/modern-controls/modern-theming#copy-and-paste-themes).

The **Create a theme** dialog appears.

 *(image not included in this snapshot: Screenshot showing the Create a theme user interface.)*

4. In the **Create a theme** dialog, choose or enter the following information:

| Feature | Action or description |
| --- | --- |
| Primary (seed) color | Choose a color from the color picker. You can, alternatively, enter the hexadecimal or RGB manually. |
| Lock primary color (preview) | The 16-slot theme palette is generated using the seed color. - Toggled off: The 16-slot palette is optimized for accessibility. Toggled off is the default option. - Toggled on: The seed color is placed in the primary (middle) slot of the palette. The remaining colors are generated by making the colors incrementally lighter on one side and darker on the other side. The generated palette might not meet contrast ratio accessibility requirements. |
| Theme name | Enter a unique theme name. |
| Font | Choose your default font used by the controls in the app. |
| Torsion | Impacts the tint, shade, or tone of the palette. Torsion isn't applicable if you choose **Lock primary color**. |
| Vibrancy | Impacts the muteness or brightness of the palette. Vibrancy isn't applicable if you choose **Lock primary color**. |
| Palette overrides | Override the color used for one or more slots in the palette by selecting a slot and choosing a new color. Select **Reset** to return to the generated value for that slot. |

You can also look at a static preview of your new theme. Interact with the sample controls to see how your theme is applied to the rest state and various interaction states.

 *(image not included in this snapshot: Screenshot showing the Preview section of the pane when you create or edit a theme. )*

5. Select **Create**. Your new theme is created and applied to your app.

## Copy and paste themes

You can copy and paste themes in YAML format to duplicate themes within your app or share them across different apps. This approach makes it easy to maintain consistent branding across multiple applications or back up your custom theme configurations.

### Copy a theme

To copy a theme's YAML definition:

1. On the app authoring menu, select *(image not included in this snapshot: Themes icon)* **Themes**.

2. On the **Themes** pane, locate the theme you want to copy.

3. Select the **More options** (...) button on the theme card, and then select **Copy theme**.

 *(image not included in this snapshot: Screenshot that shows the location of the copy theme selector.)*

The theme definition is copied to your clipboard in YAML format.

### Paste a theme

To paste a theme from YAML:

1. Copy a valid theme YAML definition to your clipboard.

2. On the app authoring menu, select *(image not included in this snapshot: Themes icon)* **Themes**.

3. On the **Themes** pane, select **Add a theme**.

4. Select **Paste theme**.

 *(image not included in this snapshot: Screenshot showing the location of the ellipses points where you can paste a theme.)*

The new theme is created and appears in your themes list with the name specified in the YAML. If a theme with the same name already exists, the pasted theme is automatically renamed to avoid conflicts.

### YAML format

Theme definitions use the following YAML structure:

```
Themes:
  Theme Name:
    Font: "'Segoe UI', 'Open Sans', sans-serif"
    BasePaletteColor: '#2e4bf0'
    HueTorsion: -27
    Vibrancy: -52
    ColorOverrides:
      Lighter30: '#bd3535'
      Darker10: '#1a2d8f'

```

The following table describes each property in the YAML format:

| Property | Description | Required |
| --- | --- | --- |
| Theme Name | The display name for your theme. Must be unique within the app. | Yes |
| Font | CSS font family specification. Use standard web font names. | Yes |
| BasePaletteColor | The seed color for palette generation in hex format (for example, '#2e4bf0'). This color determines the base for all 16 color slots. | Yes |
| HueTorsion | Adjusts the hue rotation of generated colors. Range: -100 to 100. Negative values shift toward cooler tones, positive values toward warmer tones. | Yes |
| Vibrancy | Adjusts the saturation and brightness. Range: -100 to 100. Negative values create more muted colors, positive values create more vibrant colors. | Yes |
| ColorOverrides | Optional overrides for individual color slots (Lighter30, Lighter20, Lighter10, Base, Darker10, Darker20, Darker30, Darker40). Specify only the colors you want to customize. | No |

### Example: Share a corporate brand theme

This example shows a theme configured with corporate brand colors:

```
Themes:
  Corporate Brand:
    Font: "'Segoe UI', 'Open Sans', sans-serif"
    BasePaletteColor: '#0078d4'
    HueTorsion: 0
    Vibrancy: 10
    ColorOverrides:
      Base: '#0078d4'
      Darker10: '#106ebe'
      Darker20: '#005a9e'
      Lighter10: '#2b88d8'
      Lighter20: '#c7e0f4'

```

To use this theme in another app:

1. Copy the YAML code.
2. Open the target app in Power Apps Studio.
3. In the **Themes** panel, select **Add a theme** > **Paste theme**.

The Corporate Brand theme is now available in your app.

### Tips for using copy and paste with themes

- **Save themes externally**: Copy and save your custom themes to a text file or documentation system for backup and version control.
- **Share across teams**: Share theme YAML definitions with team members to ensure consistent branding across multiple apps.
- **Duplicate and modify**: To create theme variations, copy an existing theme, paste it, then modify the YAML properties rather than starting from scratch.
- **Font availability**: When pasting themes across apps or organizations, ensure the specified font families are available and properly licensed.
- **Minimal overrides**: For easier maintenance, only specify `ColorOverrides` for colors that must differ from the generated palette. Let the `BasePaletteColor`, `HueTorsion`, and `Vibrancy` properties handle the rest.
- **Test accessibility**: After pasting a theme, test it on both desktop and mobile views to ensure color contrast and readability meet accessibility standards (WCAG 2.1 AA minimum).

## Apply modern theme

1. On the app authoring menu, select *(image not included in this snapshot: Themes icon)* **Themes**.
2. On the **Themes** pane, select one of the default themes.
3. If you have classic controls in your app, you're prompted to apply the modern theme to these controls. You can always select **Undo** from the command bar if you don't like the theme.

> **Note**
When you choose to apply modern themes to classic controls, Power Fx formulas are set on properties of the impacted controls that reference variables from the modern theme. Visually, classic controls might not align exactly with their modern control counterparts, as the classic controls aren't based on Fluent v9.

When you select a modern theme, the style of the theme automatically applies to the controls in your app. This action sets the **App.Theme** property.

## Edit a theme

You can edit a theme and change one or more parameters of the custom theme.

1. On the app authoring menu, select *(image not included in this snapshot: Themes icon)* **Themes**.

2. On the **Themes** pane, find the tile of the theme you want to edit. Select the overflow menu and then select **Edit**.

 *(image not included in this snapshot: Screenshot showing the location of the ellipses points where you can select Edit.)*

3. On the **Edit theme** pane, adjust the theme as needed.

4. Select **Save** or cancel out of the dialog.

> **Note**
You can't edit default themes. Changes that you make through the visual theme editor update the underlying YAML properties. If you copy, modify, and re-paste a theme's YAML, those changes appear in the visual editor and anywhere the theme is applied.

## Delete a theme

If you no longer need a custom theme in your app, you can delete it.

1. On the app authoring menu, select *(image not included in this snapshot: Themes icon)* **Themes**.
2. On the **Themes** pane, find the theme that you want to delete, select the overflow menu, and then select **Delete**.
3. On the confirmation dialog box, select **Delete theme**.

If your app has any Power Fx formulas that reference this theme, you need to manually update the formula.

> **Note**
You can't delete built-in themes.

> **Tip**
Before deleting a custom theme, consider copying its YAML definition for backup. You can easily restore the theme later by pasting the YAML.

## Use themes with Power Fx

Makers can use modern theme objects through Power Fx. Reference the currently active theme object by using **App.Theme**. Reference any theme loaded into the app by its instance name, such as **RedTheme**. To ensure that the color selections adapt to theme changes, reference the theme object by using **App.Theme**.

Each theme object includes the following information:

- **Name** of the theme
- **Colors**, a 16-color brand ramp collection that you can access individually by name; **Primary foreground color** is the default text color, such as the color of text on a background
- **Font** used in the theme

The following image shows the slot variables inside the **Colors** collection and, as an example, the corresponding colors for the **Steel** theme.

 *(image not included in this snapshot: Screenshot that shows the slot variables and 16-part color brand ramp for the steel theme.)*

By using the theme brand ramp, you can manually style a classic control based on the current modern theme. For example, set `Button.Fill = App.Theme.Colors.Primary`.

> **Note**
To provide feedback, see: [Provide your feedback to Microsoft](https://learn.microsoft.com/en-us/power-apps/maker/canvas-apps/controls/modern-controls/overview-modern-controls#provide-feedback-to-microsoft).

## See also

[Modern controls blog post](https://go.microsoft.com/fwlink/?linkid=2229189) [Using modern themes with Power Apps (video)](https://youtu.be/xuyR2BikwyQ?feature=shared)

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-01-22
