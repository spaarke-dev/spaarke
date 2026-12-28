/**
 * DocketingButton - opens the Docketing tab from the Workspace pane header and says how many rules notices wait
 * (spaarke-rules-engine-r1 task 609, issue #4477; owner, 2026-12-28).
 *
 * No number is shown while the count is not known: an unread list is not an empty one.
 *
 * ADR-021: Fluent v9 and tokens only. ADR-025: icon from @fluentui/react-icons.
 */

import * as React from "react";
import { Button, CounterBadge, makeStyles, tokens } from "@fluentui/react-components";
import { CalendarClockRegular } from "@fluentui/react-icons";
import {
  DOCKETING_LABEL,
  DOCKETING_WIDGET_TYPE,
  noticeCountLabel,
  useAiSession,
  useDispatchPaneEvent,
  useWaitingNoticeCount,
} from "@spaarke/ai-widgets";

const useStyles = makeStyles({
  content: { display: "inline-flex", alignItems: "center", columnGap: tokens.spacingHorizontalXS },
});

export const DocketingButton: React.FC = () => {
  const styles = useStyles();
  const dispatch = useDispatchPaneEvent();
  const waiting = useWaitingNoticeCount(useAiSession()) ?? 0;

  return (
    <Button
      appearance="subtle"
      size="small"
      icon={<CalendarClockRegular />}
      aria-label={waiting > 0 ? `${DOCKETING_LABEL}, ${noticeCountLabel(waiting)}` : DOCKETING_LABEL}
      data-testid="workspace-docketing-button"
      onClick={() =>
        dispatch("workspace", {
          type: "widget_load",
          widgetType: DOCKETING_WIDGET_TYPE,
          widgetData: {},
          displayName: DOCKETING_LABEL,
        })
      }
    >
      <span className={styles.content}>
        {DOCKETING_LABEL}
        {waiting > 0 ? <CounterBadge size="small" color="brand" count={waiting} aria-hidden /> : null}
      </span>
    </Button>
  );
};
