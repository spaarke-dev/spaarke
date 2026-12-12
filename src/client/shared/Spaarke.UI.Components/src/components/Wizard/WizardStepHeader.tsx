/**
 * WizardStepHeader - the title and subtitle at the top of a wizard step.
 *
 * Fluent's Text renders an inline span by default, so a hand-copied title and
 * subtitle pair without `display: block` runs together on one line (#3358).
 * This component renders both as block-level elements so every step header
 * looks the same. Pure React and Fluent v9 tokens only (ADR-012, ADR-021), so
 * PCF consumers on React 16 can import it.
 */

import * as React from 'react';
import { makeStyles, Text, tokens } from '@fluentui/react-components';

const useStyles = makeStyles({
  title: {
    display: 'block',
    marginTop: 0,
    color: tokens.colorNeutralForeground1,
    marginBottom: tokens.spacingVerticalXS,
  },
  subtitle: {
    display: 'block',
    marginTop: 0,
    color: tokens.colorNeutralForeground3,
    marginBottom: tokens.spacingVerticalM,
  },
});

export interface IWizardStepHeaderProps {
  /** Step title, rendered as an h2. */
  title: string;
  /** Optional step subtitle, rendered as a p under the title. */
  subtitle?: React.ReactNode;
  /** Optional class applied to the wrapper element. */
  className?: string;
}

export const WizardStepHeader: React.FC<IWizardStepHeaderProps> = ({ title, subtitle, className }) => {
  const styles = useStyles();
  return (
    <div className={className}>
      <Text as="h2" size={500} weight="semibold" className={styles.title}>
        {title}
      </Text>
      {subtitle !== undefined && subtitle !== null && subtitle !== false && (
        <Text as="p" size={200} className={styles.subtitle}>
          {subtitle}
        </Text>
      )}
    </div>
  );
};
