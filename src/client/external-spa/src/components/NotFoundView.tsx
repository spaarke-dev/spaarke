import * as React from 'react';
import { useNavigate } from 'react-router-dom';
import { Button, Text, makeStyles, tokens } from '@fluentui/react-components';

const useStyles = makeStyles({
  notFound: {
    flex: '1 1 auto',
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    rowGap: tokens.spacingVerticalM,
    padding: tokens.spacingVerticalXXL,
    textAlign: 'center',
  },
  notFoundCode: {
    fontSize: '48px',
    lineHeight: '1',
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground2,
  },
});

/**
 * In-app not-found (404) view for unknown clean-URL paths. Anchored to the external-spa
 * Fluent v9 look (tokens + Text) so it renders correctly in both light and dark themes
 * (ADR-021 — no hardcoded colors). Replaces the former `Navigate to="/"` silent redirect
 * so a genuinely bad path is visible instead of masked. Shared by the catch-all route (`App.tsx`) and by a
 * record link whose id is not a GUID (`detail/ProjectLinkRedirect.tsx`, D-53).
 */
export const NotFoundView: React.FC = () => {
  const styles = useStyles();
  const navigate = useNavigate();
  return (
    <div className={styles.notFound}>
      <Text as="h1" className={styles.notFoundCode}>
        404
      </Text>
      <Text size={500} weight="semibold">
        Page not found
      </Text>
      <Text size={300} style={{ color: tokens.colorNeutralForeground3 }}>
        The page you&apos;re looking for doesn&apos;t exist or may have moved.
      </Text>
      <Button appearance="primary" onClick={() => navigate('/')}>
        Back to my workspace
      </Button>
    </div>
  );
};

export default NotFoundView;
