/**
 * Opening Rule Review on the Procedure's rule set (design note 3.3; DEF-069 launch envelope). The page input is the one the rule set form's
 * command uses (`sprk_apexport_ribbon.js` `openRuleReview`): web resource `sprk_rulereviewpage`, `data` = `ruleSetId={id}`, in a dialog.
 * Rule Review reads it in its `services/launch.ts`. The page builds the input here (pure, tested) and the host's `Xrm.Navigation` opens it.
 */

import type { NavigateToOptions } from '@spaarke/ui-components';
import { cleanId } from './launch';

export const RULE_REVIEW_PAGE = 'sprk_rulereviewpage';

export interface WebResourcePageInput {
  pageType: 'webresource';
  webresourceName: string;
  data: string;
}

export function ruleReviewPageInput(ruleSetId: string): WebResourcePageInput {
  return { pageType: 'webresource', webresourceName: RULE_REVIEW_PAGE, data: `ruleSetId=${encodeURIComponent(cleanId(ruleSetId))}` };
}

/** The dialog Rule Review opens in (the rule set form command's options). */
export const RULE_REVIEW_DIALOG_OPTIONS = {
  target: 2,
  position: 1,
  width: { value: 90, unit: '%' },
  height: { value: 90, unit: '%' },
  title: 'Rule Review',
} as const;

export interface XrmNavigationLike {
  navigateTo(pageInput: WebResourcePageInput, options?: NavigateToOptions): Promise<unknown>;
}

/** Opens Rule Review; resolves false when this frame has no `Xrm.Navigation` (the page then says so). */
export function createRuleReviewOpener(navigation: () => XrmNavigationLike | undefined): (ruleSetId: string) => Promise<boolean> {
  return async ruleSetId => {
    const nav = navigation();
    if (!nav) return false;
    await nav.navigateTo(ruleReviewPageInput(ruleSetId), RULE_REVIEW_DIALOG_OPTIONS);
    return true;
  };
}
