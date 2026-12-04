/**
 * ProjectLinkRedirect - the `/project/:id` route (R4 D-53, #3469).
 *
 * The standalone Project page is retired: a project opens in the record view (`RecordTemplateModal`), through the
 * shell's shared opener, the same way a `?record=project:{id}` deep link does. The route stays so an old emailed
 * `/project/{id}` link keeps working: it replaces itself with `/?record=project:{id}`, keeping every other query
 * parameter (`customer=`). `AuthGuard` has already captured and restored the original URL across sign-in by the time this
 * runs (it is rendered inside the guard), and `RecordDeepLink` then opens the record once and strips the parameter.
 *
 * An id that is not a GUID is not a project link: the app's explicit 404 view is shown and nothing is opened or read.
 */
import * as React from 'react';
import { Navigate, useLocation, useParams } from 'react-router-dom';
import { NotFoundView } from '../NotFoundView';
import { recordSearchFor } from './record-targets';

export const ProjectLinkRedirect: React.FC = () => {
  const { id } = useParams<{ id: string }>();
  const { search } = useLocation();
  const target = id ? recordSearchFor(search, 'sprk_project', id) : null;
  if (target === null) return <NotFoundView />;
  return <Navigate replace to={{ pathname: '/', search: target }} />;
};

export default ProjectLinkRedirect;
