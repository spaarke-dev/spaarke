/**
 * FollowedRights.tsx - what the rights that take their date from a PCT application or a European patent hold after its filing date was
 * saved (spaarke-ip-module-r1, PCT filing date).
 *
 * The server names each right the person can read, with its outcome. The names are read as the person through the data service, as the
 * dialog reads the right itself; until they are there, and when they can't all be read, the number of rights per outcome is shown.
 */
import * as React from 'react';
import { Text, makeStyles, tokens } from '@fluentui/react-components';

import type { IDataService } from '../../types/serviceInterfaces';
import { readIpRightNames, type IIpFollowedRight, type IpFollowOutcome } from './ipRightActionsService';

/** The outcomes in the order they are shown, with their words. */
const OUTCOMES: ReadonlyArray<[IpFollowOutcome, string]> = [
  ['FOLLOWED', 'Followed'],
  ['OTHER_DATE', 'Keeps its own date'],
  ['NOT_YET', 'Not changed yet'],
];

const HEADING = 'Rights that take this date';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
  heading: { color: tokens.colorNeutralForeground1, fontWeight: tokens.fontWeightSemibold },
  list: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
});

export interface IFollowedRightsProps {
  rights: readonly IIpFollowedRight[];
  /** Reads only: the names of the rights. */
  dataService: IDataService;
}

export const FollowedRights: React.FC<IFollowedRightsProps> = ({ rights, dataService }) => {
  const styles = useStyles();
  const [names, setNames] = React.useState<ReadonlyMap<string, string> | null>(null);

  React.useEffect(() => {
    let live = true;
    setNames(null);
    readIpRightNames(
      dataService,
      rights.map(right => right.id)
    ).then(
      read => {
        if (live && rights.every(right => read.has(right.id))) setNames(read);
      },
      // Not read: the counts stay.
      () => undefined
    );
    return () => {
      live = false;
    };
  }, [rights, dataService]);

  return (
    <div className={styles.root}>
      <Text className={styles.heading}>{HEADING}</Text>
      <ul className={styles.list} aria-label={HEADING}>
        {OUTCOMES.flatMap(([outcome, label]) => {
          const held = rights.filter(right => right.outcome === outcome);
          if (names) return held.map(right => <li key={right.id}>{`${names.get(right.id)}: ${label}`}</li>);
          return held.length > 0 ? [<li key={outcome}>{`${label}: ${held.length}`}</li>] : [];
        })}
      </ul>
    </div>
  );
};
